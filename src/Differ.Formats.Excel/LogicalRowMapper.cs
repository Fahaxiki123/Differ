using System.Globalization;
using System.Text;
using Differ.Core.Algorithms;
using Differ.Core.Models;
using Differ.Formats.Excel.Resources;

namespace Differ.Formats.Excel;

internal sealed record MappedSpreadsheetRow(ExcelRow? Old, ExcelRow? New, SpreadsheetRowMatch Match);

internal static class LogicalRowMapper
{
    private const int MaximumLocalCandidates = 64;

    private readonly record struct RowContentHash(ulong Lo, ulong Hi);

    public static IReadOnlyList<MappedSpreadsheetRow> Build(SheetPair pair, ColumnMapping mapping,
        List<string> warnings, CancellationToken cancellationToken)
    {
        var oldRows = pair.OldSheet?.Rows ?? [];
        var newRows = pair.NewSheet?.Rows ?? [];
        var dataStartRow = (uint)mapping.Rule.DataStartRow;
        var oldData = FilterDataRows(oldRows, dataStartRow);
        var newData = FilterDataRows(newRows, dataStartRow);

        var common = mapping.Columns.Where(column => column.OldColumn is not null && column.NewColumn is not null).ToArray();
        var oldCommonCols = new int[common.Length];
        var newCommonCols = new int[common.Length];
        for (var index = 0; index < common.Length; index++)
        {
            oldCommonCols[index] = SpreadsheetGridBudget.ColumnNumber(common[index].OldColumn!);
            newCommonCols[index] = SpreadsheetGridBudget.ColumnNumber(common[index].NewColumn!);
        }

        var oldHashes = new RowContentHash[oldData.Count];
        for (var index = 0; index < oldData.Count; index++)
        {
            if ((index & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            oldHashes[index] = ComputeContentHash(oldData[index], oldCommonCols);
        }

        var newHashes = new RowContentHash[newData.Count];
        for (var index = 0; index < newData.Count; index++)
        {
            if ((index & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            newHashes[index] = ComputeContentHash(newData[index], newCommonCols);
        }

        var pairOfRight = new int[newData.Count];
        Array.Fill(pairOfRight, -1);
        var consumedOld = new bool[oldData.Count];
        var bases = new (string Basis, MappingConfidence Confidence)[newData.Count];
        var pairCount = 0;

        var requested = mapping.Rule.KeyColumns;
        var keyColumns = new List<SpreadsheetColumnMatch>();
        foreach (var key in requested)
        {
            var normalized = key.Trim().ToUpperInvariant();
            var matches = common.Where(column => column.OldColumn == normalized
                || string.Equals(column.FieldName, key, StringComparison.Ordinal)).ToArray();
            if (matches.Length != 1 || keyColumns.Contains(matches[0]))
            {
                warnings.Add(string.Format(CultureInfo.CurrentCulture, ExcelStrings.MappingInvalidKeyFormat, pair.NewSheet?.Name ?? pair.OldSheet!.Name, normalized));
                keyColumns.Clear();
                break;
            }
            keyColumns.Add(matches[0]);
        }

        string?[]? oldKeys = null;
        string?[]? newKeys = null;
        if (keyColumns.Count > 0)
        {
            var oldKeyCols = keyColumns.Select(column => SpreadsheetGridBudget.ColumnNumber(column.OldColumn!)).ToArray();
            var newKeyCols = keyColumns.Select(column => SpreadsheetGridBudget.ColumnNumber(column.NewColumn!)).ToArray();
            oldKeys = new string?[oldData.Count];
            for (var index = 0; index < oldData.Count; index++)
            {
                oldKeys[index] = Key(oldData[index], oldKeyCols);
            }

            newKeys = new string?[newData.Count];
            for (var index = 0; index < newData.Count; index++)
            {
                newKeys[index] = Key(newData[index], newKeyCols);
            }

            var oldGroups = GroupKeys(oldKeys);
            var newGroups = GroupKeys(newKeys);
            foreach (var group in newGroups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (group.Value.Count == 1 && oldGroups.TryGetValue(group.Key, out var oldGroup) && oldGroup.Count == 1)
                    Pair(oldGroup[0], group.Value[0], ExcelStrings.MappingUniqueKey, MappingConfidence.Confirmed);
            }
            var invalidOld = oldKeys.Count(key => key is null) + oldGroups.Values.Where(group => group.Count > 1).Sum(group => group.Count);
            var invalidNew = newKeys.Count(key => key is null) + newGroups.Values.Where(group => group.Count > 1).Sum(group => group.Count);
            if (invalidOld + invalidNew > 0)
            {
                warnings.Add(string.Format(CultureInfo.CurrentCulture, ExcelStrings.MappingAnomalyFormat, pair.NewSheet?.Name ?? pair.OldSheet!.Name, invalidOld, invalidNew));
            }
        }

        // Exact mapped content can anchor a record even when adjacent rows were
        // inserted. Formula text/physical letters are not record identity.
        var oldContent = GroupHashes(oldHashes);
        var newContent = GroupHashes(newHashes);
        foreach (var entry in newContent)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Value.Count != 1 || !oldContent.TryGetValue(entry.Key, out var originals) || originals.Count != 1) continue;
            var left = originals[0];
            var right = entry.Value[0];
            if (!consumedOld[left] && pairOfRight[right] < 0 && CompatibleKeys(left, right)
                && RowsEqual(oldData[left], newData[right], oldCommonCols, newCommonCols))
            {
                Pair(left, right, ExcelStrings.MappingUniqueContent, MappingConfidence.Inferred);
            }
        }

        // Repeated identical rows carry no observable content distinction.
        // Preserve occurrence order directly instead of allocating and sorting
        // up to 64 equally good candidates per row in a large repeated table.
        foreach (var entry in newContent)
        {
            if (entry.Value.Count <= 1) continue;
            cancellationToken.ThrowIfCancellationRequested();
            if (!oldContent.TryGetValue(entry.Key, out var originals)) continue;
            var leftCursor = 0;
            foreach (var right in entry.Value)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (pairOfRight[right] >= 0) continue;
                while (leftCursor < originals.Count && consumedOld[originals[leftCursor]]) leftCursor++;
                if (leftCursor >= originals.Count) break;
                var left = originals[leftCursor];
                if (CompatibleKeys(left, right)
                    && RowsEqual(oldData[left], newData[right], oldCommonCols, newCommonCols))
                {
                    Pair(left, right, ExcelStrings.MappingRepeatedContent, MappingConfidence.Inferred);
                    leftCursor++;
                }
            }
        }

        // Bound every ambiguous region by nearby known anchors. This never
        // compares the complete workbook Cartesian product.
        if (pairCount < newData.Count && oldData.Count > 0)
        {
            var orderedAnchors = new (int Right, int Left)[pairCount];
            var anchorWrite = 0;
            var monotonicAnchors = true;
            var previousAnchorLeft = -1;
            for (var right = 0; right < newData.Count; right++)
            {
                var left = pairOfRight[right];
                if (left < 0) continue;
                orderedAnchors[anchorWrite++] = (right, left);
                if (left <= previousAnchorLeft) monotonicAnchors = false;
                previousAnchorLeft = left;
            }

            var localCandidates = new List<(int Old, int New, double Score)>();
            var anchorCursor = 0;
            for (var right = 0; right < newData.Count; right++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (pairOfRight[right] >= 0) continue;
                while (anchorCursor < orderedAnchors.Length && orderedAnchors[anchorCursor].Right < right) anchorCursor++;
                var start = monotonicAnchors && anchorCursor > 0
                    ? orderedAnchors[anchorCursor - 1].Left + 1
                    : Math.Max(0, right - MaximumLocalCandidates / 2);
                var end = monotonicAnchors && anchorCursor < orderedAnchors.Length
                    ? orderedAnchors[anchorCursor].Left
                    : Math.Min(oldData.Count, right + MaximumLocalCandidates / 2 + 1);
                if (end - start > MaximumLocalCandidates) end = start + MaximumLocalCandidates;
                for (var left = start; left < end; left++)
                {
                    if (consumedOld[left] || !CompatibleKeys(left, right)) continue;
                    var score = oldHashes[left] == newHashes[right]
                        && RowsEqual(oldData[left], newData[right], oldCommonCols, newCommonCols)
                        ? 1.0
                        : Similarity(oldData[left], newData[right], oldCommonCols, newCommonCols);
                    // A single replacement bounded by two reliable anchors has
                    // unambiguous sequence correspondence even with rewritten values.
                    if (score < 0.3 && end - start == 1 && (anchorCursor == 0 ? right == 0
                            : orderedAnchors[anchorCursor - 1].Right + 1 == right)
                        && (anchorCursor == orderedAnchors.Length ? right + 1 == newData.Count
                            : orderedAnchors[anchorCursor].Right == right + 1)) score = 0.31;
                    if (score >= 0.3) localCandidates.Add((left, right, score));
                }
            }

            if (localCandidates.Count > 0)
            {
                localCandidates.Sort(static (a, b) =>
                {
                    var scoreCompare = b.Score.CompareTo(a.Score);
                    return scoreCompare != 0
                        ? scoreCompare
                        : Math.Abs(a.Old - a.New).CompareTo(Math.Abs(b.Old - b.New));
                });
                foreach (var candidate in localCandidates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!consumedOld[candidate.Old] && pairOfRight[candidate.New] < 0)
                        Pair(candidate.Old, candidate.New, ExcelStrings.MappingLocalContent, MappingConfidence.Inferred);
                }
            }
        }

        var rows = new List<MappedSpreadsheetRow>(oldRows.Count + newRows.Count);
        // Header and metadata rows never participate in key uniqueness checks.
        if (dataStartRow > 1)
        {
            var oldHeaders = oldRows.Where(row => row.RowIndex < dataStartRow).ToDictionary(row => row.RowIndex);
            var newHeaders = newRows.Where(row => row.RowIndex < dataStartRow).ToDictionary(row => row.RowIndex);
            foreach (var number in oldHeaders.Keys.Union(newHeaders.Keys).Order())
                Add(oldHeaders.GetValueOrDefault(number), newHeaders.GetValueOrDefault(number), ExcelStrings.MappingHeader, MappingConfidence.Confirmed, true, false);
        }

        // Check if matched row pairs are strictly monotonic (zero moves).
        var isMonotonic = true;
        var prevMatchedLeft = -1;
        for (var right = 0; right < newData.Count; right++)
        {
            var left = pairOfRight[right];
            if (left < 0) continue;
            if (left <= prevMatchedLeft)
            {
                isMonotonic = false;
                break;
            }
            prevMatchedLeft = left;
        }

        // Only matched records participate. Inserting or removing a record
        // shifts coordinates, and moving one record can shift every other one.
        // Keep the largest stable subsequence and mark only records outside it.
        bool[]? stable = null;
        if (!isMonotonic)
        {
            var matched = new int[pairCount];
            var count = 0;
            foreach (var left in pairOfRight)
            {
                if (left >= 0) matched[count++] = left;
            }

            stable = SequenceAligner.LongestIncreasingSubsequenceMask(matched, cancellationToken);
        }

        var deleted = new List<int>();
        for (var left = 0; left < oldData.Count; left++)
        {
            if (!consumedOld[left]) deleted.Add(left);
        }

        var deletedCursor = 0;
        var matchedNewRank = 0;
        for (var right = 0; right < newData.Count; right++)
        {
            if ((right & 1023) == 0) cancellationToken.ThrowIfCancellationRequested();
            var left = pairOfRight[right];
            if (left >= 0)
            {
                while (deletedCursor < deleted.Count && deleted[deletedCursor] < left)
                {
                    var removed = deleted[deletedCursor++];
                    Add(oldData[removed], null, ExcelStrings.MappingDeletedRecord, MappingConfidence.Inferred, false, false);
                }

                var basis = bases[right];
                var moved = stable is not null && !stable[matchedNewRank];
                matchedNewRank++;
                Add(oldData[left], newData[right], basis.Basis, basis.Confidence, false, moved);
            }
            else
            {
                Add(null, newData[right], ExcelStrings.MappingAddedRecord, MappingConfidence.Inferred, false, false);
            }
        }

        for (; deletedCursor < deleted.Count; deletedCursor++)
        {
            Add(oldData[deleted[deletedCursor]], null, ExcelStrings.MappingDeletedRecord, MappingConfidence.Inferred, false, false);
        }

        return rows;

        bool CompatibleKeys(int left, int right) => oldKeys is null || newKeys is null
            || string.Equals(oldKeys[left], newKeys[right], StringComparison.Ordinal);

        void Pair(int left, int right, string basis, MappingConfidence confidence)
        {
            pairOfRight[right] = left;
            consumedOld[left] = true;
            bases[right] = (basis, confidence);
            pairCount++;
        }

        void Add(ExcelRow? oldRow, ExcelRow? newRow, string basis, MappingConfidence confidence, bool isHeader, bool moved)
        {
            rows.Add(new MappedSpreadsheetRow(oldRow, newRow, new SpreadsheetRowMatch
            {
                LogicalId = "record-" + rows.Count.ToString("D7", CultureInfo.InvariantCulture),
                OldRow = oldRow is null ? null : checked((int)oldRow.RowIndex),
                NewRow = newRow is null ? null : checked((int)newRow.RowIndex),
                Kind = oldRow is null ? DiffKind.Added : newRow is null ? DiffKind.Deleted : moved ? DiffKind.Moved : DiffKind.Unchanged,
                Basis = basis,
                Confidence = confidence,
                IsHeader = isHeader
            }));
        }
    }

    private static IReadOnlyList<ExcelRow> FilterDataRows(IReadOnlyList<ExcelRow> rows, uint dataStartRow)
    {
        if (dataStartRow <= 1 || rows.Count == 0)
        {
            return rows;
        }

        var result = new List<ExcelRow>(rows.Count);
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (row.RowIndex >= dataStartRow)
            {
                result.Add(row);
            }
        }

        return result;
    }

    private static Dictionary<string, List<int>> GroupKeys(string?[] values)
    {
        var result = new Dictionary<string, List<int>>(values.Length, StringComparer.Ordinal);
        for (var index = 0; index < values.Length; index++)
        {
            var value = values[index];
            if (value is null) continue;
            if (!result.TryGetValue(value, out var group)) result.Add(value, group = new List<int>(1));
            group.Add(index);
        }
        return result;
    }

    private static Dictionary<RowContentHash, List<int>> GroupHashes(RowContentHash[] hashes)
    {
        var result = new Dictionary<RowContentHash, List<int>>(hashes.Length);
        for (var index = 0; index < hashes.Length; index++)
        {
            var hash = hashes[index];
            if (!result.TryGetValue(hash, out var group)) result.Add(hash, group = new List<int>(1));
            group.Add(index);
        }
        return result;
    }

    private static string? Key(ExcelRow row, int[] columns)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < columns.Length; index++)
        {
            if (!row.Cells.TryGetCell(columns[index], out var cell)
                || string.IsNullOrWhiteSpace(cell.DisplayValue)) return null;
            Append(builder, cell.DataType);
            Append(builder, cell.DisplayValue);
        }
        return builder.ToString();
    }

    private static bool TryGetNonEmptyCell(ExcelCellRow cells, int column, out ExcelCell cell)
    {
        if (cells.TryGetCell(column, out cell)
            && !SpreadsheetDiffEngine.IsEmptyCell(cell, compareFormatting: false))
        {
            return true;
        }

        cell = default;
        return false;
    }

    private static RowContentHash ComputeContentHash(ExcelRow row, int[] columns)
    {
        ulong h1 = 14695981039346656037UL;
        ulong h2 = 0x9E3779B97F4A7C15UL;
        var cells = row.Cells;
        for (var index = 0; index < columns.Length; index++)
        {
            if (TryGetNonEmptyCell(cells, columns[index], out var cell))
            {
                MixMarker(ref h1, ref h2, 1UL);
                MixString(ref h1, ref h2, cell.DataType);
                MixString(ref h1, ref h2, cell.Formula is null ? cell.DisplayValue : "<formula>");
            }
            else
            {
                MixMarker(ref h1, ref h2, 0UL);
            }
        }

        return new RowContentHash(h1, h2);
    }

    private static bool RowsEqual(ExcelRow oldRow, ExcelRow newRow, int[] oldColumns, int[] newColumns)
    {
        var oldCells = oldRow.Cells;
        var newCells = newRow.Cells;
        for (var index = 0; index < oldColumns.Length; index++)
        {
            var hasOld = TryGetNonEmptyCell(oldCells, oldColumns[index], out var left);
            var hasNew = TryGetNonEmptyCell(newCells, newColumns[index], out var right);
            if (hasOld != hasNew) return false;
            if (!hasOld) continue;
            if (!string.Equals(left.DataType, right.DataType, StringComparison.Ordinal)) return false;
            var leftContent = left.Formula is null ? left.DisplayValue : "<formula>";
            var rightContent = right.Formula is null ? right.DisplayValue : "<formula>";
            if (!string.Equals(leftContent, rightContent, StringComparison.Ordinal)) return false;
        }

        return true;
    }

    private static void MixMarker(ref ulong h1, ref ulong h2, ulong value)
    {
        h1 = (h1 ^ value) * 1099511628211UL;
        h2 = ((h2 << 5) + h2) ^ (value + 0x517CC1B727220A95UL);
    }

    private static void MixString(ref ulong h1, ref ulong h2, string value)
    {
        MixMarker(ref h1, ref h2, (ulong)(uint)value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var ch = (ulong)value[index];
            h1 = (h1 ^ ch) * 1099511628211UL;
            h2 = ((h2 << 7) | (h2 >> 57)) ^ (ch * 0xBF58476D1CE4E5B9UL);
        }
    }

    private static double Similarity(ExcelRow oldRow, ExcelRow newRow, int[] oldColumns, int[] newColumns)
    {
        var comparable = 0;
        var equal = 0;
        var oldCells = oldRow.Cells;
        var newCells = newRow.Cells;
        for (var index = 0; index < oldColumns.Length; index++)
        {
            var hasOld = TryGetNonEmptyCell(oldCells, oldColumns[index], out var left);
            var hasNew = TryGetNonEmptyCell(newCells, newColumns[index], out var right);
            if (!hasOld && !hasNew) continue;
            comparable++;
            if (hasOld && hasNew
                && string.Equals(left.DisplayValue, right.DisplayValue, StringComparison.Ordinal)
                && string.Equals(left.DataType, right.DataType, StringComparison.Ordinal))
            {
                equal++;
            }
        }
        return comparable == 0 ? 1 : (double)equal / comparable;
    }

    private static void Append(StringBuilder builder, string value) => builder.Append(value.Length).Append(':').Append(value);
}

using System.Globalization;
using System.Text;
using Differ.Core.Algorithms;
using Differ.Core.Models;
using Differ.Formats.Excel.Resources;

namespace Differ.Formats.Excel;

internal sealed record SpreadsheetComparison(
    IReadOnlyList<DiffNode> Nodes,
    IReadOnlyList<string> Sections,
    IReadOnlyList<TabularDiffSection> TabularSections,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Comparison pipeline shared by every spreadsheet extractor. Sheet pairing,
/// row alignment, tabular sections and diff nodes only depend on the
/// parser-agnostic <see cref="ExcelLogicalWorkbook"/> model.
/// </summary>
internal static class SpreadsheetDiffEngine
{
    private static readonly string[] ColumnLetters = CreateColumnLetters(1024);
    private static readonly CompositeFormat FormulaDetailsFormat =
        CompositeFormat.Parse(ExcelStrings.AdapterFormulaDetailsFormat);

    private static string[] CreateColumnLetters(int count)
    {
        var result = new string[count];
        for (var index = 0; index < count; index++)
        {
            result[index] = ComputeColumnLetter(index);
        }

        return result;
    }

    private static string ComputeColumnLetter(int zeroBasedColumn)
    {
        Span<char> buffer = stackalloc char[4];
        var position = buffer.Length;
        var column = zeroBasedColumn;
        do
        {
            buffer[--position] = (char)('A' + (column % 26));
            column = (column / 26) - 1;
        }
        while (column >= 0);

        return new string(buffer[position..]);
    }

    public static SpreadsheetComparison Compare(
        ExcelLogicalWorkbook oldWorkbook,
        ExcelLogicalWorkbook newWorkbook,
        DiffOptions options,
        CancellationToken cancellationToken,
        bool logicalMapping = true,
        string? fileName = null)
    {
        var sheetPairs = PairSheets(oldWorkbook.Sheets, newWorkbook.Sheets)
            .OrderBy(pair => pair.NewSheet?.Index ?? int.MaxValue)
            .ThenBy(pair => pair.OldSheet?.Index ?? int.MaxValue)
            .ToList();
        var nodes = new List<DiffNode>();
        var sections = new List<string>(sheetPairs.Count);
        var tabularSections = new List<TabularDiffSection>(sheetPairs.Count);
        var warnings = oldWorkbook.Warnings
            .Concat(newWorkbook.Warnings)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var deferredSheets = logicalMapping ? new List<DeferredSheetNodeSource>(sheetPairs.Count) : null;
        var unchangedPacked = logicalMapping ? new List<ulong>() : null;
        long totalGridCells = 0;

        foreach (var rawPair in sheetPairs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pair = TrimTrailingEmptyRows(rawPair, options.CompareFormatting);
            var sectionName = pair.NewSheet?.Name ?? pair.OldSheet!.Name;
            sections.Add(sectionName);
            if (logicalMapping)
            {
                var sheetIndex = deferredSheets!.Count;
                var mapped = LogicalSpreadsheetComparer.Compare(
                    pair,
                    options,
                    fileName,
                    warnings,
                    totalGridCells,
                    sheetIndex,
                    unchangedPacked!,
                    cancellationToken);
                deferredSheets.Add(mapped.DeferredSource);
                totalGridCells += (long)mapped.Section.Rows.Count * mapped.Section.Columns.Count;
                var metadataStart = nodes.Count;
                AppendSheetDiff(pair, [], options, nodes, cancellationToken);
                for (var metadataIndex = metadataStart; metadataIndex < nodes.Count; metadataIndex++)
                    nodes[metadataIndex] = nodes[metadataIndex] with { SectionKey = sectionName };
                nodes.AddRange(mapped.Nodes);
                tabularSections.Add(mapped.Section);
                continue;
            }
            var columns = CreateColumns(pair, options.CompareFormatting);
            // Check the input rectangle before row alignment, then account
            // for insertion/deletion placeholders before allocating cells.
            SpreadsheetGridBudget.Validate(
                Math.Max(pair.OldSheet?.Rows.Count ?? 0, pair.NewSheet?.Rows.Count ?? 0),
                columns.Length,
                totalGridCells + (long)Math.Max(pair.OldSheet?.Rows.Count ?? 0,
                    pair.NewSheet?.Rows.Count ?? 0) * columns.Length);
            var rowMatches = AlignRows(pair, options, warnings, cancellationToken, out var keyed);
            totalGridCells += (long)rowMatches.Count * columns.Length;
            SpreadsheetGridBudget.Validate(rowMatches.Count, columns.Length, totalGridCells);
            var firstNodeIndex = nodes.Count;
            var movedRows = keyed ? AppendRowOrderDiff(sectionName, rowMatches, nodes, cancellationToken) : null;
            AppendSheetDiff(pair, rowMatches, options, nodes, cancellationToken);
            for (var nodeIndex = firstNodeIndex; nodeIndex < nodes.Count; nodeIndex++)
            {
                if (nodes[nodeIndex].SectionKey == sectionName)
                {
                    continue;
                }

                nodes[nodeIndex] = nodes[nodeIndex] with { SectionKey = sectionName };
            }

            tabularSections.Add(
                CreateTabularSection(pair, rowMatches, movedRows, columns, options, cancellationToken));
        }

        if (oldWorkbook.HasFormulas || newWorkbook.HasFormulas)
        {
            warnings.Add(ExcelStrings.AdapterFormulaWarning);
        }

        IReadOnlyList<DiffNode> resultNodes = unchangedPacked is { Count: > 0 }
            ? new DeferredSpreadsheetNodeList(nodes, deferredSheets!.ToArray(), unchangedPacked.ToArray())
            : nodes;

        return new SpreadsheetComparison(resultNodes, sections, tabularSections, warnings);
    }

    public static string BuildRowSignature(ExcelCellRow cells)
    {
        if (cells.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var cell in cells.Values)
        {
            if (string.IsNullOrEmpty(cell.DisplayValue) && cell.Formula is null)
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append('\u001f');
            }

            builder.Append(cell.Column)
                .Append(':')
                .Append(Normalize(cell.DisplayValue))
                .Append(':')
                .Append(Normalize(cell.Formula));
        }

        return builder.ToString();
    }

    public static string BuildRowSignature(IEnumerable<ExcelCell> cells)
    {
        return string.Join(
            "\u001f",
            cells
                .OrderBy(cell => cell.ColumnNumber)
                .Where(cell => !string.IsNullOrEmpty(cell.DisplayValue) || cell.Formula is not null)
                .Select(cell =>
                    $"{cell.Column}:{Normalize(cell.DisplayValue)}:{Normalize(cell.Formula)}"));
    }

    public static string BuildSheetSignature(IEnumerable<ExcelRow> rows)
    {
        return string.Join(
            "\u001e",
            rows.Take(100).Select(row => row.Signature));
    }

    public static string GetColumnName(string address)
    {
        var length = 0;
        while (length < address.Length && char.IsLetter(address[length]))
        {
            length++;
        }

        if (length == 0) return address;
        if (length == 1 && char.ToUpperInvariant(address[0]) is >= 'A' and <= 'Z' and var letter)
        {
            return ColumnLetters[letter - 'A'];
        }

        if (length == 2
            && char.ToUpperInvariant(address[0]) is >= 'A' and <= 'Z' and var first
            && char.ToUpperInvariant(address[1]) is >= 'A' and <= 'Z' and var second)
        {
            var zeroBased = ((first - 'A' + 1) * 26) + (second - 'A');
            if ((uint)zeroBased < (uint)ColumnLetters.Length)
            {
                return ColumnLetters[zeroBased];
            }
        }

        return address[..length].ToUpperInvariant();
    }

    public static string GetColumnLetter(int zeroBasedColumn)
    {
        if ((uint)zeroBasedColumn < (uint)ColumnLetters.Length)
        {
            return ColumnLetters[zeroBasedColumn];
        }

        return ComputeColumnLetter(zeroBasedColumn);
    }

    private static string Normalize(string? value)
    {
        return string.Join(
            ' ',
            (value ?? string.Empty).Split(
                [' ', '\t', '\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private static List<SheetPair> PairSheets(
        IReadOnlyList<ExcelSheet> oldSheets,
        IReadOnlyList<ExcelSheet> newSheets)
    {
        var result = new List<SheetPair>();
        var unmatchedNew = new HashSet<ExcelSheet>(newSheets);

        foreach (var oldSheet in oldSheets)
        {
            var exact = unmatchedNew.FirstOrDefault(newSheet =>
                string.Equals(oldSheet.Name, newSheet.Name, StringComparison.Ordinal));
            if (exact is not null)
            {
                result.Add(new SheetPair(oldSheet, exact, IsRename: false));
                unmatchedNew.Remove(exact);
                continue;
            }

            var candidate = unmatchedNew
                .Select(newSheet => new
                {
                    Sheet = newSheet,
                    Score = TextSimilarity.Jaccard(oldSheet.Signature, newSheet.Signature)
                })
                .OrderByDescending(item => item.Score)
                .FirstOrDefault();
            if (candidate is not null && candidate.Score >= 0.6)
            {
                result.Add(new SheetPair(oldSheet, candidate.Sheet, IsRename: true));
                unmatchedNew.Remove(candidate.Sheet);
            }
            else
            {
                result.Add(new SheetPair(oldSheet, null, IsRename: false));
            }
        }

        result.AddRange(unmatchedNew.Select(newSheet =>
            new SheetPair(null, newSheet, IsRename: false)));
        return result;
    }

    private static IReadOnlyList<SequenceMatch<ExcelRow>> AlignRows(
        SheetPair pair,
        DiffOptions options,
        List<string> warnings,
        CancellationToken cancellationToken,
        out bool keyed)
    {
        keyed = false;
        if (options.KeyColumns is { Count: > 0 }
            && pair.OldSheet is not null && pair.NewSheet is not null)
        {
            if (KeyedRowAligner.TryAlign(pair.OldSheet, pair.NewSheet, options.KeyColumns,
                    cancellationToken, out var keyedMatches, out var warning))
            {
                keyed = true;
                return keyedMatches;
            }

            if (warning is not null)
            {
                warnings.Add(warning);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return SequenceAligner.Align(
            pair.OldSheet?.Rows ?? [],
            pair.NewSheet?.Rows ?? [],
            row => row.Signature,
            (left, right) => TextSimilarity.Jaccard(
                left.Signature,
                right.Signature),
            replacementThreshold: 0.15,
            cancellationToken: cancellationToken);
    }

    private static HashSet<int>? AppendRowOrderDiff(
        string sheet,
        IReadOnlyList<SequenceMatch<ExcelRow>> matches,
        List<DiffNode> nodes,
        CancellationToken cancellationToken)
    {
        // Keyed CSV rows retain BASE reading order. Only crossings among
        // paired rows count as a reorder, never offsets from adding/deleting.
        var inCurrentOrder = new SequenceMatch<ExcelRow>?[matches.Count];
        var previous = -1;
        var reordered = false;
        foreach (var match in matches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (match.OldIndex is null || match.NewIndex is not int current) continue;
            if (previous > current) reordered = true;
            previous = current;
            inCurrentOrder[current] = match;
        }
        if (!reordered) return null;

        // Use the same tie-break as Excel while leaving the grid in BASE order.
        var pairs = new List<SequenceMatch<ExcelRow>>();
        var positions = new List<int>();
        foreach (var match in inCurrentOrder)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (match?.OldIndex is not int original) continue;
            pairs.Add(match);
            positions.Add(original);
        }
        var stable = SequenceAligner.LongestIncreasingSubsequenceMask(positions, cancellationToken);
        var moved = new HashSet<int>();
        for (var index = 0; index < stable.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!stable[index]) moved.Add(positions[index]);
        }

        var (before, after) = FormatRowOrder(pairs.Select((pair, index) =>
            (checked((int)pair.OldItem!.RowIndex), checked((int)pair.NewItem!.RowIndex), !stable[index])),
            cancellationToken);
        var category = ExcelStrings.MappingRecordOrderLabel;
        nodes.Add(new DiffNode
        {
            StableId = $"row-order:{sheet}",
            Path = $"{sheet}/{category}",
            Kind = DiffKind.Moved,
            OldValue = before,
            NewValue = after,
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["structure.kind"] = category }
        });
        return moved;
    }

    internal static (string OldValue, string NewValue) FormatRowOrder(
        IEnumerable<(int Old, int New, bool Moved)> pairedRows,
        CancellationToken cancellationToken)
    {
        // Details preview the first 40 moves. The grid retains every row.
        var originals = new List<int>();
        var preview = new List<(int Old, int New, int NewRank)>();
        foreach (var (oldRow, newRow, moved) in pairedRows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            originals.Add(oldRow);
            if (moved && preview.Count < 40)
                preview.Add((oldRow, newRow, originals.Count));
        }

        // A deletion/insertion can offset a move, leaving the physical row
        // unchanged. In that case also show its rank among paired records.
        if (preview.Any(row => row.Old == row.New)) originals.Sort();
        var before = new List<string>(preview.Count);
        var after = new List<string>(preview.Count);
        foreach (var row in preview)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.Old == row.New)
            {
                var oldRank = originals.BinarySearch(row.Old) + 1;
                before.Add($"{row.Old} ({oldRank}/{originals.Count})");
                after.Add($"{row.New} ({row.NewRank}/{originals.Count})");
            }
            else
            {
                before.Add(row.Old.ToString(CultureInfo.InvariantCulture));
                after.Add(row.New.ToString(CultureInfo.InvariantCulture));
            }
        }
        return (string.Join(", ", before), string.Join(", ", after));
    }

    private static TabularDiffSection CreateTabularSection(
        SheetPair pair,
        IReadOnlyList<SequenceMatch<ExcelRow>> rowMatches,
        HashSet<int>? movedRows,
        string[] columns,
        DiffOptions options,
        CancellationToken cancellationToken)
    {
        var sectionName = pair.NewSheet?.Name ?? pair.OldSheet!.Name;
        var columnNumbers = new int[columns.Length];
        for (var index = 0; index < columns.Length; index++)
        {
            columnNumbers[index] = SpreadsheetGridBudget.ColumnNumber(columns[index]);
        }

        var rows = new List<TabularDiffRow>(rowMatches.Count);
        foreach (var match in rowMatches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = CreateTabularRow(sectionName, match, columns, columnNumbers, options.CompareFormatting);
            if (row.Kind == DiffKind.Unchanged && match.OldIndex is int index && movedRows?.Contains(index) == true)
                row = row with { Kind = DiffKind.Moved };
            rows.Add(row);
        }

        return new TabularDiffSection
        {
            Key = sectionName,
            Columns = columns,
            Rows = rows
        };
    }

    private static string[] CreateColumns(SheetPair pair, bool compareFormatting)
    {
        var first = int.MaxValue;
        var last = 0;
        GetColumnBounds(pair.OldSheet, compareFormatting, ref first, ref last);
        GetColumnBounds(pair.NewSheet, compareFormatting, ref first, ref last);

        if (last == 0)
        {
            return (pair.OldSheet?.Rows.Count ?? 0) + (pair.NewSheet?.Rows.Count ?? 0) > 0 ? ["A"] : [];
        }

        SpreadsheetGridBudget.Validate(0, last - first + 1, 0);
        var result = new string[last - first + 1];
        for (var index = 0; index < result.Length; index++)
        {
            result[index] = GetColumnLetter(first - 1 + index);
        }

        return result;
    }

    internal static void GetColumnBounds(
        ExcelSheet? sheet,
        bool compareFormatting,
        ref int first,
        ref int last)
    {
        if (sheet is null)
        {
            return;
        }

        foreach (var row in sheet.Rows)
        {
            if (row.Cells.Count == 0)
            {
                continue;
            }

            if (compareFormatting)
            {
                if (row.Cells.MinColumn < first) first = row.Cells.MinColumn;
                if (row.Cells.MaxColumn > last) last = row.Cells.MaxColumn;
                continue;
            }

            foreach (var cell in row.Cells.Values)
            {
                if (IsEmptyCell(cell, compareFormatting: false))
                {
                    continue;
                }

                if (cell.ColumnNumber < first) first = cell.ColumnNumber;
                if (cell.ColumnNumber > last) last = cell.ColumnNumber;
            }
        }
    }

    private static SheetPair TrimTrailingEmptyRows(SheetPair pair, bool compareFormatting)
    {
        if (compareFormatting)
        {
            return pair;
        }

        var keepThrough = Math.Max(
            LastSignificantRowIndex(pair.OldSheet),
            LastSignificantRowIndex(pair.NewSheet));
        var oldSheet = TrimSheetRows(pair.OldSheet, keepThrough);
        var newSheet = TrimSheetRows(pair.NewSheet, keepThrough);
        return ReferenceEquals(oldSheet, pair.OldSheet) && ReferenceEquals(newSheet, pair.NewSheet)
            ? pair
            : pair with { OldSheet = oldSheet, NewSheet = newSheet };
    }

    private static uint LastSignificantRowIndex(ExcelSheet? sheet)
    {
        if (sheet is null)
        {
            return 0;
        }

        for (var index = sheet.Rows.Count - 1; index >= 0; index--)
        {
            var row = sheet.Rows[index];
            if (HasSignificantContent(row, compareFormatting: false))
            {
                return row.RowIndex;
            }
        }

        return 0;
    }

    private static ExcelSheet? TrimSheetRows(ExcelSheet? sheet, uint keepThrough)
    {
        if (sheet is null || sheet.Rows.Count == 0)
        {
            return sheet;
        }

        if (sheet.Rows[^1].RowIndex <= keepThrough)
        {
            return sheet;
        }

        var count = sheet.Rows.Count;
        while (count > 0 && sheet.Rows[count - 1].RowIndex > keepThrough)
        {
            count--;
        }

        if (count == 0)
        {
            return sheet with { Rows = [] };
        }

        var trimmed = new ExcelRow[count];
        for (var index = 0; index < count; index++)
        {
            trimmed[index] = sheet.Rows[index];
        }

        return sheet with { Rows = trimmed };
    }

    internal static bool HasSignificantContent(ExcelRow row, bool compareFormatting)
    {
        if (row.Hidden)
        {
            return true;
        }

        foreach (var cell in row.Cells.Values)
        {
            if (!IsEmptyCell(cell, compareFormatting))
            {
                return true;
            }
        }

        return false;
    }

    private static TabularDiffRow CreateTabularRow(
        string sectionName,
        SequenceMatch<ExcelRow> match,
        string[] columns,
        int[] columnNumbers,
        bool compareFormatting)
    {
        var oldRow = match.OldItem;
        var newRow = match.NewItem;
        var oldRowIndex = oldRow is null ? (int?)null : checked((int)oldRow.RowIndex);
        var newRowIndex = newRow is null ? (int?)null : checked((int)newRow.RowIndex);
        var cells = new CompactTabularCell[columns.Length];
        for (var index = 0; index < columns.Length; index++)
        {
            var colNumber = columnNumbers[index];
            ExcelCell? oldCell = oldRow is not null && oldRow.Cells.TryGetCell(colNumber, out var foundOld)
                ? foundOld : null;
            ExcelCell? newCell = newRow is not null && newRow.Cells.TryGetCell(colNumber, out var foundNew)
                ? foundNew : null;

            var kind = DetermineCellKind(
                oldCell,
                newCell,
                compareFormatting);

            cells[index] = new CompactTabularCell(
                FormatGridCellValue(oldCell),
                FormatGridCellValue(newCell),
                FormatCellValue(oldCell),
                FormatCellValue(newCell),
                kind,
                IsStructuralReferenceAdjustment: false,
                SpreadsheetCellChange.None);
        }

        var rowKind = DetermineRowKind(match, cells);
        return new TabularDiffRow
        {
            StableId = $"table-row:{sectionName}:{oldRow?.RowIndex}:{newRow?.RowIndex}",
            OldIndex = oldRowIndex,
            NewIndex = newRowIndex,
            Kind = rowKind,
            Cells = new CompactTabularCellList(cells, columns, columns, columns, oldRowIndex, newRowIndex)
        };
    }

    private static DiffKind DetermineRowKind(
        SequenceMatch<ExcelRow> match,
        CompactTabularCell[] cells)
    {
        if (match.Kind == SequenceMatchKind.Added)
        {
            return DiffKind.Added;
        }

        if (match.Kind == SequenceMatchKind.Deleted)
        {
            return DiffKind.Deleted;
        }

        if (match.OldItem?.Hidden != match.NewItem?.Hidden)
        {
            return DiffKind.Modified;
        }

        var hasConflict = false;
        var hasUnsupported = false;
        var hasModified = false;
        var hasAdded = false;
        var hasDeleted = false;
        var hasMoved = false;
        for (var index = 0; index < cells.Length; index++)
        {
            switch (cells[index].Kind)
            {
                case DiffKind.Conflict:
                    hasConflict = true;
                    break;
                case DiffKind.Unsupported:
                    hasUnsupported = true;
                    break;
                case DiffKind.Modified:
                    hasModified = true;
                    break;
                case DiffKind.Added:
                    hasAdded = true;
                    break;
                case DiffKind.Deleted:
                    hasDeleted = true;
                    break;
                case DiffKind.Moved:
                    hasMoved = true;
                    break;
            }
        }

        if (hasConflict)
        {
            return DiffKind.Conflict;
        }

        if (hasUnsupported)
        {
            return DiffKind.Unsupported;
        }

        if (hasModified || (hasAdded && hasDeleted))
        {
            return DiffKind.Modified;
        }

        if (hasAdded)
        {
            return DiffKind.Added;
        }

        if (hasDeleted)
        {
            return DiffKind.Deleted;
        }

        return hasMoved
            ? DiffKind.Moved
            : DiffKind.Unchanged;
    }

    private static void AppendSheetDiff(
        SheetPair pair,
        IReadOnlyList<SequenceMatch<ExcelRow>> rowMatches,
        DiffOptions options,
        List<DiffNode> nodes,
        CancellationToken cancellationToken)
    {
        if (pair.OldSheet is null)
        {
            nodes.Add(new DiffNode
            {
                StableId = $"sheet:{DiffKind.Added}:{pair.NewSheet!.Index}",
                Path = $"工作表：{pair.NewSheet.Name}",
                Kind = DiffKind.Added,
                NewValue = pair.NewSheet.Name
            });
        }
        else if (pair.NewSheet is null)
        {
            nodes.Add(new DiffNode
            {
                StableId = $"sheet:{DiffKind.Deleted}:{pair.OldSheet.Index}",
                Path = $"工作表：{pair.OldSheet.Name}",
                Kind = DiffKind.Deleted,
                OldValue = pair.OldSheet.Name
            });
        }
        else
        {
            var oldSheet = pair.OldSheet;
            var newSheet = pair.NewSheet;
            if (pair.IsRename)
            {
                nodes.Add(new DiffNode
                {
                    StableId = $"sheet-rename:{oldSheet.Index}:{newSheet.Index}",
                    Path = $"工作表：{oldSheet.Name} → {newSheet.Name}",
                    Kind = DiffKind.Modified,
                    OldValue = oldSheet.Name,
                    NewValue = newSheet.Name
                });
            }

            if (oldSheet.Index != newSheet.Index)
            {
                nodes.Add(new DiffNode
                {
                    StableId = $"sheet-order:{oldSheet.Index}:{newSheet.Index}:{newSheet.Name}",
                    Path = $"工作表顺序：{newSheet.Name}",
                    Kind = DiffKind.Moved,
                    OldValue = oldSheet.Index.ToString(CultureInfo.InvariantCulture),
                    NewValue = newSheet.Index.ToString(CultureInfo.InvariantCulture),
                    OldIndex = oldSheet.Index,
                    NewIndex = newSheet.Index
                });
            }
        }

        var oldSheetName = pair.OldSheet?.Name ?? pair.NewSheet!.Name;
        var newSheetName = pair.NewSheet?.Name ?? pair.OldSheet!.Name;
        foreach (var match in rowMatches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppendRowDiff(oldSheetName, newSheetName, match, options, nodes);
        }

        if (pair.OldSheet is not null && pair.NewSheet is not null)
        {
            AppendSetDiff(
                pair.NewSheet.Name,
                "合并区域",
                pair.OldSheet.MergedRanges,
                pair.NewSheet.MergedRanges,
                nodes);
            AppendSetDiff(
                pair.NewSheet.Name,
                "隐藏列",
                ExpandHiddenColumns(pair.OldSheet.HiddenColumns),
                ExpandHiddenColumns(pair.NewSheet.HiddenColumns),
                nodes);
        }
    }

    private static void AppendRowDiff(
        string oldSheetName,
        string newSheetName,
        SequenceMatch<ExcelRow> match,
        DiffOptions options,
        List<DiffNode> nodes)
    {
        if (match.Kind == SequenceMatchKind.Added)
        {
            var firstNode = nodes.Count;
            foreach (var cell in match.NewItem!.Cells.Values)
            {
                if (IsEmptyCell(cell, options.CompareFormatting))
                {
                    continue;
                }

                nodes.Add(CreateCellNode(
                    oldSheetName,
                    newSheetName,
                    null,
                    cell,
                    DiffKind.Added,
                    options));
            }

            if (nodes.Count == firstNode)
            {
                nodes.Add(CreateEmptyRowNode(newSheetName, match));
            }

            return;
        }

        if (match.Kind == SequenceMatchKind.Deleted)
        {
            var firstNode = nodes.Count;
            foreach (var cell in match.OldItem!.Cells.Values)
            {
                if (IsEmptyCell(cell, options.CompareFormatting))
                {
                    continue;
                }

                nodes.Add(CreateCellNode(
                    oldSheetName,
                    newSheetName,
                    cell,
                    null,
                    DiffKind.Deleted,
                    options));
            }

            if (nodes.Count == firstNode)
            {
                nodes.Add(CreateEmptyRowNode(oldSheetName, match));
            }

            return;
        }

        var oldRow = match.OldItem!;
        var newRow = match.NewItem!;
        using var oldEnum = oldRow.Cells.Values.GetEnumerator();
        using var newEnum = newRow.Cells.Values.GetEnumerator();
        var hasOld = oldEnum.MoveNext();
        var hasNew = newEnum.MoveNext();
        while (hasOld || hasNew)
        {
            ExcelCell? oldCell;
            ExcelCell? newCell;
            if (hasOld && (!hasNew || oldEnum.Current.ColumnNumber < newEnum.Current.ColumnNumber))
            {
                oldCell = oldEnum.Current;
                newCell = null;
                hasOld = oldEnum.MoveNext();
            }
            else if (hasNew && (!hasOld || newEnum.Current.ColumnNumber < oldEnum.Current.ColumnNumber))
            {
                oldCell = null;
                newCell = newEnum.Current;
                hasNew = newEnum.MoveNext();
            }
            else
            {
                oldCell = oldEnum.Current;
                newCell = newEnum.Current;
                hasOld = oldEnum.MoveNext();
                hasNew = newEnum.MoveNext();
            }

            var kind = DetermineCellKind(oldCell, newCell, options.CompareFormatting);

            if (!options.IncludeUnchanged && kind == DiffKind.Unchanged)
            {
                continue;
            }

            nodes.Add(CreateCellNode(
                oldSheetName,
                newSheetName,
                oldCell,
                newCell,
                kind,
                options));
        }

        if (oldRow.Hidden != newRow.Hidden)
        {
            nodes.Add(new DiffNode
            {
                StableId = $"row-hidden:{oldSheetName}:{oldRow.RowIndex}:{newRow.RowIndex}",
                Path = $"{newSheetName}/行隐藏状态",
                Kind = DiffKind.Modified,
                OldValue = $"行 {oldRow.RowIndex}: {oldRow.Hidden}",
                NewValue = $"行 {newRow.RowIndex}: {newRow.Hidden}"
            });
        }
    }

    internal static DiffNode CreateCellNode(
        string oldSheetName,
        string newSheetName,
        ExcelCell? oldCell,
        ExcelCell? newCell,
        DiffKind kind,
        DiffOptions options)
    {
        var oldAddress = oldCell?.Address;
        var newAddress = newCell?.Address;
        var path = oldAddress == newAddress || oldAddress is null
            ? $"{newSheetName}!{newAddress ?? oldAddress}"
            : newAddress is null
                ? $"{oldSheetName}!{oldAddress}"
                : $"{oldSheetName}!{oldAddress} → {newSheetName}!{newAddress}";

        var metadata = new Dictionary<string, string>(options.CompareFormatting ? 11 : 9)
        {
            ["old.address"] = oldAddress ?? string.Empty,
            ["new.address"] = newAddress ?? string.Empty,
            ["column"] = newCell?.Column ?? oldCell?.Column ?? string.Empty,
            ["old.formula"] = oldCell?.Formula ?? string.Empty,
            ["new.formula"] = newCell?.Formula ?? string.Empty,
            ["old.type"] = oldCell?.DataType ?? string.Empty,
            ["new.type"] = newCell?.DataType ?? string.Empty,
            ["old.comment"] = oldCell?.Comment ?? string.Empty,
            ["new.comment"] = newCell?.Comment ?? string.Empty
        };
        if (options.CompareFormatting)
        {
            metadata["old.style"] =
                oldCell?.StyleSignature ?? string.Empty;
            metadata["new.style"] =
                newCell?.StyleSignature ?? string.Empty;
        }

        return new DiffNode
        {
            StableId = $"cell:{oldSheetName}:{oldAddress}:{newSheetName}:{newAddress}",
            Path = path,
            Kind = kind,
            OldValue = FormatCellValue(oldCell),
            NewValue = FormatCellValue(newCell),
            OldIndex = oldCell?.RowNumber,
            NewIndex = newCell?.RowNumber,
            SectionKey = newSheetName,
            Metadata = metadata
        };
    }

    internal static DiffKind DetermineCellKind(
        ExcelCell? oldCell,
        ExcelCell? newCell,
        bool compareFormatting)
    {
        if (IsEmptyCell(oldCell, compareFormatting) && IsEmptyCell(newCell, compareFormatting)
            && (!compareFormatting || oldCell is not { } oldEmpty || newCell is not { } newEmpty
                || string.Equals(oldEmpty.StyleSignature, newEmpty.StyleSignature, StringComparison.Ordinal)))
        {
            return DiffKind.Unchanged;
        }

        if (oldCell is null && newCell is null)
        {
            return DiffKind.Unchanged;
        }

        if (oldCell is not { } left)
        {
            return DiffKind.Added;
        }

        if (newCell is not { } right)
        {
            return DiffKind.Deleted;
        }

        var equal = string.Equals(
                left.DisplayValue,
                right.DisplayValue,
                StringComparison.Ordinal)
            && string.Equals(left.Formula, right.Formula, StringComparison.Ordinal)
            && string.Equals(left.DataType, right.DataType, StringComparison.Ordinal)
            && string.Equals(left.Comment, right.Comment, StringComparison.Ordinal)
            && (!compareFormatting || string.Equals(
                left.StyleSignature, right.StyleSignature, StringComparison.Ordinal));
        return equal ? DiffKind.Unchanged : DiffKind.Modified;
    }

    internal static bool IsEmptyCell(ExcelCell? cell, bool compareFormatting)
    {
        if (cell is not { } value)
        {
            return true;
        }

        return !value.PreserveEmpty
            && string.IsNullOrEmpty(value.DisplayValue) && value.Formula is null
            && string.IsNullOrEmpty(value.Comment)
            && (!compareFormatting || string.Equals(
                value.StyleSignature, value.DefaultStyleSignature, StringComparison.Ordinal));
    }

    private static DiffNode CreateEmptyRowNode(string sheet, SequenceMatch<ExcelRow> match)
    {
        var added = match.Kind == SequenceMatchKind.Added;
        var row = added ? match.NewItem! : match.OldItem!;
        return new DiffNode
        {
            StableId = $"empty-row:{sheet}:{match.Kind}:{row.RowIndex}",
            Path = $"{sheet}!{row.RowIndex}",
            Kind = added ? DiffKind.Added : DiffKind.Deleted,
            OldIndex = added ? null : checked((int)row.RowIndex),
            NewIndex = added ? checked((int)row.RowIndex) : null,
            OldValue = added ? null : ExcelStrings.AdapterEmptyRow,
            NewValue = added ? ExcelStrings.AdapterEmptyRow : null
        };
    }

    private static string[] ExpandHiddenColumns(IReadOnlyList<string> ranges)
    {
        var columns = new SortedSet<int>();
        foreach (var range in ranges)
        {
            var bounds = range.Split(':');
            if (bounds.Length != 2
                || !int.TryParse(bounds[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first)
                || !int.TryParse(bounds[1], NumberStyles.None, CultureInfo.InvariantCulture, out var last)
                || first < 1 || last < first || last > DiffPerformanceOptions.MaximumTabularColumns)
            {
                throw new Differ.Core.Security.StructuralParseException(ExcelStrings.AdapterInvalidAddress);
            }

            for (var column = first; column <= last; column++)
            {
                columns.Add(column);
            }
        }

        return columns.Select(column => GetColumnLetter(column - 1)).ToArray();
    }

    private static void AppendSetDiff(
        string sheetName,
        string category,
        IReadOnlyList<string> oldValues,
        IReadOnlyList<string> newValues,
        List<DiffNode> nodes)
    {
        foreach (var removed in oldValues.Except(newValues, StringComparer.Ordinal))
        {
            nodes.Add(new DiffNode
            {
                StableId = $"{category}:deleted:{sheetName}:{removed}",
                Path = $"{sheetName}/{category}",
                Kind = DiffKind.Deleted,
                OldValue = removed
            });
        }

        foreach (var added in newValues.Except(oldValues, StringComparer.Ordinal))
        {
            nodes.Add(new DiffNode
            {
                StableId = $"{category}:added:{sheetName}:{added}",
                Path = $"{sheetName}/{category}",
                Kind = DiffKind.Added,
                NewValue = added
            });
        }
    }

    internal static string? FormatCellValue(ExcelCell? cell)
    {
        if (cell is not { } value)
        {
            return null;
        }

        return value.Formula is null
            ? value.DisplayValue
            : string.Format(
                CultureInfo.CurrentCulture,
                FormulaDetailsFormat,
                value.Formula,
                value.DisplayValue);
    }

    internal static string? FormatGridCellValue(ExcelCell? cell)
    {
        if (cell is not { } value)
        {
            return null;
        }

        return value.Formula is null
            ? value.DisplayValue
            : $"={value.Formula}";
    }
}


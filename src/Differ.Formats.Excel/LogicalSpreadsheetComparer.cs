using System.Globalization;
using Differ.Core.Diagnostics;
using Differ.Core.Models;
using Differ.Formats.Excel.Resources;

namespace Differ.Formats.Excel;

internal sealed record LogicalSpreadsheetComparison(
    TabularDiffSection Section,
    IReadOnlyList<DiffNode> Nodes,
    DeferredSheetNodeSource DeferredSource);

/// <summary>A single mapped cell pass feeds the grid, counts and navigation.</summary>
internal static class LogicalSpreadsheetComparer
{
    public static LogicalSpreadsheetComparison Compare(
        SheetPair pair,
        DiffOptions options,
        string? fileName,
        List<string> warnings,
        long priorGridCells,
        int sheetIndex,
        List<ulong> unchangedPacked,
        CancellationToken cancellationToken)
    {
        var sheet = pair.NewSheet?.Name ?? pair.OldSheet!.Name;
        ColumnMapping mapping;
        using (ComparisonMetrics.Measure("excel.columns", "Excel"))
            mapping = LogicalColumnMapper.Build(pair, options, fileName, warnings, cancellationToken);
        var columns = mapping.Columns;
        SpreadsheetGridBudget.Validate(Math.Max(pair.OldSheet?.Rows.Count ?? 0, pair.NewSheet?.Rows.Count ?? 0), columns.Length,
            priorGridCells + (long)Math.Max(pair.OldSheet?.Rows.Count ?? 0, pair.NewSheet?.Rows.Count ?? 0) * columns.Length);
        IReadOnlyList<MappedSpreadsheetRow> matches;
        using (ComparisonMetrics.Measure("excel.rows", "Excel", pair.NewSheet?.Rows.Count ?? 0))
            matches = LogicalRowMapper.Build(pair, mapping, warnings, cancellationToken);
        SpreadsheetGridBudget.Validate(matches.Count, columns.Length, priorGridCells + (long)matches.Count * columns.Length);

        // Pre-resolve column metadata arrays once so the inner row x column loop
        // performs O(1) integer indexing with zero per-cell string allocations.
        var columnCount = columns.Length;
        var columnKeys = new string[columnCount];
        var oldColumnLetters = new string?[columnCount];
        var newColumnLetters = new string?[columnCount];
        var oldColumnNumbers = new int[columnCount];
        var newColumnNumbers = new int[columnCount];
        var skipColumnNodes = new bool[columnCount];
        var columnIsAmbiguous = new bool[columnCount];
        for (var colIndex = 0; colIndex < columnCount; colIndex++)
        {
            var column = columns[colIndex];
            columnKeys[colIndex] = column.LogicalId;
            oldColumnLetters[colIndex] = column.OldColumn;
            newColumnLetters[colIndex] = column.NewColumn;
            oldColumnNumbers[colIndex] = column.OldColumn is not null
                ? SpreadsheetGridBudget.ColumnNumber(column.OldColumn) : 0;
            newColumnNumbers[colIndex] = column.NewColumn is not null
                ? SpreadsheetGridBudget.ColumnNumber(column.NewColumn) : 0;
            columnIsAmbiguous[colIndex] = column.Confidence == MappingConfidence.Ambiguous;
            skipColumnNodes[colIndex] = column.Kind is DiffKind.Added or DiffKind.Deleted || columnIsAmbiguous[colIndex];
        }

        // Lazy: avoid allocating two N-row Dictionaries when the sheet has no formulas.
        MappedFormulaComparer? formulas = null;
        var rows = new List<TabularDiffRow>(matches.Count);
        var rowMatchesArray = new SpreadsheetRowMatch[matches.Count];
        var nodes = new List<DiffNode>();
        var formulaUnsupported = false;
        var oldSheetName = pair.OldSheet?.Name ?? sheet;
        var compareFormatting = options.CompareFormatting;
        var includeUnchanged = options.IncludeUnchanged;

        using var cellMeasure = ComparisonMetrics.Measure("excel.cells", "Excel", (long)matches.Count * columnCount);
        foreach (var column in columns)
        {
            if (column.Kind is DiffKind.Added or DiffKind.Deleted)
                nodes.Add(StructureNode($"column:{sheet}:{column.LogicalId}", sheet, ExcelStrings.MappingColumnLabel, column.Kind,
                    column.OldColumn, column.NewColumn, null, null));
            if (column.Confidence == MappingConfidence.Ambiguous)
                nodes.Add(StructureNode($"column-ambiguous:{sheet}:{column.LogicalId}", sheet, ExcelStrings.MappingPendingColumnLabel, DiffKind.Conflict,
                    column.OldColumn, column.NewColumn, null, null));
        }
        if (columns.Any(column => column.Kind == DiffKind.Moved))
            nodes.Add(StructureNode($"column-order:{sheet}", sheet, ExcelStrings.MappingColumnOrderLabel, DiffKind.Moved,
                string.Join(", ", columns.Where(column => column.OldColumn is not null).OrderBy(column => SpreadsheetGridBudget.ColumnNumber(column.OldColumn!))
                    .Select(column => column.OldColumn + " " + column.FieldName)),
                string.Join(", ", columns.Where(column => column.NewColumn is not null).Select(column => column.NewColumn + " " + column.FieldName)), null, null));
        if (matches.Any(row => row.Match.Kind == DiffKind.Moved))
        {
            var (before, after) = SpreadsheetDiffEngine.FormatRowOrder(matches
                .Select(row => row.Match)
                .Where(match => !match.IsHeader && match.OldRow.HasValue && match.NewRow.HasValue)
                .Select(match => (match.OldRow!.Value, match.NewRow!.Value, match.Kind == DiffKind.Moved)), cancellationToken);
            nodes.Add(StructureNode($"row-order:{sheet}", sheet, ExcelStrings.MappingRecordOrderLabel, DiffKind.Moved,
                before, after, null, null));
        }

        for (var rowIndex = 0; rowIndex < matches.Count; rowIndex++)
        {
            if ((rowIndex & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            var row = matches[rowIndex];
            rowMatchesArray[rowIndex] = row.Match;
            var rowId = $"table-row:{sheet}:{row.Match.OldRow}:{row.Match.NewRow}";
            var rowIsStructural = row.Match.Kind is DiffKind.Added or DiffKind.Deleted;
            if (rowIsStructural)
                nodes.Add(StructureNode(rowId, sheet, row.Match.IsHeader ? ExcelStrings.MappingHeaderRowLabel : ExcelStrings.MappingDataRowLabel, row.Match.Kind,
                    row.Match.OldRow?.ToString(CultureInfo.InvariantCulture), row.Match.NewRow?.ToString(CultureInfo.InvariantCulture),
                    row.Match.OldRow, row.Match.NewRow));

            var cells = new CompactTabularCell[columnCount];
            var oldRow = row.Old;
            var newRow = row.New;
            var oldCells = oldRow?.Cells;
            var newCells = newRow?.Cells;
            var rowHasDiff = false;
            var rowHasConflict = false;

            for (var colIndex = 0; colIndex < columnCount; colIndex++)
            {
                var oldColNum = oldColumnNumbers[colIndex];
                var newColNum = newColumnNumbers[colIndex];
                ExcelCell? left = oldCells is not null && oldColNum > 0 && oldCells.TryGetCell(oldColNum, out var foundLeft)
                    ? foundLeft : null;
                ExcelCell? right = newCells is not null && newColNum > 0 && newCells.TryGetCell(newColNum, out var foundRight)
                    ? foundRight : null;

                var kind = SpreadsheetDiffEngine.DetermineCellKind(left, right, compareFormatting);
                var referenceAdjustment = false;
                if (left is { Formula: not null } leftFormula && right is { Formula: not null } rightFormula)
                {
                    formulas ??= new MappedFormulaComparer(columns, matches);
                    var equivalent = formulas.Equivalent(leftFormula.Formula, rightFormula.Formula, out var supported);
                    if (!supported && leftFormula.Formula != rightFormula.Formula) formulaUnsupported = true;
                    if (equivalent && leftFormula.Formula != rightFormula.Formula)
                    {
                        var normalizedRight = rightFormula with { Formula = leftFormula.Formula };
                        kind = SpreadsheetDiffEngine.DetermineCellKind(left, normalizedRight, compareFormatting);
                        referenceAdjustment = true;
                    }
                    else if (!equivalent) kind = DiffKind.Modified;
                }

                if (columnIsAmbiguous[colIndex]
                    && (kind != DiffKind.Unchanged
                        || !SpreadsheetDiffEngine.IsEmptyCell(left, compareFormatting)
                        || !SpreadsheetDiffEngine.IsEmptyCell(right, compareFormatting)))
                {
                    kind = DiffKind.Conflict;
                }
                var flags = CellChanges(left, right, kind, referenceAdjustment, compareFormatting);

                if (kind != DiffKind.Unchanged)
                {
                    rowHasDiff = true;
                    if (kind == DiffKind.Conflict) rowHasConflict = true;
                }

                string? oldGridValue;
                string? newGridValue;
                string? oldDetails;
                string? newDetails;
                if (kind == DiffKind.Unchanged && flags == SpreadsheetCellChange.None)
                {
                    oldGridValue = SpreadsheetDiffEngine.FormatGridCellValue(left);
                    newGridValue = SpreadsheetDiffEngine.FormatGridCellValue(right);
                    oldDetails = left is { Formula: not null } ? SpreadsheetDiffEngine.FormatCellValue(left) : oldGridValue;
                    newDetails = right is { Formula: not null } ? SpreadsheetDiffEngine.FormatCellValue(right) : newGridValue;
                }
                else
                {
                    oldGridValue = SpreadsheetDiffEngine.FormatGridCellValue(left);
                    newGridValue = SpreadsheetDiffEngine.FormatGridCellValue(right);
                    oldDetails = CellDetails(left, flags);
                    newDetails = CellDetails(right, flags);
                }

                cells[colIndex] = new CompactTabularCell(
                    oldGridValue,
                    newGridValue,
                    oldDetails,
                    newDetails,
                    kind,
                    referenceAdjustment,
                    flags);

                // Structural additions have one navigation event. Their values
                // remain complete in the grid, search and export projection.
                if (skipColumnNodes[colIndex] || rowIsStructural) continue;
                var column = columns[colIndex];
                if (referenceAdjustment)
                    nodes.Add(StructureNode($"formula-reference:{sheet}:{row.Match.LogicalId}:{column.LogicalId}", sheet,
                        ExcelStrings.MappingFormulaAdjustmentLabel, DiffKind.Moved, left?.Formula, right?.Formula, row.Match.OldRow, row.Match.NewRow));
                if (kind == DiffKind.Unchanged && !includeUnchanged) continue;
                if (!left.HasValue && !right.HasValue) continue;
                if (kind == DiffKind.Unchanged)
                {
                    if (left?.Formula is null && right?.Formula is null)
                    {
                        unchangedPacked.Add(DeferredSpreadsheetNodeList.Pack(sheetIndex, rowIndex, colIndex));
                    }
                    else
                    {
                        nodes.Add(new DiffNode
                        {
                            StableId = $"cell:{sheet}:{row.Match.LogicalId}:{column.LogicalId}",
                            Path = $"{sheet}!{Address(newRow, column.NewColumn) ?? Address(oldRow, column.OldColumn)}",
                            Kind = kind,
                            OldValue = left?.DisplayValue,
                            NewValue = right?.DisplayValue,
                            OldIndex = row.Match.OldRow,
                            NewIndex = row.Match.NewRow,
                            SectionKey = sheet
                        });
                    }
                }
                else
                {
                    var node = SpreadsheetDiffEngine.CreateCellNode(oldSheetName, sheet, left, right, kind, options);
                    var metadata = new Dictionary<string, string>(node.Metadata, StringComparer.Ordinal)
                    {
                        ["column"] = column.LogicalId,
                        ["change.kind"] = flags.ToString()
                    };
                    nodes.Add(node with { Metadata = metadata });
                }
            }

            var rowKind = row.Match.Kind;
            if (rowKind == DiffKind.Unchanged && rowHasDiff)
                rowKind = rowHasConflict ? DiffKind.Conflict : DiffKind.Modified;
            if (oldRow is not null && newRow is not null && oldRow.Hidden != newRow.Hidden)
            {
                rowKind = DiffKind.Modified;
                nodes.Add(StructureNode($"row-hidden:{sheet}:{row.Match.LogicalId}", sheet, ExcelStrings.MappingHiddenRowLabel, DiffKind.Modified,
                    oldRow.Hidden.ToString(), newRow.Hidden.ToString(), row.Match.OldRow, row.Match.NewRow));
            }
            rows.Add(new TabularDiffRow
            {
                StableId = rowId,
                OldIndex = row.Match.OldRow,
                NewIndex = row.Match.NewRow,
                Kind = rowKind,
                Cells = new CompactTabularCellList(
                    cells,
                    columnKeys,
                    oldColumnLetters,
                    newColumnLetters,
                    row.Match.OldRow,
                    row.Match.NewRow)
            });
        }

        if (formulaUnsupported)
            warnings.Add(string.Format(CultureInfo.CurrentCulture, ExcelStrings.MappingUnsupportedFormulaFormat, sheet));

        var section = new TabularDiffSection
        {
            Key = sheet,
            Columns = columns.Select(column => column.NewColumn ?? column.OldColumn!).ToArray(),
            Rows = rows,
            ColumnMatches = columns,
            RowMatches = rowMatchesArray,
            HeaderRow = mapping.Rule.HeaderRow,
            DataStartRow = mapping.Rule.DataStartRow,
            MappingDescription = mapping.Description,
            FrozenColumns = Math.Clamp(mapping.Rule.FrozenColumns, 0, columns.Length)
        };
        var deferredSource = new DeferredSheetNodeSource(sheet, rows, columns, rowMatchesArray);
        return new LogicalSpreadsheetComparison(section, nodes, deferredSource);
    }

    private static string? Address(ExcelRow? row, string? column) => row is not null && column is not null ? $"{column}{row.RowIndex}" : null;

    private static SpreadsheetCellChange CellChanges(ExcelCell? left, ExcelCell? right, DiffKind kind,
        bool referenceAdjustment, bool compareFormatting)
    {
        var result = referenceAdjustment ? SpreadsheetCellChange.StructuralReference : SpreadsheetCellChange.None;
        if (kind == DiffKind.Unchanged) return result;
        if (kind == DiffKind.Conflict) result |= SpreadsheetCellChange.Ambiguous;
        if (left?.DisplayValue != right?.DisplayValue) result |= SpreadsheetCellChange.Value;
        if (left is { } leftVal && right is { } rightVal && leftVal.DataType != rightVal.DataType) result |= SpreadsheetCellChange.Type;
        if (left?.Formula != right?.Formula && !referenceAdjustment) result |= SpreadsheetCellChange.Formula;
        if (left?.Comment != right?.Comment) result |= SpreadsheetCellChange.Comment;
        if (compareFormatting && left?.StyleSignature != right?.StyleSignature) result |= SpreadsheetCellChange.Formatting;
        return result;
    }

    private static string? CellDetails(ExcelCell? cell, SpreadsheetCellChange flags)
    {
        var value = SpreadsheetDiffEngine.FormatCellValue(cell);
        if (cell is not { } cellValue) return value;
        if ((flags & SpreadsheetCellChange.Formatting) != 0)
            value += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, ExcelStrings.MappingFormatDetails, cellValue.StyleSignature ?? string.Empty);
        if ((flags & SpreadsheetCellChange.Type) != 0)
            value += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, ExcelStrings.MappingTypeDetails, cellValue.DataType);
        if ((flags & SpreadsheetCellChange.Comment) != 0)
            value += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, ExcelStrings.MappingCommentDetails, cellValue.Comment ?? string.Empty);
        if ((flags & SpreadsheetCellChange.StructuralReference) != 0)
            value += Environment.NewLine + ExcelStrings.MappingFormulaAdjustmentLabel;
        return value;
    }

    private static DiffNode StructureNode(string id, string sheet, string category, DiffKind kind,
        string? oldValue, string? newValue, int? oldIndex, int? newIndex) => new()
        {
            StableId = id,
            Path = $"{sheet}/{category}",
            Kind = kind,
            SectionKey = sheet,
            OldValue = oldValue,
            NewValue = newValue,
            OldIndex = oldIndex,
            NewIndex = newIndex,
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["structure.kind"] = category }
        };
}

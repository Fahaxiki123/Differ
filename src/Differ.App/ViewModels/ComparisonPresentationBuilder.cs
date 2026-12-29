using System.Collections;
using System.Globalization;
using Differ.App.Resources;
using Differ.Core.Algorithms;
using Differ.Core.Models;
using Differ.Formats.Binary;

namespace Differ.App.ViewModels;

internal sealed record ComparisonPresentation(
    FileKind FileKind,
    IReadOnlyList<DiffRowViewModel> AllRows,
    DiffRowViewModel[] ChangedRows,
    IReadOnlyList<TextDiffRowViewModel> AllTextRows,
    TextDiffRowViewModel[] ChangedTextRows,
    IReadOnlyList<WordDisplayRowViewModel> AllWordRows,
    IReadOnlyList<WordDisplayRowViewModel> ChangedWordRows,
    IReadOnlyList<WorksheetTabViewModel> WorksheetTabs,
    string? FirstChangedSection,
    IReadOnlyList<string> Warnings,
    DiffSummary Summary,
    ReviewInteractionIndex InteractionIndex);

internal static class ComparisonPresentationBuilder
{
    private const double SpreadsheetColumnPadding = 26;
    private const double SpreadsheetTextUnitWidth = 7.2;
    private const double MaximumSpreadsheetColumnWidth = 312;

    public static ComparisonPresentation Build(
        DiffDocument document,
        CancellationToken cancellationToken,
        DiffOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);

        IReadOnlyList<DiffRowViewModel> allRows;
        DiffRowViewModel[] changedRows;
        if (document.Nodes is DeferredBinaryNodeList binary)
        {
            var cache = new BinaryRowCache(binary);
            var rows = new DiffRowViewModel[binary.Count];
            var changes = new List<DiffRowViewModel>(binary.Summary.Changed);
            for (var index = 0; index < rows.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = binary.GetLine(index);
                rows[index] = new DiffRowViewModel(line.StableId, line.Path, line.Kind, line.OldOffset,
                    string.Empty, line.NewOffset, string.Empty, null, 0)
                {
                    BinaryCache = cache,
                    BinaryIndex = index
                };
                if (line.Kind != DiffKind.Unchanged) changes.Add(rows[index]);
            }
            allRows = rows;
            changedRows = changes.ToArray();
        }
        else if (document.FileKind == FileKind.Excel && document.Nodes is DeferredSpreadsheetNodeList deferredNodes)
        {
            var eagerRows = Flatten(deferredNodes.EagerNodes, cancellationToken)
                .Select(CreateDiffRow)
                .ToArray();
            changedRows = eagerRows
                .Where(row => row.Kind != DiffKind.Unchanged)
                .ToArray();
            allRows = new DeferredDiffRowList(eagerRows, deferredNodes);
        }
        else
        {
            var eagerRows = Flatten(document.Nodes, cancellationToken)
                .Select(CreateDiffRow)
                .ToArray();
            allRows = eagerRows;
            // Filtered variants are precomputed here on the worker thread so
            // toggling "show unchanged" later only swaps references on the UI
            // thread instead of re-filtering tens of thousands of rows.
            changedRows = eagerRows
                .Where(row => row.Kind != DiffKind.Unchanged)
                .ToArray();
        }

        IReadOnlyList<TextDiffRowViewModel> allTextRows = [];
        var changedTextRows = Array.Empty<TextDiffRowViewModel>();
        IReadOnlyList<WordDisplayRowViewModel> allWordRows = [];
        IReadOnlyList<WordDisplayRowViewModel> changedWordRows = [];
        if (document.FileKind is FileKind.Text or FileKind.Word or FileKind.Binary)
        {
            allTextRows = allRows
                .Select(row => BuildTextRow(row, document.FileKind, options, cancellationToken))
                .ToArray();
            changedTextRows = allTextRows
                .Where(row => row.Kind != DiffKind.Unchanged)
                .ToArray();
            if (document.FileKind == FileKind.Word)
            {
                allWordRows = WordDisplayRowViewModel.Build(allTextRows);
                changedWordRows = allWordRows.Where(row => row.HasDiffMarker).ToArray();
                changedTextRows = changedWordRows.Select(row => row.AnchorRow).ToArray();
            }
        }

        IReadOnlyDictionary<string, SpreadsheetSectionViewModel>
            spreadsheetSections =
                new Dictionary<string, SpreadsheetSectionViewModel>(
                    StringComparer.Ordinal);
        if (document.FileKind == FileKind.Excel)
        {
            spreadsheetSections = document.TabularSections.ToDictionary(
                section => section.Key,
                section => BuildSpreadsheetSection(section, cancellationToken),
                StringComparer.Ordinal);
        }

        var worksheetTabs = document.FileKind == FileKind.Excel
            ? BuildWorksheetTabs(
                document.Sections,
                spreadsheetSections,
                changedRows)
            : [];

        var firstChangedSection = spreadsheetSections.Values
            .FirstOrDefault(section => section.Rows.Any(
                row => row.Kind != DiffKind.Unchanged))?.Name
            ?? changedRows.FirstOrDefault()?.SectionKey;

        cancellationToken.ThrowIfCancellationRequested();
        return new ComparisonPresentation(
            document.FileKind,
            allRows,
            changedRows,
            allTextRows,
            changedTextRows,
            allWordRows,
            changedWordRows,
            worksheetTabs,
            firstChangedSection,
            document.Warnings.ToArray(),
            document.Summary,
            ReviewInteractionIndex.Create(document.FileKind, allRows, allTextRows, allWordRows,
                changedRows, changedTextRows, cancellationToken));
    }

    private static DiffRowViewModel CreateDiffRow((DiffNode Node, int Depth) item) =>
        new(
            item.Node.StableId,
            item.Node.Path,
            item.Node.Kind,
            item.Node.OldIndex,
            item.Node.OldValue ?? string.Empty,
            item.Node.NewIndex,
            item.Node.NewValue ?? string.Empty,
            item.Node.SectionKey,
            item.Depth)
        {
            Metadata = item.Node.Metadata
        };

    private static WorksheetTabViewModel[] BuildWorksheetTabs(
        IReadOnlyList<string> sections,
        IReadOnlyDictionary<string, SpreadsheetSectionViewModel>
            spreadsheetSections,
        DiffRowViewModel[] changedRows)
    {
        var changedBySection = new Dictionary<string, List<DiffRowViewModel>>(StringComparer.Ordinal);
        for (var index = 0; index < changedRows.Length; index++)
        {
            var row = changedRows[index];
            if (row.SectionKey is null) continue;
            if (!changedBySection.TryGetValue(row.SectionKey, out var list))
            {
                changedBySection.Add(row.SectionKey, list = []);
            }

            list.Add(row);
        }

        var result = new List<WorksheetTabViewModel>(sections.Count);
        foreach (var section in sections)
        {
            if (!spreadsheetSections.TryGetValue(section, out var spreadsheetSection))
            {
                continue;
            }

            var sectionChanged = changedBySection.TryGetValue(section, out var list)
                ? list.ToArray()
                : Array.Empty<DiffRowViewModel>();
            result.Add(new WorksheetTabViewModel(
                section,
                sectionChanged.Length,
                spreadsheetSection,
                sectionChanged));
        }

        return result.ToArray();
    }

    private static SpreadsheetSectionViewModel BuildSpreadsheetSection(
        TabularDiffSection section,
        CancellationToken cancellationToken)
    {
        var columnCount = section.Columns.Count;
        var rows = new List<SpreadsheetRowViewModel>(section.Rows.Count);
        var maximumVisualUnits = new int[columnCount];
        var columnHasDifferences = new bool[columnCount];
        for (var index = 0; index < columnCount; index++)
        {
            maximumVisualUnits[index] = GetVisualTextUnits(section.Columns[index]);
        }

        for (var rowIndex = 0; rowIndex < section.Rows.Count; rowIndex++)
        {
            if ((rowIndex & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            var row = section.Rows[rowIndex];
            if (row.Cells is CompactTabularCellList compact)
            {
                var cellCount = compact.Count;
                for (var columnIndex = 0; columnIndex < cellCount; columnIndex++)
                {
                    var raw = compact.GetRaw(columnIndex);
                    if (raw.Kind != DiffKind.Unchanged)
                    {
                        columnHasDifferences[columnIndex] = true;
                    }

                    var oldText = raw.OldValue ?? string.Empty;
                    var newText = raw.NewValue ?? string.Empty;
                    MeasureColumnText(ref maximumVisualUnits[columnIndex], oldText);
                    if (!ReferenceEquals(oldText, newText)
                        && !string.Equals(oldText, newText, StringComparison.Ordinal))
                    {
                        MeasureColumnText(ref maximumVisualUnits[columnIndex], newText);
                    }
                }

                var pair = new DeferredSpreadsheetCellPair(compact);
                rows.Add(new SpreadsheetRowViewModel(
                    row.StableId,
                    row.OldIndex,
                    row.NewIndex,
                    row.Kind,
                    pair.BaseCells,
                    pair.MineCells));
                continue;
            }

            var baseCells = new List<SpreadsheetCellViewModel>(row.Cells.Count);
            var mineCells = new List<SpreadsheetCellViewModel>(row.Cells.Count);
            for (var columnIndex = 0; columnIndex < row.Cells.Count; columnIndex++)
            {
                var cell = row.Cells[columnIndex];
                if (cell.Kind != DiffKind.Unchanged)
                {
                    columnHasDifferences[columnIndex] = true;
                }

                var oldText = cell.OldValue ?? string.Empty;
                var newText = cell.NewValue ?? string.Empty;
                MeasureColumnText(ref maximumVisualUnits[columnIndex], oldText);
                if (!string.Equals(oldText, newText, StringComparison.Ordinal))
                {
                    MeasureColumnText(ref maximumVisualUnits[columnIndex], newText);
                }
                var inlineDiff = BuildInlineDiff(cell.Kind, oldText, newText);
                var oldDetailsText = GetCellDetailsText(
                    oldText,
                    cell.OldDetails);
                var newDetailsText = GetCellDetailsText(
                    newText,
                    cell.NewDetails);
                var detailsInlineDiff = string.Equals(
                        oldText,
                        oldDetailsText,
                        StringComparison.Ordinal)
                    && string.Equals(
                        newText,
                        newDetailsText,
                        StringComparison.Ordinal)
                    ? inlineDiff
                    : BuildInlineDiff(
                        cell.Kind,
                        oldDetailsText,
                        newDetailsText);
                var isContentReplacement = cell.Kind == DiffKind.Modified
                    && ((cell.ChangeFlags & (SpreadsheetCellChange.Value | SpreadsheetCellChange.Formula)) != 0
                        || (cell.ChangeFlags == SpreadsheetCellChange.None
                            && (!string.Equals(oldText, newText, StringComparison.Ordinal)
                                || !string.Equals(oldDetailsText, newDetailsText, StringComparison.Ordinal))));
                var baseCell = new SpreadsheetCellViewModel(
                    cell.OldAddress ?? string.Empty,
                    oldText,
                    oldDetailsText,
                    BuildCellToolTip(cell.OldAddress, oldText, cell.OldDetails),
                    cell.Kind,
                    inlineDiff.OldSegments,
                    detailsInlineDiff.OldSegments)
                {
                    IsContentReplacement = isContentReplacement
                };
                baseCells.Add(baseCell);
                // Most large worksheets are unchanged context. Sharing is
                // safe only when the full immutable presentation is equal;
                // aligned rows with shifted addresses must stay distinct.
                var canShareCell = cell.Kind == DiffKind.Unchanged
                    && string.Equals(cell.OldAddress, cell.NewAddress, StringComparison.Ordinal)
                    && string.Equals(cell.OldValue, cell.NewValue, StringComparison.Ordinal)
                    && string.Equals(cell.OldDetails, cell.NewDetails, StringComparison.Ordinal);
                mineCells.Add(canShareCell ? baseCell : new SpreadsheetCellViewModel(
                    cell.NewAddress ?? string.Empty,
                    newText,
                    newDetailsText,
                    BuildCellToolTip(cell.NewAddress, newText, cell.NewDetails),
                    cell.Kind,
                    inlineDiff.NewSegments,
                    detailsInlineDiff.NewSegments)
                {
                    IsContentReplacement = isContentReplacement
                });
            }

            rows.Add(new SpreadsheetRowViewModel(
                row.StableId,
                row.OldIndex,
                row.NewIndex,
                row.Kind,
                baseCells,
                mineCells));
        }

        var columns = new SpreadsheetColumnViewModel[columnCount];
        for (var index = 0; index < columnCount; index++)
        {
            var key = section.Columns[index];
            var hasMatch = section.ColumnMatches.Count > index;
            var match = hasMatch ? section.ColumnMatches[index] : null;
            columns[index] = new SpreadsheetColumnViewModel(
                match is not null ? match.LogicalId : key,
                Math.Clamp(SpreadsheetColumnPadding + (maximumVisualUnits[index] * SpreadsheetTextUnitWidth),
                    72, MaximumSpreadsheetColumnWidth),
                columnHasDifferences[index])
            {
                BaseColumn = match is not null ? match.OldColumn : key,
                MineColumn = match is not null ? match.NewColumn : key,
                FieldName = match?.FieldName,
                MappingToolTip = match is not null
                    ? string.Format(CultureInfo.CurrentCulture, Strings.SpreadsheetMappingToolTipFormat, match.OldColumn ?? "—", match.NewColumn ?? "—", match.FieldName, match.Basis, section.MappingDescription)
                    : null
            };
        }

        return new SpreadsheetSectionViewModel(section.Key, columns, rows, section.FrozenColumns,
            section.HeaderRow > 0 ? Math.Min(8, section.Rows.TakeWhile(row =>
                (row.NewIndex ?? row.OldIndex) < section.DataStartRow).Count()) : 0);
    }

    private static void MeasureColumnText(ref int maximumVisualUnits, string text)
    {
        if (SpreadsheetColumnPadding + (maximumVisualUnits * SpreadsheetTextUnitWidth)
            < MaximumSpreadsheetColumnWidth)
        {
            maximumVisualUnits = Math.Max(maximumVisualUnits, GetVisualTextUnits(text));
        }
    }

    private static TextDiffRowViewModel BuildTextRow(
        DiffRowViewModel row,
        FileKind fileKind,
        DiffOptions? options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (row.BinaryCache is { } binary)
        {
            return new TextDiffRowViewModel(row.StableId, row.Kind, row.OldIndex, row.NewIndex,
                string.Empty, string.Empty, [], [])
            {
                Path = row.Path,
                BinaryCache = binary,
                BinaryIndex = row.BinaryIndex
            };
        }
        if (fileKind == FileKind.Text && row.Metadata.ContainsKey("editorAuthority"))
        {
            return new TextDiffRowViewModel(row.StableId, row.Kind, row.OldIndex, row.NewIndex,
                row.OldValue, row.NewValue, [new InlineDiffSegment(row.OldValue, false)], [new InlineDiffSegment(row.NewValue, false)])
            { Path = row.Path, Depth = row.Depth, Metadata = row.Metadata };
        }
        if (fileKind == FileKind.Word && row.Kind != DiffKind.Unchanged)
        {
            var whitespaceMode = options?.IgnoreWhitespace == true
                ? WhitespaceComparisonMode.IgnoreAll
                : options?.StrictWordWhitespace == true
                    ? WhitespaceComparisonMode.Exact
                    : WhitespaceComparisonMode.Semantic;
            var lazy = new Lazy<InlineDiffResult>(() => BuildInlineDiff(row.Kind, row.OldValue, row.NewValue,
                whitespaceMode: whitespaceMode, ignoreCase: options?.IgnoreCase == true));
            return new TextDiffRowViewModel(row.StableId, row.Kind, row.OldIndex, row.NewIndex,
                row.OldValue, row.NewValue, new DeferredInlineSegments(lazy, true), new DeferredInlineSegments(lazy, false))
            { Path = row.Path, Depth = row.Depth, Metadata = row.Metadata, InlineComparison = lazy };
        }
        var inlineDiff = BuildInlineDiff(
            row.Kind,
            row.OldValue,
            row.NewValue,
            fileKind == FileKind.Binary,
            fileKind == FileKind.Text && options?.IgnoreWhitespace == true
                ? WhitespaceComparisonMode.IgnoreAll
                : WhitespaceComparisonMode.Exact,
            fileKind == FileKind.Text && options?.IgnoreCase == true);
        return new TextDiffRowViewModel(
            row.StableId,
            row.Kind,
            row.OldIndex,
            row.NewIndex,
            row.OldValue,
            row.NewValue,
            inlineDiff.OldSegments,
            inlineDiff.NewSegments)
        {
            Path = row.Path,
            Depth = row.Depth,
            Metadata = row.Metadata
        };
    }

    internal static InlineDiffResult BuildInlineDiff(
        DiffKind kind,
        string oldText,
        string newText,
        bool hexMode = false,
        WhitespaceComparisonMode whitespaceMode = WhitespaceComparisonMode.Exact,
        bool ignoreCase = false)
    {
        if (kind != DiffKind.Unchanged)
        {
            return hexMode
                ? InlineTextDiffer.CompareHex(oldText, newText)
                : InlineTextDiffer.Compare(oldText, newText, whitespaceMode, ignoreCase);
        }

        var oldSegments = string.IsNullOrEmpty(oldText)
            ? Array.Empty<InlineDiffSegment>()
            : [new InlineDiffSegment(oldText, false)];
        var newSegments = string.Equals(oldText, newText, StringComparison.Ordinal)
            ? oldSegments
            : string.IsNullOrEmpty(newText)
            ? Array.Empty<InlineDiffSegment>()
            : [new InlineDiffSegment(newText, false)];
        return new InlineDiffResult(oldSegments, newSegments);
    }

    internal static string GetCellDetailsText(
        string displayValue,
        string? details)
    {
        return string.IsNullOrWhiteSpace(details) ? displayValue : details;
    }

    internal static string BuildCellToolTip(
        string? address,
        string displayValue,
        string? details)
    {
        var content = string.IsNullOrWhiteSpace(details)
            ? displayValue
            : details;
        if (string.IsNullOrWhiteSpace(address))
        {
            return content;
        }

        return string.IsNullOrWhiteSpace(content)
            ? address
            : $"{address}{Environment.NewLine}{content}";
    }

    private static int GetVisualTextUnits(string value)
    {
        const int maximumMeasuredUnits =
            DiffPerformanceOptions.MaximumMeasuredTextUnits;
        var isAscii = true;
        for (var index = 0; index < Math.Min(value.Length, maximumMeasuredUnits); index++)
        {
            if (value[index] > 0x7f)
            {
                isAscii = false;
                break;
            }
        }

        if (isAscii)
        {
            return Math.Min(value.Length, maximumMeasuredUnits);
        }

        var units = 0;
        var offset = 0;
        while (units < maximumMeasuredUnits && offset < value.Length)
        {
            var remaining = value.AsSpan(offset);
            var length = StringInfo.GetNextTextElementLength(remaining);
            var nonAscii = false;
            foreach (var character in remaining[..length])
            {
                if (character > 0x7f)
                {
                    nonAscii = true;
                    break;
                }
            }

            units += nonAscii ? 2 : 1;
            offset += length;
        }

        return Math.Min(units, maximumMeasuredUnits);
    }

    private static IEnumerable<(DiffNode Node, int Depth)> Flatten(
        IEnumerable<DiffNode> nodes,
        CancellationToken cancellationToken,
        int depth = 0)
    {
        foreach (var node in nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return (node, depth);
            foreach (var child in Flatten(
                         node.Children,
                         cancellationToken,
                         depth + 1))
            {
                yield return child;
            }
        }
    }

    private sealed class DeferredDiffRowList(
        DiffRowViewModel[] eagerRows,
        DeferredSpreadsheetNodeList source) : IReadOnlyList<DiffRowViewModel>
    {
        public int Count => eagerRows.Length + source.UnchangedCount;

        public DiffRowViewModel this[int index]
        {
            get
            {
                if ((uint)index < (uint)eagerRows.Length)
                {
                    return eagerRows[index];
                }

                var nodeIndex = source.EagerNodes.Count + (index - eagerRows.Length);
                var node = source[nodeIndex];
                return new DiffRowViewModel(
                    node.StableId,
                    node.Path,
                    node.Kind,
                    node.OldIndex,
                    node.OldValue ?? string.Empty,
                    node.NewIndex,
                    node.NewValue ?? string.Empty,
                    node.SectionKey,
                    0)
                {
                    Metadata = node.Metadata
                };
            }
        }

        public IEnumerator<DiffRowViewModel> GetEnumerator()
        {
            for (var index = 0; index < Count; index++)
            {
                yield return this[index];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

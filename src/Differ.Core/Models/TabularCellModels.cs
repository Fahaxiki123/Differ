using System.Collections;

namespace Differ.Core.Models;

/// <summary>
/// Compact value-type storage for one mapped cell inside a tabular row.
/// Avoids allocating one heap object and two address strings per unchanged cell
/// on large workbooks while preserving full TabularDiffCell projection on demand.
/// </summary>
public readonly record struct CompactTabularCell(
    string? OldValue,
    string? NewValue,
    string? OldDetails,
    string? NewDetails,
    DiffKind Kind,
    bool IsStructuralReferenceAdjustment,
    SpreadsheetCellChange ChangeFlags);

/// <summary>
/// Lazy IReadOnlyList&lt;TabularDiffCell&gt; backed by a flat CompactTabularCell array
/// and shared column metadata for a worksheet.
/// </summary>
public sealed class CompactTabularCellList : IReadOnlyList<TabularDiffCell>
{
    private readonly CompactTabularCell[] _cells;
    private readonly string[] _columnKeys;
    private readonly string?[] _oldColumns;
    private readonly string?[] _newColumns;
    private readonly int? _oldRowIndex;
    private readonly int? _newRowIndex;

    public CompactTabularCellList(
        CompactTabularCell[] cells,
        string[] columnKeys,
        string?[] oldColumns,
        string?[] newColumns,
        int? oldRowIndex,
        int? newRowIndex)
    {
        _cells = cells;
        _columnKeys = columnKeys;
        _oldColumns = oldColumns;
        _newColumns = newColumns;
        _oldRowIndex = oldRowIndex;
        _newRowIndex = newRowIndex;
    }

    public int Count => _cells.Length;

    public TabularDiffCell this[int index] => Materialize(index);

    public CompactTabularCell GetRaw(int index) => _cells[index];

    public string GetColumnKey(int index) => _columnKeys[index];

    public string? GetOldAddress(int index) =>
        _oldRowIndex is { } row && _oldColumns[index] is { } column
            ? $"{column}{row}"
            : null;

    public string? GetNewAddress(int index) =>
        _newRowIndex is { } row && _newColumns[index] is { } column
            ? $"{column}{row}"
            : null;

    public bool HasSameAddress(int index) =>
        _oldRowIndex == _newRowIndex
        && string.Equals(_oldColumns[index], _newColumns[index], StringComparison.Ordinal);

    private TabularDiffCell Materialize(int index)
    {
        var raw = _cells[index];
        return new TabularDiffCell
        {
            ColumnKey = _columnKeys[index],
            OldAddress = GetOldAddress(index),
            NewAddress = GetNewAddress(index),
            OldValue = raw.OldValue,
            NewValue = raw.NewValue,
            OldDetails = raw.OldDetails,
            NewDetails = raw.NewDetails,
            Kind = raw.Kind,
            IsStructuralReferenceAdjustment = raw.IsStructuralReferenceAdjustment,
            ChangeFlags = raw.ChangeFlags
        };
    }

    public IEnumerator<TabularDiffCell> GetEnumerator()
    {
        for (var index = 0; index < _cells.Length; index++)
        {
            yield return Materialize(index);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Backing descriptor for deferred unchanged cell nodes in a worksheet.
/// </summary>
public sealed class DeferredSheetNodeSource(
    string sheetName,
    IReadOnlyList<TabularDiffRow> rows,
    IReadOnlyList<SpreadsheetColumnMatch> columns,
    IReadOnlyList<SpreadsheetRowMatch> rowMatches)
{
    public string SheetName { get; } = sheetName;
    public IReadOnlyList<TabularDiffRow> Rows { get; } = rows;
    public IReadOnlyList<SpreadsheetColumnMatch> Columns { get; } = columns;
    public IReadOnlyList<SpreadsheetRowMatch> RowMatches { get; } = rowMatches;
}

/// <summary>
/// Virtualized IReadOnlyList&lt;DiffNode&gt; that keeps changed and structural
/// nodes eager while deferring unchanged spreadsheet cell DiffNode allocations
/// until explicitly indexed or enumerated.
/// </summary>
public sealed class DeferredSpreadsheetNodeList : IReadOnlyList<DiffNode>
{
    private readonly IReadOnlyList<DiffNode> _eagerNodes;
    private readonly DeferredSheetNodeSource[] _sheets;
    private readonly ulong[] _unchangedPacked;

    public DeferredSpreadsheetNodeList(
        IReadOnlyList<DiffNode> eagerNodes,
        DeferredSheetNodeSource[] sheets,
        ulong[] unchangedPacked)
    {
        _eagerNodes = eagerNodes;
        _sheets = sheets;
        _unchangedPacked = unchangedPacked;
    }

    public IReadOnlyList<DiffNode> EagerNodes => _eagerNodes;

    public int UnchangedCount => _unchangedPacked.Length;

    public int Count => _eagerNodes.Count + _unchangedPacked.Length;

    public DiffNode this[int index]
    {
        get
        {
            if ((uint)index < (uint)_eagerNodes.Count)
            {
                return _eagerNodes[index];
            }

            var unchangedIndex = index - _eagerNodes.Count;
            if ((uint)unchangedIndex >= (uint)_unchangedPacked.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            return MaterializeUnchanged(_unchangedPacked[unchangedIndex]);
        }
    }

    public static ulong Pack(int sheetIndex, int rowIndex, int columnIndex) =>
        ((ulong)(uint)sheetIndex << 44) | ((ulong)(uint)rowIndex << 20) | (uint)columnIndex;

    public DiffSummary BuildSummary()
    {
        var summary = DiffSummary.FromNodes(_eagerNodes);
        return summary with { Unchanged = summary.Unchanged + _unchangedPacked.Length };
    }

    private DiffNode MaterializeUnchanged(ulong packed)
    {
        var sheetIndex = (int)(packed >> 44);
        var rowIndex = (int)((packed >> 20) & 0xFF_FFFFUL);
        var columnIndex = (int)(packed & 0xF_FFFFUL);
        var source = _sheets[sheetIndex];
        var row = source.Rows[rowIndex];
        var rowMatch = source.RowMatches[rowIndex];
        var column = source.Columns[columnIndex];
        string? address;
        string? oldValue;
        string? newValue;
        if (row.Cells is CompactTabularCellList compact)
        {
            var raw = compact.GetRaw(columnIndex);
            address = compact.GetNewAddress(columnIndex) ?? compact.GetOldAddress(columnIndex);
            oldValue = raw.OldValue;
            newValue = raw.NewValue;
        }
        else
        {
            var cell = row.Cells[columnIndex];
            address = cell.NewAddress ?? cell.OldAddress;
            oldValue = cell.OldValue;
            newValue = cell.NewValue;
        }

        return new DiffNode
        {
            StableId = $"cell:{source.SheetName}:{rowMatch.LogicalId}:{column.LogicalId}",
            Path = $"{source.SheetName}!{address}",
            Kind = DiffKind.Unchanged,
            OldValue = oldValue,
            NewValue = newValue,
            OldIndex = rowMatch.OldRow,
            NewIndex = rowMatch.NewRow,
            SectionKey = source.SheetName
        };
    }

    public IEnumerator<DiffNode> GetEnumerator()
    {
        for (var index = 0; index < _eagerNodes.Count; index++)
        {
            yield return _eagerNodes[index];
        }

        for (var index = 0; index < _unchangedPacked.Length; index++)
        {
            yield return MaterializeUnchanged(_unchangedPacked[index]);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

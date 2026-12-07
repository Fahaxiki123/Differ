using System.Collections;

namespace Differ.Formats.Excel;

/// <summary>
/// Parser-agnostic workbook model shared by the Open XML (.xlsx/.xlsm),
/// NPOI HSSF (.xls) and CSV extractors so all formats run through one
/// comparison engine and one grid presentation.
/// </summary>
internal sealed record ExcelLogicalWorkbook(
    IReadOnlyList<ExcelSheet> Sheets,
    IReadOnlyList<string> Warnings,
    bool HasFormulas);

internal sealed record ExcelSheet(
    string Name,
    int Index,
    IReadOnlyList<ExcelRow> Rows,
    IReadOnlyList<string> MergedRanges,
    IReadOnlyList<string> HiddenColumns,
    string Signature);

internal sealed record ExcelRow(
    uint RowIndex,
    bool Hidden,
    ExcelCellRow Cells,
    string Signature);

/// <summary>
/// Compact value-type cell representation. Avoids per-cell heap objects and
/// eager A1 address string allocations on large workbooks.
/// </summary>
internal readonly record struct ExcelCell(
    int RowNumber,
    int ColumnNumber,
    string DisplayValue,
    string? Formula,
    string DataType,
    string? Comment,
    string? StyleSignature = null,
    bool PreserveEmpty = false,
    string? DefaultStyleSignature = null)
{
    public bool IsPresent => DataType is not null;

    public string Column => SpreadsheetDiffEngine.GetColumnLetter(ColumnNumber - 1);

    public string Address => $"{Column}{RowNumber}";
}

/// <summary>
/// Column-indexed cell storage for one spreadsheet row. Uses a dense array for
/// typical contiguous sheets (O(1) integer indexing, zero per-row Dictionary)
/// and a sorted sparse array for wide sparse rows.
/// </summary>
internal sealed class ExcelCellRow
{
    public static readonly ExcelCellRow Empty = new([], 0, 0, 0, 0, isDense: true);

    private readonly ExcelCell[] _cells;
    private readonly int _baseColumn;
    private readonly bool _isDense;

    private ExcelCellRow(
        ExcelCell[] cells,
        int baseColumn,
        int count,
        int minColumn,
        int maxColumn,
        bool isDense)
    {
        _cells = cells;
        _baseColumn = baseColumn;
        Count = count;
        MinColumn = minColumn;
        MaxColumn = maxColumn;
        _isDense = isDense;
    }

    public int Count { get; }

    public int MinColumn { get; }

    public int MaxColumn { get; }

    public static ExcelCellRow FromSorted(List<ExcelCell> sortedCells)
    {
        var count = sortedCells.Count;
        if (count == 0)
        {
            return Empty;
        }

        var minColumn = sortedCells[0].ColumnNumber;
        var maxColumn = sortedCells[^1].ColumnNumber;
        var span = maxColumn - minColumn + 1;
        if (span <= Math.Max(64, count * 2))
        {
            var dense = new ExcelCell[span];
            for (var index = 0; index < count; index++)
            {
                var cell = sortedCells[index];
                dense[cell.ColumnNumber - minColumn] = cell;
            }

            return new ExcelCellRow(dense, minColumn, count, minColumn, maxColumn, isDense: true);
        }

        return new ExcelCellRow(sortedCells.ToArray(), 0, count, minColumn, maxColumn, isDense: false);
    }

    public bool TryGetCell(int columnNumber, out ExcelCell cell)
    {
        if (Count == 0 || columnNumber < MinColumn || columnNumber > MaxColumn)
        {
            cell = default;
            return false;
        }

        if (_isDense)
        {
            var candidate = _cells[columnNumber - _baseColumn];
            if (candidate.IsPresent)
            {
                cell = candidate;
                return true;
            }

            cell = default;
            return false;
        }

        var low = 0;
        var high = _cells.Length - 1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            var candidate = _cells[mid];
            if (candidate.ColumnNumber == columnNumber)
            {
                cell = candidate;
                return true;
            }

            if (candidate.ColumnNumber < columnNumber)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        cell = default;
        return false;
    }

    public bool TryGetCell(string columnName, out ExcelCell cell)
    {
        return TryGetCell(SpreadsheetGridBudget.ColumnNumber(columnName), out cell);
    }

    public bool ContainsColumn(int columnNumber) => TryGetCell(columnNumber, out _);

    public ExcelCellRow WithCell(ExcelCell cell)
    {
        var list = new List<ExcelCell>(Count + 1);
        var inserted = false;
        foreach (var existing in Values)
        {
            if (!inserted && cell.ColumnNumber < existing.ColumnNumber)
            {
                list.Add(cell);
                inserted = true;
            }

            if (existing.ColumnNumber == cell.ColumnNumber)
            {
                list.Add(cell);
                inserted = true;
            }
            else
            {
                list.Add(existing);
            }
        }

        if (!inserted)
        {
            list.Add(cell);
        }

        return FromSorted(list);
    }

    public ValueEnumerable Values => new(this);

    internal readonly struct ValueEnumerable(ExcelCellRow row) : IEnumerable<ExcelCell>
    {
        public Enumerator GetEnumerator() => new(row._cells, row._isDense);
        IEnumerator<ExcelCell> IEnumerable<ExcelCell>.GetEnumerator() => GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal struct Enumerator(ExcelCell[] cells, bool isDense) : IEnumerator<ExcelCell>
    {
        private int _index = -1;

        public ExcelCell Current => cells[_index];
        object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            while (++_index < cells.Length)
            {
                if (!isDense || cells[_index].IsPresent)
                {
                    return true;
                }
            }

            return false;
        }

        public void Reset() => _index = -1;
        public void Dispose() { }
    }
}

internal sealed record SheetPair(
    ExcelSheet? OldSheet,
    ExcelSheet? NewSheet,
    bool IsRename);

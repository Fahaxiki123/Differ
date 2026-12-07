using System.Collections;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Differ.App.Resources;
using Differ.Core.Algorithms;
using Differ.Core.Models;

namespace Differ.App.ViewModels;

public sealed class WorksheetTabViewModel : ObservableObject
{
    private static readonly CompositeFormat DisplayNameFormat =
        CompositeFormat.Parse(Strings.WorksheetTabWithCountFormat);
    private static readonly CompositeFormat FoldLabelFormat = CompositeFormat.Parse(Strings.CollapsedContextFormat);

    private readonly IReadOnlyList<SpreadsheetRowViewModel> _allRows;
    private readonly IReadOnlyList<DiffRowViewModel> _allOverviewRows;
    private readonly DiffRowViewModel[] _structureOverviewRows;
    private readonly DiffRowViewModel[] _changedOverviewRows;
    private IReadOnlyList<SpreadsheetRowViewModel> _rows;
    private IReadOnlyList<DiffRowViewModel> _overviewRows;
    private SpreadsheetRowViewModel? _selectedRow;
    private SpreadsheetCellSelectionViewModel? _selectedCell;
    private Dictionary<(int? Old, int? New), SpreadsheetRowViewModel>? _rowLookup;
    private Dictionary<int, SpreadsheetRowViewModel>? _oldRowLookup;
    private Dictionary<int, SpreadsheetRowViewModel>? _newRowLookup;
    private readonly Dictionary<string, int> _columnLookup;
    private readonly Dictionary<string, int> _differenceIndexes;
    private Dictionary<string, SpreadsheetRowViewModel>? _rowStableLookup;
    private readonly Dictionary<(int? Old, int? New, string Column), string> _cellDifferenceLookup;
    private string? _selectedDifferenceId;
    private readonly ContextFoldProjection<SpreadsheetRowViewModel> _foldProjection;
    private Dictionary<string, int>? _rowPositions;
    private readonly Dictionary<string, int> _firstChangedColumns;
    private Dictionary<string, SpreadsheetRowViewModel>? _visibleRowLookup;
    private DiffDisplayMode _displayMode;
    private readonly HashSet<string> _frozenHeaderIds;
    private IReadOnlyList<SpreadsheetRowViewModel> _scrollableRows;

    internal WorksheetTabViewModel(
        string name,
        int differenceCount,
        SpreadsheetSectionViewModel section,
        IReadOnlyList<DiffRowViewModel> overviewRows)
    {
        Name = name;
        DifferenceCount = differenceCount;
        Columns = section.Columns;
        FrozenColumnCount = 1 + Math.Clamp(section.FrozenColumns, 0, Columns.Count);
        FrozenHeaderRows = section.FrozenHeaderRows > 0
            ? section.Rows.Take(section.FrozenHeaderRows).ToArray()
            : Array.Empty<SpreadsheetRowViewModel>();
        _frozenHeaderIds = FrozenHeaderRows.Count > 0
            ? FrozenHeaderRows.Select(row => row.StableId).ToHashSet(StringComparer.Ordinal)
            : [];
        _scrollableRows = _frozenHeaderIds.Count == 0
            ? section.Rows
            : section.Rows.Where(row => !_frozenHeaderIds.Contains(row.StableId)).ToArray();
        _allRows = section.Rows;
        _foldProjection = new ContextFoldProjection<SpreadsheetRowViewModel>(section.Rows,
            row => (_frozenHeaderIds.Count > 0 && _frozenHeaderIds.Contains(row.StableId))
                || row.Kind != DiffKind.Unchanged);

        var changedRowsList = new List<SpreadsheetRowViewModel>();
        _firstChangedColumns = new Dictionary<string, int>(StringComparer.Ordinal);
        var changedRowStableIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < section.Rows.Count; index++)
        {
            var row = section.Rows[index];
            if (row.Kind != DiffKind.Unchanged)
            {
                changedRowsList.Add(row);
                changedRowStableIds.Add(row.StableId);
                var firstChangedColumn = row.FindFirstChangedColumn();
                if (firstChangedColumn != 0)
                {
                    _firstChangedColumns[row.StableId] = firstChangedColumn;
                }
            }
        }

        ChangedRows = changedRowsList.ToArray();
        var changedRowIndexes = new Dictionary<string, int>(ChangedRows.Length, StringComparer.Ordinal);
        for (var index = 0; index < ChangedRows.Length; index++)
        {
            changedRowIndexes[ChangedRows[index].StableId] = index;
        }
        ChangedRowIndexes = changedRowIndexes;

        _changedOverviewRows = overviewRows
            .Where(row => row.Kind != DiffKind.Unchanged)
            .ToArray();
        _columnLookup = new Dictionary<string, int>(section.Columns.Count, StringComparer.Ordinal);
        for (var index = 0; index < section.Columns.Count; index++)
        {
            _columnLookup[section.Columns[index].Key] = index;
        }

        _differenceIndexes = new Dictionary<string, int>(_changedOverviewRows.Length, StringComparer.Ordinal);
        var structureList = new List<DiffRowViewModel>();
        _cellDifferenceLookup = new Dictionary<(int? Old, int? New, string Column), string>();
        for (var index = 0; index < _changedOverviewRows.Length; index++)
        {
            var node = _changedOverviewRows[index];
            _differenceIndexes[node.StableId] = index;
            if (node.Metadata.TryGetValue("column", out var column))
            {
                _cellDifferenceLookup[(node.OldIndex, node.NewIndex, column)] = node.StableId;
            }
            else if (!changedRowStableIds.Contains(node.StableId))
            {
                var metadata = new Dictionary<string, string>(node.Metadata, StringComparer.Ordinal)
                {
                    ["overview.structure"] = "true"
                };
                structureList.Add(node with { Metadata = metadata });
            }
        }

        _structureOverviewRows = structureList.ToArray();
        _allOverviewRows = new DeferredOverviewRowList(section.Rows, _structureOverviewRows);
        _rows = _allRows;
        _overviewRows = _allOverviewRows;
        _selectedRow = ChangedRows.Length > 0 ? ChangedRows[0] : null;
        SelectFirstChangedCell(_selectedRow);
        if (_changedOverviewRows.Length > 0)
        {
            SelectDifference(_changedOverviewRows[0]);
        }
    }

    public string Name { get; }

    public int DifferenceCount { get; }

    public bool HasDifferences => DifferenceCount > 0;

    public int NavigableDifferenceCount => _changedOverviewRows.Length;

    public int SelectedDifferenceIndex => _selectedDifferenceId is not null
        && _differenceIndexes.TryGetValue(_selectedDifferenceId, out var index) ? index : -1;

    public string? SelectedDifferenceId => _selectedDifferenceId;

    public string DisplayName => HasDifferences
        ? string.Format(
            CultureInfo.CurrentCulture,
            DisplayNameFormat,
            Name,
            DifferenceCount)
        : Name;

    public IReadOnlyList<SpreadsheetColumnViewModel> Columns { get; }
    public int FrozenColumnCount { get; }
    public IReadOnlyList<SpreadsheetRowViewModel> FrozenHeaderRows { get; }
    public IReadOnlyList<SpreadsheetRowViewModel> ScrollableRows => _scrollableRows;
    public bool IsFrozenHeader(SpreadsheetRowViewModel row) => _frozenHeaderIds.Count > 0 && _frozenHeaderIds.Contains(row.StableId);

    public IReadOnlyList<SpreadsheetRowViewModel> AllRows => _allRows;

    public DiffDisplayMode DisplayMode => _displayMode;

    public IReadOnlyList<SpreadsheetRowViewModel> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                _scrollableRows = _frozenHeaderIds.Count == 0
                    ? value
                    : value.Where(row => !_frozenHeaderIds.Contains(row.StableId)).ToArray();
                OnPropertyChanged(nameof(ScrollableRows));
            }
        }
    }

    public SpreadsheetRowViewModel[] ChangedRows { get; }

    public IReadOnlyList<DiffRowViewModel> OverviewRows
    {
        get => _overviewRows;
        private set => SetProperty(ref _overviewRows, value);
    }

    public IReadOnlyDictionary<string, int> ChangedRowIndexes { get; }

    public SpreadsheetRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                SelectFirstChangedCell(value);
            }
        }
    }

    public SpreadsheetCellSelectionViewModel? SelectedCell
    {
        get => _selectedCell;
        private set => SetProperty(ref _selectedCell, value);
    }

    public void ApplyFilter(bool showUnchanged)
    {
        ApplyFilter(showUnchanged ? DiffDisplayMode.All : DiffDisplayMode.DifferencesOnly);
    }

    public void ApplyFilter(DiffDisplayMode mode)
    {
        if (_displayMode == mode)
        {
            return;
        }

        _displayMode = mode;
        RebuildVisibleRows();
        OnPropertyChanged(nameof(DisplayMode));
    }

    private void RebuildVisibleRows()
    {
        var selectedDifference = _selectedDifferenceId;
        var selectedStableId = SelectedRow?.StableId;
        Rows = _foldProjection.Build(_displayMode, CreateCollapsedRow);
        _visibleRowLookup = null;
        OverviewRows = _displayMode == DiffDisplayMode.All
            ? _allOverviewRows
            : new DeferredOverviewRowList(Rows, _structureOverviewRows);
        SelectedRow = selectedStableId is null
            ? ChangedRows.FirstOrDefault()
            : GetVisibleRowLookup().GetValueOrDefault(selectedStableId)
                ?? ChangedRows.FirstOrDefault();
        if (selectedDifference is not null
            && _differenceIndexes.TryGetValue(selectedDifference, out var selectedIndex))
        {
            SelectDifference(_changedOverviewRows[selectedIndex]);
        }
    }

    public void SelectCell(SpreadsheetRowViewModel? row, int columnIndex)
    {
        if (row?.IsCollapsed == true)
        {
            row.ExpandCommand?.Execute(null);
            return;
        }

        if (row is null
            || columnIndex < 0
            || columnIndex >= Columns.Count
            || columnIndex >= row.BaseCells.Count
            || columnIndex >= row.MineCells.Count)
        {
            SelectedCell = null;
            return;
        }

        EnsureVisible(row);

        if (!ReferenceEquals(SelectedRow, row))
        {
            _selectedRow = row;
            OnPropertyChanged(nameof(SelectedRow));
        }

        var baseCell = row.BaseCells[columnIndex];
        var mineCell = row.MineCells[columnIndex];
        var columnKey = Columns[columnIndex].Key;
        if (!_cellDifferenceLookup.TryGetValue((row.BaseRowNumber, row.MineRowNumber, columnKey), out var selectedId)
            && !_cellDifferenceLookup.TryGetValue((null, row.MineRowNumber, columnKey), out selectedId))
        {
            _cellDifferenceLookup.TryGetValue((row.BaseRowNumber, null, columnKey), out selectedId);
        }
        SetSelectedDifference(selectedId
            ?? (_differenceIndexes.ContainsKey(row.StableId) ? row.StableId : null));
        SelectedCell = new SpreadsheetCellSelectionViewModel(
            row.StableId,
            columnIndex,
            Columns[columnIndex].Key,
            baseCell.Address,
            mineCell.Address,
            baseCell.DetailsText,
            mineCell.DetailsText,
            baseCell.Kind,
            baseCell.DetailsSegments,
            mineCell.DetailsSegments)
        {
            IsContentReplacement = baseCell.IsContentReplacement
        };
    }

    public void MoveDifference(int offset)
    {
        if (_changedOverviewRows.Length == 0)
        {
            return;
        }

        var current = SelectedDifferenceIndex;
        var next = current < 0 ? 0 : (current + offset + _changedOverviewRows.Length) % _changedOverviewRows.Length;
        SelectDifference(_changedOverviewRows[next]);
    }

    public void SelectDifference(DiffRowViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Metadata.TryGetValue("column", out var column)
            && _columnLookup.TryGetValue(column, out var columnIndex)
            && TryGetRow(node, out var row))
        {
            SelectCell(row, columnIndex);
        }
        else if (TryGetRowByStableId(node.StableId, out var matchingRow) && matchingRow is not null)
        {
            EnsureVisible(matchingRow);
            SelectedRow = matchingRow;
            SelectFirstChangedCell(matchingRow);
        }
        else
        {
            _selectedRow = null;
            OnPropertyChanged(nameof(SelectedRow));
            var oldText = $"{node.Path}{Environment.NewLine}{node.OldValue}";
            var newText = $"{node.Path}{Environment.NewLine}{node.NewValue}";
            var inline = InlineTextDiffer.Compare(oldText, newText);
            SelectedCell = new SpreadsheetCellSelectionViewModel(
                node.StableId, -1, Strings.StructuralDifference, string.Empty, string.Empty,
                oldText, newText, node.Kind, inline.OldSegments, inline.NewSegments);
        }

        SetSelectedDifference(node.Kind == DiffKind.Unchanged ? null : node.StableId);
    }

    public bool TryGetRowAt(int rowNumber, out SpreadsheetRowViewModel? row)
    {
        var guessIndex = rowNumber - 1;
        if ((uint)guessIndex < (uint)_allRows.Count)
        {
            var candidate = _allRows[guessIndex];
            if (candidate.MineRowNumber == rowNumber || candidate.BaseRowNumber == rowNumber)
            {
                row = candidate;
                return true;
            }
        }

        EnsureRowLookups();
        return _newRowLookup!.TryGetValue(rowNumber, out row) || _oldRowLookup!.TryGetValue(rowNumber, out row);
    }

    public bool TryGetColumnIndex(string column, out int index)
    {
        var normalized = column.ToUpperInvariant();
        for (var candidate = 0; candidate < Columns.Count; candidate++)
        {
            if (Columns[candidate].MineColumn == normalized)
            {
                index = candidate;
                return true;
            }
        }
        for (var candidate = 0; candidate < Columns.Count; candidate++)
        {
            if (Columns[candidate].BaseColumn == normalized)
            {
                index = candidate;
                return true;
            }
        }
        return _columnLookup.TryGetValue(normalized, out index);
    }

    public bool TryGetRowByStableId(string stableId, out SpreadsheetRowViewModel? row)
    {
        if (ChangedRowIndexes.TryGetValue(stableId, out var changedIndex))
        {
            row = ChangedRows[changedIndex];
            return true;
        }

        return GetRowStableLookup().TryGetValue(stableId, out row);
    }

    public void SelectOverviewRow(DiffRowViewModel node)
    {
        if (GetVisibleRowLookup().TryGetValue(node.StableId, out var visible) && visible.IsCollapsed)
        {
            visible.ExpandCommand?.Execute(null);
        }
        else if (TryGetRowByStableId(node.StableId, out var row) && row is not null)
        {
            EnsureVisible(row);
            SelectedRow = row;
            SelectFirstChangedCell(row);
        }
        else
        {
            SelectDifference(node);
        }
    }

    public void EnsureVisible(SpreadsheetRowViewModel row)
    {
        if (_displayMode == DiffDisplayMode.All || IsFrozenHeader(row))
        {
            return;
        }

        if (!GetRowPositions().TryGetValue(row.StableId, out var index)
            || _foldProjection.IsVisible(index, _displayMode))
        {
            return;
        }

        if (_displayMode == DiffDisplayMode.DifferencesOnly)
        {
            ApplyFilter(DiffDisplayMode.All);
        }
        else if (_foldProjection.Reveal(index))
        {
            RebuildVisibleRows();
        }
    }

    private SpreadsheetRowViewModel CreateCollapsedRow(int start, int count)
    {
        var label = string.Format(CultureInfo.CurrentCulture, FoldLabelFormat, count);
        return new SpreadsheetRowViewModel($"fold:{Name}:{start}:{count}", null, null,
            DiffKind.Unchanged, [], [])
        {
            IsCollapsed = true,
            HiddenCount = count,
            CollapsedLabel = label,
            ExpandCommand = new RelayCommand(() =>
            {
                _foldProjection.Reveal(start);
                RebuildVisibleRows();
                SelectedRow = _allRows[start];
            })
        };
    }

    private static DiffRowViewModel CreateOverviewRow(SpreadsheetRowViewModel row) =>
        new(row.StableId, string.Empty, row.Kind, row.BaseRowNumber,
            row.JoinSideText(isBaseSide: true),
            row.MineRowNumber,
            row.JoinSideText(isBaseSide: false),
            null, 0);

    private void SetSelectedDifference(string? stableId)
    {
        _selectedDifferenceId = stableId;
        OnPropertyChanged(nameof(SelectedDifferenceIndex));
        OnPropertyChanged(nameof(SelectedDifferenceId));
    }

    private bool TryGetRow(DiffRowViewModel node, out SpreadsheetRowViewModel? row)
    {
        var guessNumber = node.NewIndex ?? node.OldIndex;
        if (guessNumber is { } number)
        {
            var guessIndex = number - 1;
            if ((uint)guessIndex < (uint)_allRows.Count)
            {
                var candidate = _allRows[guessIndex];
                if (candidate.BaseRowNumber == node.OldIndex && candidate.MineRowNumber == node.NewIndex)
                {
                    row = candidate;
                    return true;
                }
            }
        }

        EnsureRowLookups();
        return _rowLookup!.TryGetValue((node.OldIndex, node.NewIndex), out row)
            || (node.NewIndex is { } newIndex && _newRowLookup!.TryGetValue(newIndex, out row))
            || (node.OldIndex is { } oldIndex && _oldRowLookup!.TryGetValue(oldIndex, out row));
    }

    private void EnsureRowLookups()
    {
        if (_rowLookup is not null)
        {
            return;
        }

        var rowLookup = new Dictionary<(int? Old, int? New), SpreadsheetRowViewModel>(_allRows.Count);
        var oldLookup = new Dictionary<int, SpreadsheetRowViewModel>(_allRows.Count);
        var newLookup = new Dictionary<int, SpreadsheetRowViewModel>(_allRows.Count);
        for (var index = 0; index < _allRows.Count; index++)
        {
            var item = _allRows[index];
            rowLookup[(item.BaseRowNumber, item.MineRowNumber)] = item;
            if (item.BaseRowNumber is { } oldNum) oldLookup[oldNum] = item;
            if (item.MineRowNumber is { } newNum) newLookup[newNum] = item;
        }

        _rowLookup = rowLookup;
        _oldRowLookup = oldLookup;
        _newRowLookup = newLookup;
    }

    private Dictionary<string, SpreadsheetRowViewModel> GetRowStableLookup()
    {
        if (_rowStableLookup is not null)
        {
            return _rowStableLookup;
        }

        var lookup = new Dictionary<string, SpreadsheetRowViewModel>(_allRows.Count, StringComparer.Ordinal);
        for (var index = 0; index < _allRows.Count; index++)
        {
            var row = _allRows[index];
            lookup[row.StableId] = row;
        }

        _rowStableLookup = lookup;
        return lookup;
    }

    private Dictionary<string, int> GetRowPositions()
    {
        if (_rowPositions is not null)
        {
            return _rowPositions;
        }

        var positions = new Dictionary<string, int>(_allRows.Count, StringComparer.Ordinal);
        for (var index = 0; index < _allRows.Count; index++)
        {
            positions[_allRows[index].StableId] = index;
        }

        _rowPositions = positions;
        return positions;
    }

    private Dictionary<string, SpreadsheetRowViewModel> GetVisibleRowLookup()
    {
        if (_visibleRowLookup is not null)
        {
            return _visibleRowLookup;
        }

        if (ReferenceEquals(_rows, _allRows))
        {
            _visibleRowLookup = GetRowStableLookup();
            return _visibleRowLookup;
        }

        var lookup = new Dictionary<string, SpreadsheetRowViewModel>(_rows.Count, StringComparer.Ordinal);
        for (var index = 0; index < _rows.Count; index++)
        {
            var row = _rows[index];
            lookup[row.StableId] = row;
        }

        _visibleRowLookup = lookup;
        return lookup;
    }

    private void SelectFirstChangedCell(SpreadsheetRowViewModel? row)
    {
        if (row is null || row.IsCollapsed || Columns.Count == 0)
        {
            SelectedCell = null;
            return;
        }

        SelectCell(row, _firstChangedColumns.GetValueOrDefault(row.StableId));
    }

    private sealed class DeferredOverviewRowList(
        IReadOnlyList<SpreadsheetRowViewModel> rows,
        DiffRowViewModel[] structureRows) : IReadOnlyList<DiffRowViewModel>
    {
        private Dictionary<int, DiffRowViewModel>? _cache;

        public int Count => rows.Count + structureRows.Length;

        public DiffRowViewModel this[int index]
        {
            get
            {
                if ((uint)index < (uint)rows.Count)
                {
                    _cache ??= new Dictionary<int, DiffRowViewModel>();
                    if (!_cache.TryGetValue(index, out var cached))
                    {
                        cached = CreateOverviewRow(rows[index]);
                        _cache[index] = cached;
                    }

                    return cached;
                }

                var structureIndex = index - rows.Count;
                if ((uint)structureIndex >= (uint)structureRows.Length)
                {
                    throw new ArgumentOutOfRangeException(nameof(index));
                }

                return structureRows[structureIndex];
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

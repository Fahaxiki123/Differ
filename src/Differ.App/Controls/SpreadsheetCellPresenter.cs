using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Differ.App.ViewModels;
using Differ.Core.Models;

namespace Differ.App.Controls;

/// <summary>
/// Reuses one text renderer when a virtualized cell receives another row.
/// Resolves the immutable column value directly when the recycled row changes.
/// </summary>
internal sealed class SpreadsheetCellPresenter : Border
{
    private static readonly FontFamily CellFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");
    private static readonly object LazyToolTipSentinel = new();
    private readonly InlineDiffTextBlock _text;
    private readonly bool _isBaseSide;
    private readonly int _columnIndex;
    private DiffKind _backgroundKind;
    private SpreadsheetRowViewModel? _deferredRow;
    private bool _hasDeferredToolTip;
    private bool _hasCellProperty;
    private bool _suppressCellApply;

    public static readonly DependencyProperty CellProperty = DependencyProperty.Register(
        nameof(Cell), typeof(SpreadsheetCellViewModel), typeof(SpreadsheetCellPresenter),
        new FrameworkPropertyMetadata(null, OnCellChanged));

    public SpreadsheetCellPresenter(bool isBaseSide, int columnIndex = -1)
    {
        _isBaseSide = isBaseSide;
        _columnIndex = columnIndex;
        Name = "CellChrome";
        MinHeight = 27;
        // Match Ui.CellPadding and Ui.SpreadsheetFontSize without allocating a
        // resource dictionary or style for each recycled cell presenter.
        Padding = new Thickness(8, 0, 8, 0);
        ClipToBounds = true;
        SetResourceReference(BackgroundProperty, "PanelBrush");
        _text = new InlineDiffTextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = CellFont,
            FontSize = 13,
            TextWrapping = TextWrapping.NoWrap
        };
        _text.SetResourceReference(TextBlock.ForegroundProperty, "InkBrush");
        Child = _text;
        if (columnIndex >= 0)
        {
            DataContextChanged += OnRowChanged;
        }
    }

    private void OnRowChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateRow(e.NewValue);

    internal void UpdateRow(object? value)
    {
        if (value is SpreadsheetRowViewModel row && row.IsDeferred)
        {
            _deferredRow = row;
            if (row.TryGetFastUnchangedCell(_isBaseSide, _columnIndex, out var plainText))
            {
                ClearCellPropertySilently();
                if (_backgroundKind != DiffKind.Unchanged)
                {
                    _backgroundKind = DiffKind.Unchanged;
                    SetResourceReference(BackgroundProperty, "PanelBrush");
                }

                if (!_hasDeferredToolTip)
                {
                    _hasDeferredToolTip = true;
                    ToolTip = LazyToolTipSentinel;
                }

                _text.SetUnchangedPlainText(plainText);
                return;
            }

            var deferredCells = _isBaseSide ? row.BaseCells : row.MineCells;
            var deferredCell = (uint)_columnIndex < (uint)deferredCells.Count ? deferredCells[_columnIndex] : null;
            if (deferredCell is null)
            {
                ClearCellPropertySilently();
                ClearDeferredToolTip();
                ApplyCell(null, deferToolTip: true);
                return;
            }

            SetCellPropertySilently(deferredCell);
            if (!_hasDeferredToolTip)
            {
                _hasDeferredToolTip = true;
                ToolTip = LazyToolTipSentinel;
            }

            ApplyCell(deferredCell, deferToolTip: true);
            return;
        }

        _deferredRow = null;
        ClearDeferredToolTip();
        var plainRow = value as SpreadsheetRowViewModel;
        var cells = _isBaseSide ? plainRow?.BaseCells : plainRow?.MineCells;
        var cell = cells is not null && (uint)_columnIndex < (uint)cells.Count ? cells[_columnIndex] : null;
        if (!ReferenceEquals(Cell, cell))
        {
            Cell = cell;
        }
        else if (cell is null)
        {
            ApplyCell(null, deferToolTip: false);
        }
    }

    protected override void OnToolTipOpening(ToolTipEventArgs e)
    {
        if (_hasDeferredToolTip && _deferredRow is { } row)
        {
            if (row.TryGetDeferredToolTip(_isBaseSide, _columnIndex, out var text) && !string.IsNullOrEmpty(text))
            {
                ToolTip = text;
                _hasDeferredToolTip = false;
            }
            else
            {
                e.Handled = true;
            }
        }

        base.OnToolTipOpening(e);
    }

    public SpreadsheetCellViewModel? Cell
    {
        get => (SpreadsheetCellViewModel?)GetValue(CellProperty);
        set => SetValue(CellProperty, value);
    }

    private static void OnCellChanged(DependencyObject source, DependencyPropertyChangedEventArgs args)
    {
        var presenter = (SpreadsheetCellPresenter)source;
        presenter._hasCellProperty = args.NewValue is not null;
        if (!presenter._suppressCellApply)
        {
            presenter._deferredRow = null;
            presenter._hasDeferredToolTip = false;
            presenter.ApplyCell(args.NewValue as SpreadsheetCellViewModel, deferToolTip: false);
        }
    }

    private void SetCellPropertySilently(SpreadsheetCellViewModel value)
    {
        _suppressCellApply = true;
        try
        {
            Cell = value;
        }
        finally
        {
            _suppressCellApply = false;
        }
    }

    private void ClearCellPropertySilently()
    {
        if (!_hasCellProperty)
        {
            return;
        }

        _suppressCellApply = true;
        try
        {
            ClearValue(CellProperty);
        }
        finally
        {
            _suppressCellApply = false;
        }
    }

    private void ClearDeferredToolTip()
    {
        if (!_hasDeferredToolTip)
        {
            return;
        }

        _hasDeferredToolTip = false;
        ClearValue(ToolTipProperty);
    }

    private void ApplyCell(SpreadsheetCellViewModel? value, bool deferToolTip)
    {
        var kind = value is null ? DiffKind.Unchanged
            : SpreadsheetCellViewModel.GetEmphasisKind(value.Kind, value.IsContentReplacement, _isBaseSide);
        if (_backgroundKind != kind)
        {
            _backgroundKind = kind;
            SetResourceReference(BackgroundProperty, BackgroundResource(kind));
        }

        if (!deferToolTip)
        {
            ToolTip = value?.ToolTipText;
        }

        if (value is null)
        {
            _text.SetUnchangedPlainText(string.Empty);
            return;
        }

        if (value.Kind == DiffKind.Unchanged)
        {
            _text.SetUnchangedPlainText(value.Text);
            return;
        }

        _text.DiffKind = kind;
        _text.Segments = value.Segments;
    }

    internal static string BackgroundResource(DiffKind kind) => kind switch
    {
        DiffKind.Added => "Diff.Cell.Added",
        DiffKind.Deleted => "Diff.Cell.Deleted",
        DiffKind.Modified => "Diff.Cell.Modified",
        DiffKind.Moved => "Diff.Cell.Moved",
        DiffKind.Conflict => "Diff.Cell.Conflict",
        DiffKind.Unsupported => "Diff.Cell.Unsupported",
        _ => "PanelBrush"
    };
}

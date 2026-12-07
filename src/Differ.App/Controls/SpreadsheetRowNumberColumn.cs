using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Differ.App.ViewModels;
using Differ.Core.Models;

namespace Differ.App.Controls;

/// <summary>
/// Lightweight row-number gutter column that avoids DataTemplate / DataTrigger
/// evaluation on every recycled spreadsheet row during scrolling.
/// </summary>
internal sealed class SpreadsheetRowNumberColumn : DataGridColumn
{
    public bool IsBaseSide { get; set; }

    public SpreadsheetRowNumberColumn()
    {
        IsReadOnly = true;
    }

    public SpreadsheetRowNumberColumn(bool isBaseSide)
    {
        IsBaseSide = isBaseSide;
        IsReadOnly = true;
    }

    protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
    {
        var presenter = new SpreadsheetRowNumberPresenter(IsBaseSide);
        presenter.UpdateRow(dataItem);
        return presenter;
    }

    protected override FrameworkElement GenerateEditingElement(DataGridCell cell, object dataItem) =>
        GenerateElement(cell, dataItem);
}

internal sealed class SpreadsheetRowNumberPresenter : Grid
{
    private static readonly FontFamily GutterFont = new("Cascadia Mono, Consolas");
    private readonly Border _marker;
    private readonly TextBlock _number;
    private readonly bool _isBaseSide;
    private DiffKind _kind = (DiffKind)(-1);
    private string _lastText = string.Empty;

    public SpreadsheetRowNumberPresenter(bool isBaseSide)
    {
        _isBaseSide = isBaseSide;
        SetResourceReference(BackgroundProperty, "Dui.Surface.PaneHeader");
        _marker = new Border
        {
            Width = 3,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent
        };
        _number = new TextBlock
        {
            Margin = new Thickness(7, 0, 6, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = GutterFont
        };
        _number.SetResourceReference(TextBlock.FontSizeProperty, "Ui.MetadataFontSize");
        _number.SetResourceReference(TextBlock.ForegroundProperty, "Dui.Text.Secondary");
        Children.Add(_marker);
        Children.Add(_number);
        DataContextChanged += OnRowChanged;
    }

    private void OnRowChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateRow(e.NewValue);

    internal void UpdateRow(object? value)
    {
        if (value is not SpreadsheetRowViewModel row)
        {
            if (_kind != DiffKind.Unchanged)
            {
                _kind = DiffKind.Unchanged;
                _marker.Background = Brushes.Transparent;
                ClearValue(ToolTipProperty);
            }

            if (_lastText.Length > 0)
            {
                _lastText = string.Empty;
                _number.Text = string.Empty;
            }

            return;
        }

        if (_kind != row.Kind)
        {
            _kind = row.Kind;
            var markerKey = MarkerResource(row.Kind);
            if (markerKey.Length == 0)
            {
                _marker.Background = Brushes.Transparent;
            }
            else
            {
                _marker.SetResourceReference(Border.BackgroundProperty, markerKey);
            }

            ToolTip = row.KindLabel;
        }

        var text = _isBaseSide ? row.BaseRowNumberText : row.MineRowNumberText;
        if (!string.Equals(_lastText, text, StringComparison.Ordinal))
        {
            _lastText = text;
            _number.Text = text;
        }
    }

    private static string MarkerResource(DiffKind kind) => kind switch
    {
        DiffKind.Added => "Diff.Row.Added.Border",
        DiffKind.Deleted => "Diff.Row.Deleted.Border",
        DiffKind.Modified => "Diff.Row.Modified.Border",
        DiffKind.Moved => "Diff.Row.Moved.Border",
        DiffKind.Conflict => "Diff.Row.Conflict.Border",
        DiffKind.Unsupported => "Diff.Row.Unsupported.Border",
        _ => string.Empty
    };
}

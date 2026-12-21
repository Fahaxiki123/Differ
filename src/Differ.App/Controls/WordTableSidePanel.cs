using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Differ.App.ViewModels;
using Differ.Core.Models;

namespace Differ.App.Controls;

/// <summary>
/// Renders one side of a Word table row by reusing Border + WordInlineDiffTextBlock
/// cells directly instead of recreating nested ItemsControl / DataTemplate trees
/// when ListBoxItem containers recycle during scrolling.
/// </summary>
internal sealed class WordTableSidePanel : UniformGrid
{
    private static readonly FontFamily TableFont = new("Microsoft YaHei UI, Segoe UI");
    private static readonly Thickness CellPadding = new(10, 8, 10, 8);
    private static readonly Thickness CellBorderThickness = new(0, 0, 1, 1);

    public static readonly DependencyProperty CellsProperty = DependencyProperty.Register(
        nameof(Cells),
        typeof(IReadOnlyList<WordTableCellViewModel>),
        typeof(WordTableSidePanel),
        new PropertyMetadata(null, OnPresentationChanged));

    public static readonly DependencyProperty SideProperty = DependencyProperty.Register(
        nameof(Side),
        typeof(WordDiffSide),
        typeof(WordTableSidePanel),
        new PropertyMetadata(WordDiffSide.Base, OnPresentationChanged));

    public WordDiffSide Side
    {
        get => (WordDiffSide)GetValue(SideProperty);
        set => SetValue(SideProperty, value);
    }

    public IReadOnlyList<WordTableCellViewModel>? Cells
    {
        get => (IReadOnlyList<WordTableCellViewModel>?)GetValue(CellsProperty);
        set => SetValue(CellsProperty, value);
    }

    private static void OnPresentationChanged(DependencyObject source, DependencyPropertyChangedEventArgs args)
    {
        // A template can bind Cells before setting Side. Refresh on either change.
        var panel = (WordTableSidePanel)source;
        panel.ApplyCells(panel.Cells);
    }

    private void ApplyCells(IReadOnlyList<WordTableCellViewModel>? cells)
    {
        var count = cells?.Count ?? 0;
        if (count == 0)
        {
            if (Children.Count > 0)
            {
                Children.Clear();
            }

            Columns = 1;
            return;
        }

        if (Columns != count)
        {
            Columns = count;
        }

        while (Children.Count > count)
        {
            Children.RemoveAt(Children.Count - 1);
        }

        var side = Side;
        for (var index = 0; index < count; index++)
        {
            TableCellSlot slot;
            if (index < Children.Count)
            {
                slot = (TableCellSlot)Children[index];
            }
            else
            {
                slot = new TableCellSlot();
                Children.Add(slot);
            }

            slot.Update(cells![index], side);
        }
    }

    private sealed class TableCellSlot : Border
    {
        private readonly WordInlineDiffTextBlock _text;
        private DiffKind _backgroundKind = (DiffKind)(-1);
        private string? _lastToolTip;

        public TableCellSlot()
        {
            Padding = CellPadding;
            BorderThickness = CellBorderThickness;
            SetResourceReference(BorderBrushProperty, "BorderBrush");
            SetResourceReference(BackgroundProperty, "PanelBrush");
            _text = new WordInlineDiffTextBlock
            {
                FontFamily = TableFont,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap
            };
            _text.SetResourceReference(TextBlock.ForegroundProperty, "InkBrush");
            Child = _text;
        }

        public void Update(WordTableCellViewModel cell, WordDiffSide side)
        {
            if (_text.Side != side)
            {
                _text.Side = side;
            }

            var isBaseSide = side == WordDiffSide.Base;
            var kind = cell.Kind;
            var backgroundKind = isBaseSide
                ? kind is DiffKind.Deleted or DiffKind.Modified ? kind : DiffKind.Unchanged
                : kind is DiffKind.Added or DiffKind.Modified ? kind : DiffKind.Unchanged;
            if (_backgroundKind != backgroundKind)
            {
                _backgroundKind = backgroundKind;
                SetResourceReference(BackgroundProperty, BackgroundResource(backgroundKind, isBaseSide));
            }

            if (_text.DiffKind != kind)
            {
                _text.DiffKind = kind;
            }

            var segments = isBaseSide ? cell.OldSegments : cell.NewSegments;
            if (!ReferenceEquals(_text.Segments, segments))
            {
                _text.Segments = segments;
            }

            var toolTip = isBaseSide ? cell.OldText : cell.NewText;
            if (!string.Equals(_lastToolTip, toolTip, StringComparison.Ordinal))
            {
                _lastToolTip = toolTip;
                _text.ToolTip = toolTip;
            }
        }

        private static string BackgroundResource(DiffKind kind, bool isBaseSide) => kind switch
        {
            DiffKind.Deleted when isBaseSide => "Diff.WordPane.Base.Deleted",
            DiffKind.Added when !isBaseSide => "Diff.WordPane.Mine.Added",
            DiffKind.Modified => "Diff.WordPane.Modified",
            _ => "PanelBrush"
        };
    }
}

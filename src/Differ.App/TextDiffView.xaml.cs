using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Differ.App.Controls;
using Differ.App.Resources;
using Differ.App.Services;
using Differ.App.ViewModels;
using Differ.Core.Models;

namespace Differ.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "WPF owns the view lifetime; Unloaded deterministically releases viewport and layout event subscriptions, and Loaded creates fresh bindings.")]
public partial class TextDiffView : UserControl, IComparisonPaneFocusTarget
{
    private ReadingLayoutBinding? _readingLayout;
    private DiffWindowViewModel? _viewModel;
    private ScrollViewer? _baseScrollViewer;
    private ScrollViewer? _mineScrollViewer;
    private ScrollContentPresenter? _baseBodyViewport;
    private ScrollContentPresenter? _mineBodyViewport;
    private DispatcherOperation? _railLayoutOperation;
    private bool _railEnabled;
    private int _railWheelRemainder;
    private bool _isSynchronizingScroll;

    public TextDiffView()
    {
        InitializeComponent();
        VerticalRail.ScrollRequested += ScrollFromRail;
        VerticalRail.WheelRequested += ScrollRailByWheel;
        VerticalRail.MarkerInvoked += SelectRailMarker;
        VerticalRail.PreviewChanged += ShowRailPreview;
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) QueueRailLayout();
            else RailPreviewPopup.IsOpen = false;
        };
        SizeChanged += (_, _) => QueueRailLayout();
    }

    public void FocusBasePane()
    {
        Keyboard.Focus(BaseTextGrid);
    }

    public void FocusMinePane()
    {
        Keyboard.Focus(MineTextGrid);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _readingLayout?.Dispose();
        _readingLayout = ReadingLayoutBinding.Attach(this, 3, false, DetailSplitter, DetailsToggle, DetailsContent);
        AttachViewModel(DataContext as DiffWindowViewModel);
        UpdateRailMarkers();
        Dispatcher.BeginInvoke(AttachScrollViewers, DispatcherPriority.Loaded);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _readingLayout?.Dispose();
        _readingLayout = null;
        AttachViewModel(null);
        DetachScrollViewers();
    }

    private void OnDataContextChanged(
        object sender,
        DependencyPropertyChangedEventArgs e)
    {
        AttachViewModel(e.NewValue as DiffWindowViewModel);
        UpdateRailMarkers();
    }

    private void AttachViewModel(DiffWindowViewModel? viewModel)
    {
        if (ReferenceEquals(_viewModel, viewModel))
        {
            return;
        }

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = viewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (string.Equals(
            e.PropertyName,
            nameof(DiffWindowViewModel.TextRows),
            StringComparison.Ordinal))
        {
            UpdateRailMarkers();
            QueueRailLayout();
            return;
        }

        if (!string.Equals(
            e.PropertyName,
            nameof(DiffWindowViewModel.SelectedTextRow),
            StringComparison.Ordinal))
        {
            return;
        }

        VerticalRail.UpdateSelection(_viewModel?.SelectedTextRow?.StableId);
        Dispatcher.BeginInvoke(
            ScrollSelectedRowIntoView,
            DispatcherPriority.DataBind);
    }

    private void TextGrid_Loaded(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(AttachScrollViewers, DispatcherPriority.Loaded);
    }

    private void AttachScrollViewers()
    {
        DetachScrollViewers();
        _baseScrollViewer = FindVisualChild<ScrollViewer>(BaseTextGrid);
        _mineScrollViewer = FindVisualChild<ScrollViewer>(MineTextGrid);
        if (_baseScrollViewer is not null)
        {
            _baseScrollViewer.ScrollChanged += OnBaseScrollChanged;
            _baseBodyViewport = FindVisualChild<ScrollContentPresenter>(_baseScrollViewer);
            if (_baseBodyViewport is not null) _baseBodyViewport.SizeChanged += OnRailViewportSizeChanged;
        }

        if (_mineScrollViewer is not null)
        {
            _mineScrollViewer.ScrollChanged += OnMineScrollChanged;
            _mineBodyViewport = FindVisualChild<ScrollContentPresenter>(_mineScrollViewer);
            if (_mineBodyViewport is not null) _mineBodyViewport.SizeChanged += OnRailViewportSizeChanged;
        }

        QueueRailLayout();
    }

    private void DetachScrollViewers()
    {
        if (_baseBodyViewport is not null) _baseBodyViewport.SizeChanged -= OnRailViewportSizeChanged;
        if (_mineBodyViewport is not null) _mineBodyViewport.SizeChanged -= OnRailViewportSizeChanged;
        _baseBodyViewport = null;
        _mineBodyViewport = null;

        if (_baseScrollViewer is not null)
        {
            _baseScrollViewer.ScrollChanged -= OnBaseScrollChanged;
        }

        if (_mineScrollViewer is not null)
        {
            _mineScrollViewer.ScrollChanged -= OnMineScrollChanged;
        }

        _baseScrollViewer = null;
        _mineScrollViewer = null;
        _railLayoutOperation?.Abort();
        _railLayoutOperation = null;
        RailPreviewPopup.IsOpen = false;
        VerticalRail.CancelViewportDrag();
        _railWheelRemainder = 0;
    }

    private void OnRailViewportSizeChanged(object sender, SizeChangedEventArgs e) => QueueRailLayout();

    private void OnBaseScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        SynchronizeScroll(_mineScrollViewer, e);
        OnRailScrollChanged(e);
    }

    private void OnMineScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        SynchronizeScroll(_baseScrollViewer, e);
        OnRailScrollChanged(e);
    }

    private void OnRailScrollChanged(ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            QueueRailLayout();
        }
        if (e.VerticalChange != 0 || e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            UpdateRailViewport(e.VerticalOffset);
        }
    }

    private void QueueRailLayout()
    {
        if (!IsLoaded || !IsVisible || _railLayoutOperation?.Status == DispatcherOperationStatus.Pending)
        {
            return;
        }

        _railLayoutOperation = Dispatcher.BeginInvoke(UpdateRailLayout, DispatcherPriority.Render);
    }

    private void UpdateRailLayout()
    {
        _railLayoutOperation = null;
        if (!IsVisible) return;
        if (_baseBodyViewport is not { ActualHeight: > 0 } left
            || _mineBodyViewport is not { ActualHeight: > 0 } right
            || _mineScrollViewer is null || _baseScrollViewer is null)
        {
            SetRailEnabled(false);
            return;
        }

        var leftBody = left.TransformToAncestor(BaseTextGrid).TransformBounds(new Rect(left.RenderSize));
        var rightBody = right.TransformToAncestor(MineTextGrid).TransformBounds(new Rect(right.RenderSize));
        var top = Math.Max(leftBody.Top, rightBody.Top);
        var bottom = Math.Min(leftBody.Bottom, rightBody.Bottom);
        if (top < 0 || bottom <= top)
        {
            SetRailEnabled(false);
            return;
        }

        var margin = new Thickness(0, top, 0, Math.Max(0, MineTextGrid.ActualHeight - bottom));
        if (VerticalRail.Margin != margin)
        {
            VerticalRail.Margin = margin;
        }
        SetRailEnabled(true);
        UpdateRailViewport();
    }

    private void SetRailEnabled(bool enabled)
    {
        _railEnabled = enabled;
        VerticalRail.SetCurrentValue(VisibilityProperty, enabled ? Visibility.Visible : Visibility.Collapsed);
        var visibility = enabled ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        if (ScrollViewer.GetVerticalScrollBarVisibility(BaseTextGrid) != visibility)
        {
            ScrollViewer.SetVerticalScrollBarVisibility(BaseTextGrid, visibility);
            ScrollViewer.SetVerticalScrollBarVisibility(MineTextGrid, visibility);
        }
        if (!enabled)
        {
            VerticalRail.CancelViewportDrag();
            RailPreviewPopup.IsOpen = false;
        }
    }

    private void UpdateRailViewport(double? offset = null)
    {
        if (_railEnabled && _mineScrollViewer is { } scroll)
        {
            VerticalRail.UpdateViewport(scroll.ExtentHeight, scroll.ViewportHeight, offset ?? scroll.VerticalOffset);
        }
    }

    private void UpdateRailMarkers()
    {
        var rows = _viewModel?.TextRows;
        if (rows is null || rows.Count == 0)
        {
            VerticalRail.UpdateMarkers([]);
            VerticalRail.UpdateSelection(null);
            return;
        }

        var markers = new List<ComparisonRailMarker>();
        var total = (double)rows.Count;
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (row.Kind == DiffKind.Unchanged || row.IsCollapsed) continue;
            markers.Add(new ComparisonRailMarker(
                row.StableId,
                row.Kind,
                (index + 0.5) / total,
                index));
        }

        VerticalRail.UpdateMarkers(markers);
        VerticalRail.UpdateSelection(_viewModel?.SelectedTextRow?.StableId);
    }

    private void ScrollFromRail(double offset)
    {
        var target = Math.Floor(offset);
        try
        {
            _isSynchronizingScroll = true;
            _baseScrollViewer?.ScrollToVerticalOffset(target);
            _mineScrollViewer?.ScrollToVerticalOffset(target);
        }
        finally
        {
            _isSynchronizingScroll = false;
        }

        UpdateRailViewport(target);
    }

    private void ScrollRailByWheel(int delta)
    {
        if (_mineScrollViewer is not { } scroll || delta == 0) return;
        var lines = SystemParameters.WheelScrollLines;
        const int wheelStep = 120;
        var unit = lines < 0 ? 1 : lines;
        var movement = (long)delta * unit + _railWheelRemainder;
        var steps = movement / wheelStep;
        _railWheelRemainder = (int)(movement % wheelStep);
        for (var step = 0L; step < Math.Abs(steps); step++)
        {
            if (lines < 0)
            {
                if (steps > 0) scroll.PageUp();
                else scroll.PageDown();
            }
            else if (steps > 0) scroll.LineUp();
            else scroll.LineDown();
        }
    }

    private void SelectRailMarker(ComparisonRailMarker marker)
    {
        if (_viewModel is not { } viewModel) return;
        var rows = viewModel.TextRows;
        if ((uint)marker.Index >= (uint)rows.Count) return;
        viewModel.SelectedTextRow = rows[marker.Index];
        ScrollSelectedRowIntoView();
    }

    private void ShowRailPreview(ComparisonRailMarker? marker, double y)
    {
        if (!IsVisible || marker is not { } hit || _viewModel is not { } viewModel)
        {
            RailPreviewPopup.IsOpen = false;
            return;
        }

        var rows = viewModel.TextRows;
        if ((uint)hit.Index >= (uint)rows.Count)
        {
            RailPreviewPopup.IsOpen = false;
            return;
        }

        var row = rows[hit.Index];
        RailPreviewAddress.Text = !string.IsNullOrWhiteSpace(row.Path)
            ? row.Path
            : $"{row.OldLineNumberText} ↔ {row.NewLineNumberText}";
        RailPreviewKind.Text = row.KindLabel;
        RailBasePreview.Text = PreviewText(row.OldText);
        RailMinePreview.Text = PreviewText(row.NewText);
        RailPreviewPopup.VerticalOffset = Math.Clamp(y * VerticalRail.ReadingScale - 46,
            0, Math.Max(0, VerticalRail.ActualHeight * VerticalRail.ReadingScale - 124));
        RailPreviewPopup.IsOpen = true;
    }

    private static string PreviewText(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Strings.OverviewEmpty;
        var compact = value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        const int limit = 180;
        if (compact.Length <= limit) return compact;
        var cut = char.IsHighSurrogate(compact[limit - 1]) ? limit - 1 : limit;
        return compact[..cut] + "…";
    }

    private void SynchronizeScroll(
        ScrollViewer? target,
        ScrollChangedEventArgs e)
    {
        if (_isSynchronizingScroll || target is null)
        {
            return;
        }

        var verticalChanged = Math.Abs(e.VerticalChange) > double.Epsilon;
        var horizontalChanged = Math.Abs(e.HorizontalChange) > double.Epsilon;
        if (!verticalChanged && !horizontalChanged)
        {
            return;
        }

        try
        {
            _isSynchronizingScroll = true;
            if (verticalChanged
                && Math.Abs(target.VerticalOffset - e.VerticalOffset) > 0.1)
            {
                target.ScrollToVerticalOffset(e.VerticalOffset);
            }

            if (horizontalChanged
                && Math.Abs(target.HorizontalOffset - e.HorizontalOffset) > 0.1)
            {
                target.ScrollToHorizontalOffset(e.HorizontalOffset);
            }
        }
        finally
        {
            _isSynchronizingScroll = false;
        }
    }

    private void TextGrid_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        ScrollSelectedRowIntoView();
    }

    private void ScrollSelectedRowIntoView()
    {
        if (_viewModel?.SelectedTextRow is not { } selectedRow)
        {
            return;
        }

        BaseTextGrid.ScrollIntoView(selectedRow);
        MineTextGrid.ScrollIntoView(selectedRow);
    }

    private void TextGrid_ContextMenuOpening(
        object sender,
        ContextMenuEventArgs e)
    {
        // WPF does not move selection on right-click, so the menu would
        // otherwise act on whatever was selected before. Promote the row under
        // the cursor first; both grids share SelectedTextRow, so setting it on
        // either one keeps the panes and the other grid in step.
        if (e.OriginalSource is DependencyObject source
            && FindAncestor<DataGridRow>(source) is { } row
            && row.Item is TextDiffRowViewModel textRow
            && _viewModel is not null)
        {
            _viewModel.SelectedTextRow = textRow;
        }

        if (_viewModel?.SelectedTextRow is null)
        {
            e.Handled = true;
        }
    }

    private void TextGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // ClipboardCopyMode is None because every column is a template column
        // with no ClipboardContentBinding, which would copy empty strings.
        // Handle Ctrl+C here so the focused side is copied instead.
        if (e.Key is not (Key.C or Key.Insert)
            || (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
        {
            return;
        }

        if (_viewModel?.SelectedTextRow is not { } selectedRow)
        {
            return;
        }

        DiffClipboard.CopyText(ReferenceEquals(sender, MineTextGrid)
            ? selectedRow.NewText
            : selectedRow.OldText);
        e.Handled = true;
    }

    private void CopyBaseSide_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedTextRow is { } selectedRow)
        {
            DiffClipboard.CopyText(selectedRow.OldText);
        }
    }

    private void CopyMineSide_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedTextRow is { } selectedRow)
        {
            DiffClipboard.CopyText(selectedRow.NewText);
        }
    }

    private void CopyBothSides_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel?.SelectedTextRow is { } selectedRow)
        {
            DiffClipboard.CopyBothSides(
                selectedRow.OldText,
                selectedRow.NewText);
        }
    }

    private static T? FindAncestor<T>(DependencyObject source)
        where T : DependencyObject
    {
        var current = source;
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            // Hit testing over an InlineDiffTextBlock can surface a Run, which
            // is a TextElement rather than a Visual, so fall back to the
            // logical tree to bridge back into the visual hierarchy.
            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var index = 0;
             index < VisualTreeHelper.GetChildrenCount(parent);
             index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                return match;
            }

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Differ.App.ViewModels;

namespace Differ.App.Services;

internal sealed class ComparisonViewportBridge : IDisposable
{
    private readonly FrameworkElement _view;
    private readonly ScrollViewer _scroll;
    private readonly ItemsControl _items;
    private readonly DiffWindowViewModel? _owner;
    private Panel? _itemsPanel;
    private DispatcherOperation? _update;
    private DispatcherOperation? _center;
    private bool _disposed;
    private readonly int _leadingPinnedItems;
    private double _lastViewportStart = double.NaN;
    private double _lastViewportEnd = double.NaN;
    private int _lastItemCount = -1;

    public ComparisonViewportBridge(FrameworkElement view, ScrollViewer scroll, ItemsControl items, int leadingPinnedItems = 0)
    {
        _view = view;
        _scroll = scroll;
        _items = items;
        _leadingPinnedItems = leadingPinnedItems;
        _owner = FindOwner(view);
        _scroll.ScrollChanged += OnScrollChanged;
        _view.IsVisibleChanged += OnVisibilityChanged;
        _view.SizeChanged += OnSizeChanged;
        if (_owner is not null)
        {
            _owner.OverviewScrollRequested += OnScrollRequested;
        }

        QueueUpdate();
    }

    public void Dispose()
    {
        _disposed = true;
        _scroll.ScrollChanged -= OnScrollChanged;
        _view.IsVisibleChanged -= OnVisibilityChanged;
        _view.SizeChanged -= OnSizeChanged;
        if (_owner is not null)
        {
            _owner.OverviewScrollRequested -= OnScrollRequested;
        }

        _update?.Abort();
        _center?.Abort();
    }

    internal static DiffWindowViewModel? FindOwner(DependencyObject? element)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { DataContext: DiffWindowViewModel owner })
            {
                return owner;
            }
        }

        return null;
    }

    internal static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }

            if (FindScrollViewer(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0 || e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            QueueUpdate();
        }
    }
    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _lastViewportStart = double.NaN;
        _lastViewportEnd = double.NaN;
        QueueUpdate();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _lastViewportStart = double.NaN;
        _lastViewportEnd = double.NaN;
        QueueUpdate();
    }

    private void QueueUpdate()
    {
        if (_disposed || _owner is null || !_view.IsVisible || _update?.Status == DispatcherOperationStatus.Pending)
        {
            return;
        }

        _update = _view.Dispatcher.BeginInvoke(UpdateViewport, DispatcherPriority.Render);
    }

    private void UpdateViewport()
    {
        _update = null;
        if (_disposed || !_view.IsVisible || _owner is null)
        {
            return;
        }

        var first = int.MaxValue;
        var last = -1;
        var scrollHeight = _scroll.ActualHeight;
        if (_itemsPanel is null || VisualTreeHelper.GetParent(_itemsPanel) is null)
        {
            _itemsPanel = FindItemsPanel(_items);
        }

        if (_itemsPanel is { } panel)
        {
            var children = panel.Children;
            for (var childIndex = 0; childIndex < children.Count; childIndex++)
            {
                if (children[childIndex] is FrameworkElement container)
                {
                    InspectContainer(container, scrollHeight, ref first, ref last);
                }
            }
        }
        else
        {
            foreach (var container in RealizedContainers(_items))
            {
                InspectContainer(container, scrollHeight, ref first, ref last);
            }
        }

        double start;
        double end;
        var itemCount = _items.Items.Count;
        if (last >= first && itemCount > 0)
        {
            var overviewCount = Math.Max(itemCount + _leadingPinnedItems, _owner.DiffRows.Count);
            start = (double)(first + _leadingPinnedItems) / overviewCount;
            end = (double)(last + 1 + _leadingPinnedItems) / overviewCount;
        }
        else
        {
            var extent = Math.Max(_scroll.ExtentHeight, _scroll.ViewportHeight);
            start = extent > 0 ? _scroll.VerticalOffset / extent : 0;
            end = extent > 0 ? (_scroll.VerticalOffset + _scroll.ViewportHeight) / extent : 1;
        }

        if (_lastItemCount == itemCount
            && Math.Abs(start - _lastViewportStart) < 0.0002
            && Math.Abs(end - _lastViewportEnd) < 0.0002)
        {
            return;
        }

        _lastItemCount = itemCount;
        _lastViewportStart = start;
        _lastViewportEnd = end;
        _owner.SetOverviewViewport(start, end);
    }

    private void InspectContainer(FrameworkElement container, double scrollHeight, ref int first, ref int last)
    {
        if (!container.IsVisible || container.ActualHeight <= 0)
        {
            return;
        }

        var index = _items.ItemContainerGenerator.IndexFromContainer(container);
        if (index < 0)
        {
            return;
        }

        var bounds = container.TransformToAncestor(_scroll)
            .TransformBounds(new Rect(0, 0, container.ActualWidth, container.ActualHeight));
        if (bounds.Bottom > 0 && bounds.Top < scrollHeight)
        {
            if (index < first)
            {
                first = index;
            }

            if (index > last)
            {
                last = index;
            }
        }
    }

    private static Panel? FindItemsPanel(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is ItemsPresenter presenter && VisualTreeHelper.GetChildrenCount(presenter) > 0
                && VisualTreeHelper.GetChild(presenter, 0) is Panel panel)
            {
                return panel;
            }

            if (FindItemsPanel(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static IEnumerable<FrameworkElement> RealizedContainers(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is DataGridRow or ListBoxItem)
            {
                yield return (FrameworkElement)child;
            }
            else
            {
                foreach (var container in RealizedContainers(child))
                {
                    yield return container;
                }
            }
        }
    }

    private void OnScrollRequested(object? sender, OverviewScrollEventArgs e)
    {
        if (!_view.IsVisible || _disposed)
        {
            return;
        }

        if (e.TargetFraction is { } position)
        {
            _center?.Abort();
            _center = _view.Dispatcher.BeginInvoke(() =>
            {
                _center = null;
                if (!_disposed && _view.IsVisible)
                {
                    var gridPosition = _items.Items.Count > 0
                        ? Math.Max(0, position * Math.Max(_items.Items.Count + _leadingPinnedItems, _owner?.DiffRows.Count ?? 0) - _leadingPinnedItems) / _items.Items.Count
                        : position;
                    _scroll.ScrollToVerticalOffset(Math.Max(0, gridPosition * _scroll.ExtentHeight - _scroll.ViewportHeight / 2));
                }
            }, DispatcherPriority.Render);
            return;
        }

        var steps = Math.Clamp(Math.Abs(e.WheelDelta) / 40, 1, 12);
        for (var index = 0; index < steps; index++)
        {
            if (e.WheelDelta > 0)
            {
                _scroll.LineUp();
            }
            else
            {
                _scroll.LineDown();
            }
        }
    }
}

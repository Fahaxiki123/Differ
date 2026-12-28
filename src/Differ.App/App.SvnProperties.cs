using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Differ.App.Resources;
using Differ.App.Services;
using Differ.App.ViewModels;
using Differ.Core.External;
using Differ.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Differ.App;

public partial class App
{
    private readonly SvnPropertyInbox _propertyInbox = new(SvnPropertyInbox.IsPreparing);
    private DispatcherTimer? _propertyTimer;
    private DiffWindow? _comparisonWindow;
    private int _propertyReads;

    private async Task ReceiveSessionAsync(ExternalDiffSession session, CancellationToken cancellationToken)
    {
        var provider = _serviceProvider ?? throw new InvalidOperationException();
        var store = provider.GetRequiredService<ExternalDiffSessionStore>();
        if (session.Request.InvocationSource == ExternalDiffRequest.PropertySource)
        {
            // Don't construct or show a file window while TortoiseSVN is still sending
            // its property pairs. The session can be retired as soon as values are owned.
            _propertyReads++;
            try
            {
                var change = await SvnPropertyReader.ReadAsync(session, cancellationToken);
                _propertyInbox.AcceptProperty(session, change, DateTimeOffset.UtcNow);
                ScheduleExpiry();
            }
            finally
            {
                _propertyReads--;
                store.TryDelete(session);
            }
            return;
        }

        if (_comparisonWindow is null)
        {
            _comparisonWorkspace = new ComparisonWorkspaceViewModel(
                provider.GetRequiredService<DiffCoordinator>(),
                provider.GetRequiredService<ComparisonLoadScheduler>(),
                store,
                provider.GetRequiredService<ILoggerFactory>(),
                provider.GetRequiredService<UserPreferencesService>());
            _comparisonWorkspace.Tabs.CollectionChanged += OnFileTabsChanged;
            _comparisonWindow = new DiffWindow(
                _comparisonWorkspace,
                provider.GetRequiredService<IThemeService>(),
                persistWindowLayout: true,
                updateService: provider.GetRequiredService<IAppUpdateService>());
            _comparisonWindow.Closed += OnComparisonClosed;
            MainWindow = _comparisonWindow;
        }

        var tab = _comparisonWorkspace!.AddSession(session);
        _propertyInbox.AcceptContent(session, tab.TabId, DateTimeOffset.UtcNow, changes =>
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            tab.SetSvnProperties(changes);
            if (changes.Count > 0)
                PerformanceLog.Write("svn-properties-attached", "Property",
                    System.Diagnostics.Stopwatch.GetElapsedTime(started), units: changes.Count);
        });
        ScheduleExpiry();
        if (_comparisonWindow.WindowState == WindowState.Minimized)
            _comparisonWindow.WindowState = WindowState.Normal;
        _comparisonWindow.Show();
        _comparisonWindow.Activate();
    }

    private void OnFileTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is null) return;
        foreach (DiffWindowViewModel tab in e.OldItems)
            _propertyInbox.Forget(tab.TabId);
    }

    private void OnComparisonClosed(object? sender, EventArgs e)
    {
        _comparisonWorkspace!.Tabs.CollectionChanged -= OnFileTabsChanged;
        _comparisonWorkspace = null;
        _comparisonWindow = null;
        _propertyInbox.ClearContent();
        ExitIfFinished();
    }

    private void ScheduleExpiry()
    {
        if (_propertyInbox.IsIdle) return;
        _propertyTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250),
            DispatcherPriority.Background, OnPropertyExpiry, Dispatcher);
        _propertyTimer.Start();
    }

    private void OnPropertyExpiry(object? sender, EventArgs e)
    {
        foreach (var group in _propertyInbox.Expire(DateTimeOffset.UtcNow))
            ReviewProperties(group);
        if (_propertyInbox.IsIdle)
            _propertyTimer?.Stop();
    }

    private void ReviewProperties(IReadOnlyList<SvnPropertyChange> changes)
    {
        var target = changes[0].Target ?? changes[0].Name;
        var caption = new TextBlock
        {
            Text = target,
            ToolTip = target,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(12, 10, 12, 10)
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "Dui.Text.Primary");
        DockPanel.SetDock(caption, Dock.Top);
        var panel = new DockPanel();
        panel.Children.Add(caption);
        panel.Children.Add(new SvnPropertiesView { DataContext = SvnPropertyRowViewModel.CreateRows(changes) });
        var view = new Window
        {
            Title = Strings.PropertyReviewTitle,
            Width = 840,
            MinWidth = 620,
            Height = 340,
            MinHeight = 200,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = panel
        };
        view.SetResourceReference(Window.BackgroundProperty, "Dui.Surface.Content");
        view.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) view.Close();
        };
        view.Closed += (_, _) => ExitIfFinished();
        view.Show();
        view.Activate();
    }

    private void ExitIfFinished()
    {
        // WPF raises Closed before removing a window from Application.Windows.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!_propertyInbox.HasPending && _propertyReads == 0 && Windows.Count == 0)
                Shutdown();
        });
    }
}

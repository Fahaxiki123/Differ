using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Differ.App.Controls;
using Differ.App.Services;
using Differ.App.ViewModels;
using Differ.Core.External;
using Differ.Core.Models;
using Differ.Core.Services;
using Differ.Formats.Binary;
using Differ.Formats.Word;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Microsoft.Extensions.Logging.Abstractions;
using Word = DocumentFormat.OpenXml.Wordprocessing;

namespace Differ.App.Tests;

public sealed class ComparisonScrollRailTests
{
    [Fact]
    public void RailMaintainsSixteenDipVisualWidthAcrossReadingScales()
    {
        ThemeTestSupport.RunSta(() =>
        {
            var rail = new ComparisonScrollRail { ReadingScale = 1.0 };
            rail.Measure(new Size(100, 400));
            Assert.Equal(16, rail.DesiredSize.Width, precision: 3);

            rail.ReadingScale = 1.5;
            rail.Measure(new Size(100, 400));
            Assert.Equal(16, rail.DesiredSize.Width * 1.5, precision: 3);
        });
    }

    [Fact]
    public void DraggingViewportBandEmitsContinuousClampedScrollOffsets()
    {
        ThemeTestSupport.RunSta(() =>
        {
            var rail = new ComparisonScrollRail { Width = 16, Height = 200 };
            rail.Measure(new Size(16, 200));
            rail.Arrange(new Rect(0, 0, 16, 200));
            rail.UpdateViewport(extent: 1000, viewport: 200, offset: 100);

            var requested = new List<double>();
            var started = 0;
            var completed = 0;
            rail.DragStarted += () => started++;
            rail.DragCompleted += () => completed++;
            rail.ScrollRequested += requested.Add;

            Assert.True(rail.BeginViewportDrag(20));
            rail.DragViewportTo(70);
            rail.DragViewportTo(500);
            rail.EndViewportDrag();

            Assert.Equal(1, started);
            Assert.Equal(1, completed);
            Assert.Equal(2, requested.Count);
            Assert.Equal(350, requested[0], precision: 1);
            Assert.Equal(800, requested[1], precision: 1);
        });
    }

    [Fact]
    public void AutomationPeerExposesScrollBarRangeValueContract()
    {
        ThemeTestSupport.RunSta(() =>
        {
            var rail = new ComparisonScrollRail { SmallChange = 48, Width = 16, Height = 200 };
            rail.Measure(new Size(16, 200));
            rail.Arrange(new Rect(0, 0, 16, 200));
            rail.UpdateViewport(extent: 2000, viewport: 400, offset: 240);

            double? scrolledTo = null;
            rail.ScrollRequested += offset => scrolledTo = offset;

            var peer = UIElementAutomationPeer.CreatePeerForElement(rail);
            Assert.NotNull(peer);
            Assert.Equal(AutomationControlType.ScrollBar, peer.GetAutomationControlType());
            var range = Assert.IsAssignableFrom<IRangeValueProvider>(peer.GetPattern(PatternInterface.RangeValue));
            Assert.Equal(0, range.Minimum);
            Assert.Equal(1600, range.Maximum);
            Assert.Equal(240, range.Value);
            Assert.Equal(48, range.SmallChange);
            Assert.Equal(400, range.LargeChange);

            range.SetValue(640);
            Assert.Equal(640, scrolledTo);
        });
    }

    [Fact]
    public void WordDiffViewUsesUnifiedSixteenDipRailWithoutDuplicateVerticalScrollBar()
    {
        RunOnDispatcher(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "Differ.App.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var basePath = Path.Combine(tempDir, "base.docx");
                var minePath = Path.Combine(tempDir, "mine.docx");
                WriteWordFixture(basePath, changed: false);
                WriteWordFixture(minePath, changed: true);

                using var preferences = new UserPreferencesService(Path.Combine(tempDir, "prefs.json"));
                using var scheduler = new ComparisonLoadScheduler();
                using var workspace = new ComparisonWorkspaceViewModel(
                    new DiffCoordinator([new WordDiffAdapter()]),
                    scheduler,
                    new ExternalDiffSessionStore(Path.Combine(tempDir, "sessions")),
                    NullLoggerFactory.Instance,
                    preferences);
                var resources = LoadAppResources();
                using var themes = ThemeTestSupport.CreateService(resources, new FakeSystemThemeMonitor(AppTheme.Light));
                themes.InitializeFromSystem();
                var window = CreateOffscreenWindow(workspace, themes, resources);
                var viewModel = workspace.AddSession(CreateSession(basePath, minePath, "sample.docx"));
                try
                {
                    ShowAndWaitForComparison(viewModel, window);

                    Assert.DoesNotContain(FindVisuals<DiffOverviewView>(window), view => view.IsVisible);
                    var wordView = Assert.Single(FindVisuals<WordDiffView>(window), view => view.IsVisible);
                    var rail = Assert.IsType<ComparisonScrollRail>(wordView.FindName("VerticalRail"));
                    Assert.True(rail.IsVisible);
                    Assert.True(rail.MarkerCount > 0);
                    AssertPixelRoundedSize(16, rail.TransformToAncestor(window).TransformBounds(new Rect(rail.RenderSize)).Width, rail);

                    var listBox = Assert.IsType<ListBox>(wordView.FindName("WordRows"));
                    Assert.DoesNotContain(FindVisuals<ScrollBar>(listBox), bar =>
                        bar.Orientation == Orientation.Vertical && bar.IsVisible);

                    var scrollViewer = ComparisonViewportBridge.FindScrollViewer(listBox);
                    Assert.NotNull(scrollViewer);
                    Assert.True(scrollViewer.ScrollableHeight > 0);
                    Assert.True(rail.BeginViewportDrag(10));
                    rail.DragViewportTo(80);
                    rail.EndViewportDrag();
                    FlushLayout(window);
                    Assert.True(scrollViewer.VerticalOffset > 0);

                    preferences.ReadingScale = 1.5;
                    FlushLayout(window);
                    AssertPixelRoundedSize(16, rail.TransformToAncestor(window).TransformBounds(new Rect(rail.RenderSize)).Width, rail);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        });
    }

    [Fact]
    public void BinaryFallbackTextViewUsesUnifiedSixteenDipRailWithoutDuplicateScrollBars()
    {
        RunOnDispatcher(() =>
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "Differ.App.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var basePath = Path.Combine(tempDir, "base.bin");
                var minePath = Path.Combine(tempDir, "mine.bin");
                var baseBytes = Enumerable.Range(0, 4096).Select(index => (byte)(index % 251)).ToArray();
                var mineBytes = (byte[])baseBytes.Clone();
                mineBytes[64] ^= 0xFF;
                mineBytes[1024] ^= 0xFF;
                mineBytes[3200] ^= 0xFF;
                File.WriteAllBytes(basePath, baseBytes);
                File.WriteAllBytes(minePath, mineBytes);

                using var preferences = new UserPreferencesService(Path.Combine(tempDir, "prefs.json"));
                using var scheduler = new ComparisonLoadScheduler();
                using var workspace = new ComparisonWorkspaceViewModel(
                    new DiffCoordinator([new BinaryDiffAdapter()]),
                    scheduler,
                    new ExternalDiffSessionStore(Path.Combine(tempDir, "sessions")),
                    NullLoggerFactory.Instance,
                    preferences);
                var resources = LoadAppResources();
                using var themes = ThemeTestSupport.CreateService(resources, new FakeSystemThemeMonitor(AppTheme.Light));
                themes.InitializeFromSystem();
                var window = CreateOffscreenWindow(workspace, themes, resources);
                var viewModel = workspace.AddSession(CreateSession(basePath, minePath, "payload.bin"));
                try
                {
                    ShowAndWaitForComparison(viewModel, window);

                    Assert.DoesNotContain(FindVisuals<DiffOverviewView>(window), view => view.IsVisible);
                    var textView = Assert.Single(FindVisuals<TextDiffView>(window), view => view.IsVisible);
                    var rail = Assert.IsType<ComparisonScrollRail>(textView.FindName("VerticalRail"));
                    Assert.True(rail.IsVisible);
                    Assert.True(rail.MarkerCount > 0);
                    AssertPixelRoundedSize(16, rail.TransformToAncestor(window).TransformBounds(new Rect(rail.RenderSize)).Width, rail);

                    var baseGrid = Assert.IsType<DataGrid>(textView.FindName("BaseTextGrid"));
                    var mineGrid = Assert.IsType<DataGrid>(textView.FindName("MineTextGrid"));
                    Assert.DoesNotContain(FindVisuals<ScrollBar>(baseGrid), bar =>
                        bar.Orientation == Orientation.Vertical && bar.IsVisible);
                    Assert.DoesNotContain(FindVisuals<ScrollBar>(mineGrid), bar =>
                        bar.Orientation == Orientation.Vertical && bar.IsVisible);

                    var baseScroll = ComparisonViewportBridge.FindScrollViewer(baseGrid);
                    var mineScroll = ComparisonViewportBridge.FindScrollViewer(mineGrid);
                    Assert.NotNull(baseScroll);
                    Assert.NotNull(mineScroll);
                    Assert.True(mineScroll.ScrollableHeight > 0);
                    Assert.True(rail.BeginViewportDrag(10));
                    rail.DragViewportTo(80);
                    rail.EndViewportDrag();
                    FlushLayout(window);
                    Assert.True(mineScroll.VerticalOffset > 0);
                    Assert.Equal(mineScroll.VerticalOffset, baseScroll.VerticalOffset, precision: 1);

                    preferences.ReadingScale = 1.5;
                    FlushLayout(window);
                    AssertPixelRoundedSize(16, rail.TransformToAncestor(window).TransformBounds(new Rect(rail.RenderSize)).Width, rail);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        });
    }

    private static DiffWindow CreateOffscreenWindow(
        ComparisonWorkspaceViewModel workspace,
        ThemeService themes,
        ResourceDictionary resources)
    {
        var window = new DiffWindow(workspace, themes)
        {
            Width = 1280,
            Height = 760,
            Left = -20_000,
            Top = -20_000,
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowActivated = false,
            ShowInTaskbar = false,
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontSize = 13
        };
        window.Resources.MergedDictionaries.Add(resources);
        return window;
    }

    private static ExternalDiffSession CreateSession(string basePath, string minePath, string fileName) => new()
    {
        SessionId = Guid.NewGuid(),
        BaseSnapshotPath = basePath,
        MineSnapshotPath = minePath,
        Request = new ExternalDiffRequest
        {
            BaseFilePath = basePath,
            MineFilePath = minePath,
            OriginalFileName = fileName,
            BaseDisplayName = fileName + " (BASE)",
            MineDisplayName = fileName + " (WC)",
            BaseRevision = "100"
        }
    };

    private static void WriteWordFixture(string path, bool changed)
    {
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = document.AddMainDocumentPart();
        main.Document = new Word.Document(new Word.Body(Enumerable.Range(1, 90).Select(index =>
            new Word.Paragraph(new Word.Run(new Word.Text(
                changed && index is 5 or 35 or 75
                    ? $"Paragraph {index.ToString(CultureInfo.InvariantCulture)}: updated content for scroll rail verification."
                    : $"Paragraph {index.ToString(CultureInfo.InvariantCulture)}: original baseline content for scroll rail verification."))))));
        main.Document.Save();
    }

    private static ResourceDictionary LoadAppResources()
    {
        var dictionary = new ResourceDictionary();
        dictionary.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Differ.UI;component/Themes/Metrics.xaml", UriKind.Absolute)
        });
        dictionary.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Differ.UI;component/Themes/Light.xaml", UriKind.Absolute)
        });
        dictionary.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Differ.UI;component/Themes/Controls.xaml", UriKind.Absolute)
        });
        dictionary.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Differ.App;component/Themes/Metrics.xaml", UriKind.Absolute)
        });
        dictionary.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Differ.App;component/Themes/Light.xaml", UriKind.Absolute)
        });
        dictionary.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Differ.App;component/Themes/Controls.xaml", UriKind.Absolute)
        });
        return dictionary;
    }

    private static void RunOnDispatcher(Action action)
    {
        // The STA test host runs a work queue, not Application.Run. Install the
        // WPF synchronization context before AddSession starts its async load.
        ThemeTestSupport.RunSta(() =>
        {
            var prior = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                action();
            }
            finally { SynchronizationContext.SetSynchronizationContext(prior); }
        });
    }

    private static void ShowAndWaitForComparison(DiffWindowViewModel tab, Window window)
    {
        var offDispatcher = 0;
        void TrackPublication(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (!window.Dispatcher.CheckAccess()) Interlocked.Exchange(ref offDispatcher, 1);
        }

        tab.PropertyChanged += TrackPublication;
        try
        {
            OffscreenWindowSize.Show(window);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (tab.IsBusy || tab.DifferenceCount == 0)
            {
                Assert.False(tab.HasError, tab.ErrorText);
                Assert.True(DateTime.UtcNow < deadline,
                    $"Timed out: busy={tab.IsBusy}, differences={tab.DifferenceCount}, status={tab.StatusText}");
                FlushLayout(window);
                Thread.Sleep(15);
            }
            FlushLayout(window);
            Assert.False(tab.HasError, tab.ErrorText);
            Assert.Equal(0, Volatile.Read(ref offDispatcher));
        }
        finally { tab.PropertyChanged -= TrackPublication; }
    }

    private static void FlushLayout(Window window)
    {
        window.UpdateLayout();
        var frame = new DispatcherFrame();
        window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        window.UpdateLayout();
    }

    private static IEnumerable<T> FindVisuals<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in FindVisuals<T>(child)) yield return nested;
        }
    }

    private static void AssertPixelRoundedSize(double expected, double actual, Visual visual)
    {
        var dpi = VisualTreeHelper.GetDpi(visual);
        var tolerance = 1 / dpi.DpiScaleX + 0.0001;
        Assert.InRange(actual, expected - tolerance, expected + tolerance);
    }
}

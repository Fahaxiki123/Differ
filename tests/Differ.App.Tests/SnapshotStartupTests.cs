using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Differ.App.Resources;
using Differ.App.Services;
using Differ.Core.Algorithms;
using Differ.Core.External;

namespace Differ.App.Tests;

[Collection("UI performance")]
public sealed class SnapshotStartupTests
{
    [Theory]
    [InlineData(AppTheme.Light, true)]
    [InlineData(AppTheme.Dark, false)]
    public async Task SlowCopyCanBeCanceledOrForwardedAfterProgressCloses(AppTheme theme, bool cancel)
    {
        var folder = Directory.CreateTempSubdirectory("Differ-slow-snapshot-");
        using var release = new ManualResetEventSlim();
        var checks = 0;
        var store = new ExternalDiffSessionStore(Path.Combine(folder.FullName, "sessions"), getAvailableSpace: _ =>
        {
            // Stall the second side after the first snapshot has been written.
            if (Interlocked.Increment(ref checks) == 3 && !release.Wait(TimeSpan.FromSeconds(15)))
                throw new TimeoutException();
            return long.MaxValue;
        });
        var request = new ExternalDiffRequest
        {
            BaseFilePath = Path.Combine(folder.FullName, "base.tmp"),
            MineFilePath = Path.Combine(folder.FullName, "mine.xlsx"),
            OriginalFileName = "销售明细与库存月度汇总表（华东地区）-第二次复核-2026年12月最终修订稿.xlsx"
        };
        Task<ExternalDiffSession?>? pending = null;
        try
        {
            await File.WriteAllTextAsync(request.BaseFilePath, "before");
            await File.WriteAllTextAsync(request.MineFilePath, "after");
            ThemeTestSupport.RunSta(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                var previous = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                SnapshotProgressWindow? window = null;
                var resources = new ResourceDictionary();
                resources.MergedDictionaries.Add(ThemeTestSupport.Load("Themes/Controls.xaml"));
                using var themes = ThemeTestSupport.CreateService(resources, new FakeSystemThemeMonitor(theme));
                themes.InitializeFromSystem();
                try
                {
                    var application = Application.Current;
                    var main = application.MainWindow;
                    Assert.Equal(ShutdownMode.OnExplicitShutdown, application.ShutdownMode);
                    pending = App.PrepareSessionAsync(store, request, name =>
                    {
                        window = new SnapshotProgressWindow(name)
                        {
                            WindowStartupLocation = WindowStartupLocation.Manual,
                            ShowActivated = false,
                            ShowInTaskbar = false,
                            Left = -16000,
                            Top = -16000
                        };
                        window.Resources.MergedDictionaries.Add(resources);
                        return window;
                    });
                    PumpUntil(() => window is { IsLoaded: true } && Volatile.Read(ref checks) >= 3);
                    Assert.NotNull(window);
                    window.UpdateLayout();
                    Assert.Equal(request.OriginalFileName, window.FileName.Text);
                    Assert.True(window.CancelButton.IsVisible && window.CancelButton.IsEnabled);
                    Assert.True(window.CancelButton.ActualWidth >= 80);
                    CaptureIfRequested(window, theme);
                    if (cancel)
                    {
                        var peer = new ButtonAutomationPeer(window.CancelButton);
                        Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke)).Invoke();
                        PumpUntil(() => !window.IsVisible);
                    }
                    release.Set();
                    PumpUntil(() => pending.IsCompleted);
                    Assert.False(window.IsVisible);
                    Assert.False(dispatcher.HasShutdownStarted);
                    Assert.Same(main, application.MainWindow);
                }
                finally
                {
                    release.Set();
                    if (window is { IsVisible: true }) window.Close();
                    SynchronizationContext.SetSynchronizationContext(previous);
                }
            });
            var session = await pending!;
            Assert.Equal("before", await File.ReadAllTextAsync(request.BaseFilePath));
            Assert.Equal("after", await File.ReadAllTextAsync(request.MineFilePath));
            if (cancel)
            {
                Assert.Null(session);
                Assert.Empty(Directory.EnumerateDirectories(store.RootPath));
                return;
            }

            Assert.NotNull(session);
            Assert.Null(session.PreparationError);
            File.Delete(request.BaseFilePath);
            File.Delete(request.MineFilePath);
            using var primary = new ExternalDiffInstanceCoordinator(session.SessionId.ToString("N"));
            using var sender = new ExternalDiffInstanceCoordinator(session.SessionId.ToString("N"));
            primary.StartListening(async (received, token) =>
            {
                Assert.Equal("before", await File.ReadAllTextAsync(received.BaseSnapshotPath, token));
                Assert.Equal("after", await File.ReadAllTextAsync(received.MineSnapshotPath, token));
                Assert.True(store.TryDelete(received));
            });
            Assert.True(await sender.ForwardAsync(session, TimeSpan.FromSeconds(5), CancellationToken.None));
            Assert.Empty(Directory.EnumerateDirectories(store.RootPath));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PropertyRejectedBeforeCopyStillShowsTheSpecificSizeError()
    {
        var folder = Directory.CreateTempSubdirectory("Differ-large-property-");
        try
        {
            var store = new ExternalDiffSessionStore(Path.Combine(folder.FullName, "sessions"));
            var request = new ExternalDiffRequest
            {
                InvocationSource = ExternalDiffRequest.PropertySource,
                BaseFilePath = Path.Combine(folder.FullName, "left"),
                MineFilePath = Path.Combine(folder.FullName, "right")
            };
            using (var file = File.OpenWrite(request.BaseFilePath))
                file.SetLength(DiffPerformanceOptions.MaximumPropertyPairBytes);
            File.WriteAllBytes(request.MineFilePath, [1]);
            var session = await App.PrepareSessionAsync(store, request);
            Assert.NotNull(session);
            Assert.True(session.InputSizeLimitExceeded);
            Assert.False(Directory.Exists(store.RootPath));
            var change = await SvnPropertyReader.ReadAsync(session, CancellationToken.None);
            Assert.Equal(SvnPropertyStrings.PropertyTooLarge, change.Error);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void PumpUntil(Func<bool> finished)
    {
        var watch = Stopwatch.StartNew();
        while (!finished() && watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
        Assert.True(finished());
    }

    private static void CaptureIfRequested(Window window, AppTheme theme)
    {
        var folder = Environment.GetEnvironmentVariable("DIFFER_SNAPSHOT_EVIDENCE");
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        foreach (var dpi in new[] { 96, 120, 144, 192 })
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth * dpi / 96),
                (int)Math.Ceiling(content.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(folder, $"snapshot-{theme}-{dpi}.png"));
            encoder.Save(file);
        }
    }
}

using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Differ.App.Resources;
using Differ.App.Services;
using Differ.App.ViewModels;
using Differ.Core.Abstractions;
using Differ.Core.External;
using Differ.Core.Security;
using Differ.Core.Services;
using Differ.Formats.Binary;
using Differ.Formats.Csv;
using Differ.Formats.Excel;
using Differ.Formats.Rtf;
using Differ.Formats.Text;
using Differ.Formats.Word;
using Differ.Svn;
using Differ.Svn.Abstractions;
using Differ.Svn.Process;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Differ.App;

public partial class App : Application, IDisposable
{
    private static readonly CompositeFormat SessionSnapshotFailedMessageFormat =
        CompositeFormat.Parse(Strings.SessionSnapshotFailedFormat);

    private static readonly Action<ILogger, Exception?> LogForwardFailure =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(3001, nameof(LogForwardFailure)),
            "Could not forward an external comparison to the primary instance");

    private static readonly Action<ILogger, Exception?> LogListenerFailure =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(3002, nameof(LogListenerFailure)),
            "The external comparison listener rejected a request");

    private ServiceProvider? _serviceProvider;
    private ExternalDiffInstanceCoordinator? _instanceCoordinator;
    private ComparisonWorkspaceViewModel? _comparisonWorkspace;
    private bool _isDisposed;
    private readonly ComparisonMetricsListener _comparisonMetrics = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var maintenanceOperation = IntegrationMaintenanceArguments.Parse(e.Args);
        if (maintenanceOperation != IntegrationMaintenanceOperation.None)
        {
            if (AppRuntimeProfile.IsPreview && maintenanceOperation is IntegrationMaintenanceOperation.Install or IntegrationMaintenanceOperation.Restore)
            {
                Shutdown(IntegrationMaintenanceService.Failed);
                return;
            }

            var maintenance = new IntegrationMaintenanceService(
                new SvnClientLocator(),
                new RegistryTortoiseDiffToolConfigurationStore(),
                new JsonTortoiseDiffToolBackupStore(throwOnInvalidBackup: true));
            var executablePath = Environment.ProcessPath
                ?? Path.Combine(AppContext.BaseDirectory, "Differ.App.exe");
            var exitCode = await Task.Run(() =>
                maintenance.Execute(maintenanceOperation, executablePath));
            Shutdown(exitCode);
            return;
        }

        var services = new ServiceCollection();
        services.AddSingleton(Resources);
        services.AddSingleton(Dispatcher);
        services.AddSingleton<ISystemThemeMonitor, WindowsSystemThemeMonitor>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddLogging(builder => builder
            .AddDebug()
            .AddProvider(new DiagnosticLogProvider()));
        services.AddSingleton<ISvnClientLocator, SvnClientLocator>();
        services.AddSingleton<IProcessRunner, SafeProcessRunner>();
        services.AddSingleton<
            ITortoiseDiffToolConfigurationStore,
            RegistryTortoiseDiffToolConfigurationStore>();
        services.AddSingleton<
            ITortoiseDiffToolBackupStore,
            JsonTortoiseDiffToolBackupStore>();
        services.AddSingleton<TortoiseDiffIntegrationService>();
        services.AddSingleton<IFileDiffAdapter, WordDiffAdapter>();
        services.AddSingleton<IFileDiffAdapter, DocDiffAdapter>();
        services.AddSingleton<IFileDiffAdapter, ExcelDiffAdapter>();
        services.AddSingleton<IFileDiffAdapter, XlsDiffAdapter>();
        services.AddSingleton<ITextFileReader, TextFileReader>();
        services.AddSingleton<IFileDiffAdapter, CsvDiffAdapter>();
        services.AddSingleton<IFileDiffAdapter, RtfDiffAdapter>();
        services.AddSingleton<IFileDiffAdapter, TextDiffAdapter>();
        services.AddSingleton<IFileDiffAdapter, BinaryDiffAdapter>();
        services.AddSingleton<DiffCoordinator>();
        services.AddSingleton<ComparisonLoadScheduler>();
        services.AddSingleton<UserPreferencesService>();
        services.AddSingleton<IAppUpdateService, GitHubAppUpdateService>();
        services.AddSingleton(
            new ExternalDiffSessionStore(
                Path.Combine(AppRuntimeProfile.DataRoot, "Sessions")));

        _serviceProvider = services.BuildServiceProvider();
        _serviceProvider.GetRequiredService<IThemeService>().InitializeFromSystem();
        await _serviceProvider.GetRequiredService<UserPreferencesService>().LoadAsync();
        var updateService = _serviceProvider.GetRequiredService<IAppUpdateService>();
        _ = Task.Run(updateService.CleanupStaleDownloads);
        if (ExternalMergeArguments.IsMergeInvocation(e.Args))
        {
            var mergeArguments = ExternalMergeArguments.Parse(e.Args);
            if (mergeArguments.Request is null)
            {
                var error = FormatArgumentError(new ExternalDiffArgumentResult
                {
                    Status = ExternalDiffArgumentStatus.Error,
                    Error = mergeArguments.Error,
                    ErrorArgument = mergeArguments.ErrorArgument
                });
                MessageBox.Show(FileOpenStrings.MergeArgumentError + error, FileOpenStrings.MergeErrorTitle,
                    MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(2);
                return;
            }
            await ShowMergeAsync(mergeArguments.Request);
            return;
        }
        var parsedArguments = ExternalDiffArguments.Parse(e.Args);

        if (parsedArguments.Status == ExternalDiffArgumentStatus.Success
            && parsedArguments.Request is not null)
        {
            await ShowOrForwardDiffAsync(parsedArguments.Request);
            return;
        }

        var startupError = parsedArguments.Status == ExternalDiffArgumentStatus.Error
            ? FormatArgumentError(parsedArguments)
            : null;
        ShowIntegrationWindow(startupError);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Dispose();
        base.OnExit(e);
    }

    private async Task ShowMergeAsync(ExternalMergeRequest request)
    {
        using var cancellation = new CancellationTokenSource();
        var loading = new Window
        {
            Title = FileOpenStrings.MergeErrorTitle,
            Width = 480,
            Height = 140,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new System.Windows.Controls.TextBlock
            {
                Text = MergeStrings.Loading,
                Margin = new Thickness(20),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        loading.SetResourceReference(Window.BackgroundProperty, "PanelBrush");
        loading.SetResourceReference(Window.ForegroundProperty, "InkBrush");
        var handingOff = false;
        loading.Closed += (_, _) => { if (!handingOff) cancellation.Cancel(); };
        MainWindow = loading;
        loading.Show();
        try
        {
            if (!string.IsNullOrWhiteSpace(request.OriginalFileName)) TextMergeSession.ValidateFileType(request.OriginalFileName);
            // Merge owns its process until completion; do not use the diff IPC's early exit.
            var session = await Task.Run(() => TextMergeSession.OpenAsync(request.BaseFilePath,
                request.MineFilePath, request.TheirsFilePath, request.MergedFilePath, cancellation.Token), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            var viewModel = new TextMergeViewModel(session, request.MineDisplayName, request.BaseDisplayName,
                request.TheirsDisplayName, request.MergedDisplayName);
            var window = new MergeWindow(viewModel, _serviceProvider!.GetRequiredService<IThemeService>(),
                _serviceProvider!.GetRequiredService<UserPreferencesService>());
            MainWindow = window;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.Closed += (_, _) => Shutdown(window.CompletionSucceeded ? 0 : 1);
            window.Show();
            handingOff = true;
            loading.Close();
            window.Activate();
        }
        catch (OperationCanceledException) { Shutdown(1); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            handingOff = true;
            loading.Close();
            MessageBox.Show(FileOpenStrings.MergeLaunchFailed + exception.Message, FileOpenStrings.MergeErrorTitle,
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(2);
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        if (_instanceCoordinator is not null)
        {
            _instanceCoordinator.ListenerError -= OnListenerError;
            _instanceCoordinator.Dispose();
        }

        _propertyTimer?.Stop();
        _comparisonWorkspace?.Dispose();
        _comparisonMetrics.Dispose();
        _serviceProvider?.Dispose();
        PerformanceLog.Flush(TimeSpan.FromSeconds(1));
        GC.SuppressFinalize(this);
    }

    private async Task ShowOrForwardDiffAsync(ExternalDiffRequest request)
    {
        var provider = _serviceProvider
            ?? throw new InvalidOperationException("Application services are unavailable.");
        var sessionStore = provider.GetRequiredService<ExternalDiffSessionStore>();
        var logger = provider.GetRequiredService<ILogger<App>>();
        var (launcher, started) = SvnPropertyInbox.GetInvocation(request);
        using var preparing = request.InvocationSource == "tortoisesvn"
            ? SvnPropertyInbox.BeginContent(launcher) : null;
        var prepared = await PrepareSessionAsync(sessionStore, request);
        if (prepared is null)
        {
            Shutdown();
            return;
        }

        var session = prepared with
        {
            LauncherProcessId = launcher,
            InvokedUtc = started
        };
        var instanceKey = AppRuntimeProfile.CreateDiffInstanceKey();
        var coordinator = new ExternalDiffInstanceCoordinator(instanceKey);

        if (!coordinator.IsPrimary)
        {
            var forwarded = false;
            try
            {
                forwarded = await coordinator.ForwardAsync(
                    session,
                    TimeSpan.FromSeconds(10),
                    CancellationToken.None);
            }
            catch (Exception exception) when (
                exception is IOException
                or UnauthorizedAccessException
                or InvalidDataException
                or InvalidOperationException)
            {
                LogForwardFailure(logger, exception);
            }

            coordinator.Dispose();
            if (forwarded)
            {
                Shutdown();
                return;
            }

            coordinator = new ExternalDiffInstanceCoordinator(instanceKey);
            if (!coordinator.IsPrimary)
            {
                coordinator.Dispose();
                // The primary may have accepted the request before the ACK timed out.
                // Leave uncertain snapshots for the owner or the expiry cleanup.
                ShowIntegrationWindow(Strings.InstanceForwardFailed);
                return;
            }
        }

        await StartPrimaryDiffWindowAsync(provider, coordinator, session);
    }

    private async Task StartPrimaryDiffWindowAsync(
        ServiceProvider provider,
        ExternalDiffInstanceCoordinator coordinator,
        ExternalDiffSession firstSession)
    {
        var sessionStore = provider.GetRequiredService<ExternalDiffSessionStore>();
        try
        {
            sessionStore.CleanupExpired(TimeSpan.FromDays(1));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            LogListenerFailure(
                provider.GetRequiredService<ILogger<App>>(),
                exception);
        }

        _instanceCoordinator = coordinator;
        _instanceCoordinator.ListenerError += OnListenerError;
        _instanceCoordinator.StartListening(ReceiveForwardedSessionAsync);
        await ReceiveSessionAsync(firstSession, CancellationToken.None);
    }

    private Task ReceiveForwardedSessionAsync(
        ExternalDiffSession session,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Dispatcher.InvokeAsync(
                () => ReceiveSessionAsync(session, cancellationToken),
                DispatcherPriority.Normal,
                cancellationToken)
            .Task.Unwrap();
    }

    private void OnListenerError(object? sender, Exception exception)
    {
        if (_serviceProvider is not null)
        {
            LogListenerFailure(
                _serviceProvider.GetRequiredService<ILogger<App>>(),
                exception);
        }
    }

    internal static async Task<ExternalDiffSession?> PrepareSessionAsync(
        ExternalDiffSessionStore sessionStore,
        ExternalDiffRequest request,
        Func<string, SnapshotProgressWindow>? createProgressWindow = null)
    {
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        SnapshotProgressWindow? progress = null;
        void OnClosed(object? sender, EventArgs args) => cancellation.Cancel();

        try
        {
            // Opening inputs and querying disk space can block before the
            // first asynchronous read. Keep that work off the dispatcher too.
            var copy = Task.Run(() => sessionStore.CreateAsync(request, token), token);
            await Task.WhenAny(copy, Task.Delay(TimeSpan.FromMilliseconds(800)));
            if (!copy.IsCompleted)
            {
                var name = Path.GetFileName(request.FileTypePath);
                progress = createProgressWindow?.Invoke(name) ?? new SnapshotProgressWindow(name);
                progress.Closed += OnClosed;
                progress.Show();
            }

            var session = await copy;
            if (!token.IsCancellationRequested) return session;

            // The user may close the progress window after the last write
            // but before the continuation runs. No other process owns it yet.
            sessionStore.TryDelete(session);
            return null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            if (token.IsCancellationRequested) return null;
            return ExternalDiffSession.CreateFailed(
                request,
                string.Format(
                    CultureInfo.CurrentCulture,
                    SessionSnapshotFailedMessageFormat,
                    exception.Message)) with
            {
                InputSizeLimitExceeded = exception is ComparisonResourceLimitException
            };
        }
        finally
        {
            if (progress is not null)
            {
                progress.Closed -= OnClosed;
                if (progress.IsVisible) progress.Close();
            }
        }
    }

    private void ShowIntegrationWindow(string? startupError)
    {
        var provider = _serviceProvider
            ?? throw new InvalidOperationException("Application services are unavailable.");
        var viewModel = new IntegrationWindowViewModel(
            provider.GetRequiredService<ISvnClientLocator>(),
            provider.GetRequiredService<IProcessRunner>(),
            provider.GetRequiredService<TortoiseDiffIntegrationService>(),
            startupError);
        var window = new MainWindow(
            viewModel,
            provider.GetRequiredService<IThemeService>(),
            provider.GetRequiredService<IAppUpdateService>());
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        window.Show();
        _ = window.InitializeAsync();
    }

    private static string FormatArgumentError(ExternalDiffArgumentResult result)
    {
        return result.Error switch
        {
            ExternalDiffArgumentError.UnknownOption => FormatWithArgument(
                Strings.ArgumentErrorUnknownOptionFormat,
                result.ErrorArgument),
            ExternalDiffArgumentError.MissingOptionValue => FormatWithArgument(
                Strings.ArgumentErrorMissingValueFormat,
                result.ErrorArgument),
            ExternalDiffArgumentError.DuplicateOption => FormatWithArgument(
                Strings.ArgumentErrorDuplicateFormat,
                result.ErrorArgument),
            ExternalDiffArgumentError.MissingRequiredOption => FormatWithArgument(
                Strings.ArgumentErrorMissingRequiredFormat,
                result.ErrorArgument),
            ExternalDiffArgumentError.InvalidPositionalCount =>
                Strings.ArgumentErrorPositionalCount,
            ExternalDiffArgumentError.MixedArgumentStyles =>
                Strings.ArgumentErrorMixedStyles,
            _ => Strings.ArgumentErrorPositionalCount
        };
    }

    private static string FormatWithArgument(string format, string? argument)
    {
        return string.Format(
            CultureInfo.CurrentCulture,
            format,
            argument ?? string.Empty);
    }
}

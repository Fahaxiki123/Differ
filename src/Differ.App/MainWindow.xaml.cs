using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Differ.App.Resources;
using Differ.App.Services;
using Differ.App.ViewModels;
using Differ.Core.External;

namespace Differ.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "WPF owns the window lifetime; Closed deterministically cancels and disposes the background update CancellationTokenSource.")]
public partial class MainWindow : Window
{
    private static readonly CompositeFormat VersionStatusFormat = CompositeFormat.Parse(UpdateStrings.MainWindowVersionFormat);
    private static readonly CompositeFormat UpdateBadgeFormat = CompositeFormat.Parse(UpdateStrings.MainWindowUpdateBadgeFormat);
    private readonly IThemeService _themeService;
    private readonly IAppUpdateService? _updateService;
    private readonly CancellationTokenSource _updateCheckCts = new();
    private AppReleaseInfo? _availableUpdate;

    public MainWindow(
        IntegrationWindowViewModel viewModel,
        IThemeService themeService,
        IAppUpdateService? updateService = null)
    {
        _themeService = themeService;
        _updateService = updateService;
        InitializeComponent();
        DataContext = viewModel;
        ViewModel = viewModel;
        MergeCommandBox.Text = Differ.Svn.TortoiseMergeCommand.Create(Environment.ProcessPath
            ?? Path.Combine(AppContext.BaseDirectory, "Differ.App.exe"));
        if (_updateService is not null)
        {
            VersionStatusText.Text = string.Format(
                CultureInfo.CurrentCulture,
                VersionStatusFormat,
                _updateService.CurrentVersion);
            Loaded += OnLoadedScheduleUpdateCheck;
        }
        else
        {
            CheckUpdatesButton.Visibility = Visibility.Collapsed;
        }
        Closed += (_, _) =>
        {
            try { _updateCheckCts.Cancel(); }
            catch (ObjectDisposedException) { }
            _updateCheckCts.Dispose();
        };
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private IntegrationWindowViewModel ViewModel { get; }

    public Task InitializeAsync()
    {
        return ViewModel.InitializeAsync();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F9)
        {
            e.Handled = true;
            _themeService.Toggle();
        }
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _themeService.Toggle();
    }

    private void OpenCompare_Click(object sender, RoutedEventArgs e) => OpenLocalFiles(false);
    private void OpenMerge_Click(object sender, RoutedEventArgs e) => OpenLocalFiles(true);

    private void CheckUpdates_Click(object sender, RoutedEventArgs e) => OpenUpdateDialog(initialRelease: null);

    private void OpenAvailableUpdate_Click(object sender, RoutedEventArgs e) => OpenUpdateDialog(initialRelease: _availableUpdate);

    private void OnLoadedScheduleUpdateCheck(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoadedScheduleUpdateCheck;
        _ = RunBackgroundUpdateCheckAsync(_updateCheckCts.Token);
    }

    private async Task RunBackgroundUpdateCheckAsync(CancellationToken cancellationToken)
    {
        if (_updateService is null || !_updateService.ShouldCheckAutomatically(DateTimeOffset.UtcNow))
        {
            return;
        }

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1.5), cancellationToken);
            var result = await _updateService.CheckForUpdatesAsync(isAutomatic: true, cancellationToken);
            if (cancellationToken.IsCancellationRequested
                || result.Status != UpdateCheckStatus.UpdateAvailable
                || result.Release is not { } release
                || _updateService.IsVersionSkipped(release.Version))
            {
                return;
            }

            _availableUpdate = release;
            AvailableUpdateBadge.Content = string.Format(
                CultureInfo.CurrentCulture,
                UpdateBadgeFormat,
                release.Version);
            AvailableUpdateBadge.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Background update check skipped: " + exception.Message);
        }
    }

    private void OpenUpdateDialog(AppReleaseInfo? initialRelease)
    {
        if (_updateService is null) return;
        UpdateDialog? dialog = null;
        var viewModel = new UpdateDialogViewModel(
            _updateService,
            initialRelease: initialRelease,
            requestShutdown: () =>
            {
                dialog?.Close();
                Close();
            },
            relaunchAfterInstall: true);
        viewModel.VersionSkipped += _ => AvailableUpdateBadge.Visibility = Visibility.Collapsed;
        dialog = new UpdateDialog(viewModel) { Owner = this };
        dialog.ShowDialog();
    }

    private void OpenLocalFiles(bool merge)
    {
        var picker = new OpenFilesWindow(merge) { Owner = this };
        if (picker.ShowDialog() != true) return;
        var paths = picker.Paths;
        var start = new ProcessStartInfo(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Differ.App.exe"))
        {
            UseShellExecute = false
        };
        if (merge) start.ArgumentList.Add("--merge");
        var options = merge ? new[] { "--base", "--mine", "--theirs", "--merged" } : ["--base", "--mine"];
        for (var i = 0; i < options.Length; i++)
        {
            start.ArgumentList.Add(options[i]);
            start.ArgumentList.Add(paths[i]);
        }
        if (!merge)
        {
            start.ArgumentList.Add("--source");
            start.ArgumentList.Add(ExternalDiffRequest.LocalFileSource);
        }
        try { using var process = Process.Start(start); }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(this, FileOpenStrings.LaunchFailed + exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

using System.Globalization;
using System.Resources;
using System.Runtime.CompilerServices;

namespace Differ.App.Resources;

public static class UpdateStrings
{
    private static readonly ResourceManager Manager = new("Differ.App.Resources.UpdateStrings", typeof(UpdateStrings).Assembly);

    public static string CheckForUpdatesMenu => Get();
    public static string CheckForUpdatesButton => Get();
    public static string DialogTitle => Get();
    public static string CurrentVersionFormat => Get();
    public static string LatestVersionFormat => Get();
    public static string PublishedAtFormat => Get();
    public static string InstallerSizeFormat => Get();
    public static string ReleaseNotesLabel => Get();
    public static string ReleaseNotesEmpty => Get();
    public static string StatusChecking => Get();
    public static string StatusUpToDate => Get();
    public static string StatusUpdateAvailableFormat => Get();
    public static string StatusNoInstallerAsset => Get();
    public static string StatusNoChecksum => Get();
    public static string StatusDownloadingFormat => Get();
    public static string StatusDownloadingUnknownFormat => Get();
    public static string StatusVerifying => Get();
    public static string StatusLaunchingInstaller => Get();
    public static string StatusInteractiveInstaller => Get();
    public static string StatusCanceled => Get();
    public static string StatusSkippedFormat => Get();
    public static string AutoCheckLabel => Get();
    public static string DownloadAndUpdate => Get();
    public static string InstallDownloaded => Get();
    public static string CancelDownload => Get();
    public static string Recheck => Get();
    public static string OpenReleasePage => Get();
    public static string SkipVersion => Get();
    public static string Close => Get();
    public static string BannerUpdateAvailableFormat => Get();
    public static string BannerUpdateNow => Get();
    public static string BannerDismiss => Get();
    public static string MainWindowVersionFormat => Get();
    public static string MainWindowUpdateBadgeFormat => Get();
    public static string ErrorNetwork => Get();
    public static string ErrorRateLimited => Get();
    public static string ErrorNoRelease => Get();
    public static string ErrorInvalidMetadata => Get();
    public static string ErrorDownloadFailed => Get();
    public static string ErrorCachedInstallerInvalid => Get();
    public static string ErrorInstallerNotStarted => Get();
    public static string ErrorHashMismatch => Get();
    public static string ErrorUnsafeHost => Get();
    public static string ErrorLaunchFailedFormat => Get();
    public static string UnsavedChangesAborted => Get();

    private static string Get([CallerMemberName] string name = "") => Manager.GetString(name, CultureInfo.CurrentCulture) ?? name;
}

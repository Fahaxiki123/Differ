using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Differ.App.Resources;
using Differ.App.Services;
using Differ.App.ViewModels;

namespace Differ.App.Tests;

public sealed class AppUpdateServiceTests
{
    [Fact]
    public void ParseReleaseJsonExtractsStableVersionPreferredAssetAndDigest()
    {
        var hash = new string('a', 64);
        var json = $$"""
        {
          "tag_name": "v0.22.1",
          "name": "Differ 0.22.1",
          "draft": false,
          "prerelease": false,
          "published_at": "2026-12-08T10:00:00Z",
          "html_url": "https://github.com/Fahaxiki123/Differ/releases/tag/v0.22.1",
          "body": "- 修复问题 A\n- 优化功能 B",
          "assets": [
            {
              "name": "Differ-Setup.exe",
              "size": 100,
              "browser_download_url": "https://github.com/Fahaxiki123/Differ/releases/download/v0.22.1/Differ-Setup.exe"
            },
            {
              "name": "Differ-0.22.1-win-x64-Setup.exe",
              "size": 256,
              "digest": "sha256:{{hash}}",
              "browser_download_url": "https://github.com/Fahaxiki123/Differ/releases/download/v0.22.1/Differ-0.22.1-win-x64-Setup.exe"
            },
            {
              "name": "Differ-0.22.1-win-x64-Setup.exe.sha256",
              "size": 96,
              "browser_download_url": "https://github.com/Fahaxiki123/Differ/releases/download/v0.22.1/Differ-0.22.1-win-x64-Setup.exe.sha256"
            }
          ]
        }
        """;

        var info = GitHubAppUpdateService.ParseReleaseJson(json);

        Assert.NotNull(info);
        Assert.Equal("0.22.1", info.Version);
        Assert.Equal("Differ-0.22.1-win-x64-Setup.exe", info.InstallerName);
        Assert.Equal(256, info.InstallerSizeBytes);
        Assert.Equal(hash.ToUpperInvariant(), info.ExpectedSha256);
        Assert.NotNull(info.ChecksumDownloadUrl);
        Assert.True(info.CanAutoInstall);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ParseReleaseJsonRejectsDraftAndPrerelease(bool draft, bool prerelease)
    {
        var json = $$"""
        {
          "tag_name": "v0.22.1",
          "draft": {{(draft ? "true" : "false")}},
          "prerelease": {{(prerelease ? "true" : "false")}},
          "assets": []
        }
        """;

        Assert.Null(GitHubAppUpdateService.ParseReleaseJson(json));
    }

    [Fact]
    public async Task CheckForUpdatesFallsBackToWebLatestRedirectAndManifestWhenApiIsRateLimitedAsync()
    {
        using var fixture = new UpdateTestFixture();
        var hash = new string('c', 64);
        var handler = new StubHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == GitHubAppUpdateService.LatestReleaseApiUrl)
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            if (url == GitHubAppUpdateService.ReleasesHomeUrl + "/latest")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/Fahaxiki123/Differ/releases/tag/v0.22.1");
                return redirect;
            }

            if (url.EndsWith("/release-manifest.json", StringComparison.Ordinal))
            {
                return JsonResponse($$"""
                {
                  "repository": "Fahaxiki123/Differ",
                  "tag": "v0.22.1",
                  "version": "0.22.1",
                  "channel": "Stable",
                  "createdUtc": "2026-12-08T10:00:00Z",
                  "installer": {
                    "fileName": "Differ-0.22.1-win-x64-Setup.exe",
                    "sha256": "{{hash}}",
                    "fileVersion": "0.22.1.0"
                  }
                }
                """);
            }

            if (url.EndsWith("/RELEASE-NOTES.txt", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("Fallback release notes for 0.22.1")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var service = fixture.CreateService(currentVersion: "0.22.0", handler: handler);
        var result = await service.CheckForUpdatesAsync();

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.NotNull(result.Release);
        Assert.Equal("0.22.1", result.Release.Version);
        Assert.Equal("Differ-0.22.1-win-x64-Setup.exe", result.Release.InstallerName);
        Assert.Equal(hash.ToUpperInvariant(), result.Release.ExpectedSha256);
        Assert.Equal("Fallback release notes for 0.22.1", result.Release.ReleaseNotes);
        Assert.True(result.Release.CanAutoInstall);
    }

    [Fact]
    public async Task CheckForUpdatesRespects24HourAutoCheckThrottleAndSkippedVersionAsync()
    {
        using var fixture = new UpdateTestFixture();
        await fixture.Preferences.LoadAsync();
        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

        var service = fixture.CreateService(currentVersion: "0.22.0", handler: new StubHandler(_ =>
            JsonResponse("""{"tag_name":"v0.22.0","draft":false,"prerelease":false,"assets":[]}""")));

        Assert.True(service.ShouldCheckAutomatically(now));
        var result = await service.CheckForUpdatesAsync(isAutomatic: true);
        Assert.Equal(UpdateCheckStatus.UpToDate, result.Status);
        Assert.False(service.ShouldCheckAutomatically(DateTimeOffset.UtcNow.AddHours(2)));
        Assert.True(service.ShouldCheckAutomatically(DateTimeOffset.UtcNow.AddHours(25)));

        await service.SetAutoCheckEnabledAsync(false);
        Assert.False(service.ShouldCheckAutomatically(DateTimeOffset.UtcNow.AddDays(10)));

        await service.SetSkippedVersionAsync("0.22.1");
        Assert.True(service.IsVersionSkipped("v0.22.1"));
        Assert.False(service.IsVersionSkipped("0.22.2"));

        using var reloaded = new UserPreferencesService(fixture.PreferencesPath);
        await reloaded.LoadAsync();
        Assert.False(reloaded.AutoCheckForUpdates);
        Assert.Equal("0.22.1", reloaded.SkippedUpdateVersion);
        Assert.NotNull(reloaded.LastUpdateCheckUtc);
    }

    [Fact]
    public async Task DownloadAndVerifyFollowsTrustedRedirectVerifiesSha256AndCachesPackageAsync()
    {
        using var fixture = new UpdateTestFixture();
        var payload = Encoding.UTF8.GetBytes("differ-installer-payload-bytes-0.22.1");
        var expectedHash = Convert.ToHexString(SHA256.HashData(payload));
        var downloadHits = 0;

        var handler = new StubHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == "https://github.com/Fahaxiki123/Differ/releases/download/v0.22.1/Differ-0.22.1-win-x64-Setup.exe")
            {
                downloadHits++;
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://release-assets.githubusercontent.com/files/Differ-0.22.1-win-x64-Setup.exe");
                return redirect;
            }

            if (url == "https://release-assets.githubusercontent.com/files/Differ-0.22.1-win-x64-Setup.exe")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                };
            }

            if (url.EndsWith(".sha256", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{expectedHash}  Differ-0.22.1-win-x64-Setup.exe\n")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var service = fixture.CreateService(currentVersion: "0.22.0", handler: handler);
        var release = new AppReleaseInfo(
            Version: "0.22.1",
            TagName: "v0.22.1",
            Title: "Differ 0.22.1",
            ReleaseNotes: "Notes",
            HtmlUrl: "https://github.com/Fahaxiki123/Differ/releases/tag/v0.22.1",
            PublishedAtUtc: DateTimeOffset.UtcNow,
            InstallerName: "Differ-0.22.1-win-x64-Setup.exe",
            InstallerDownloadUrl: "https://github.com/Fahaxiki123/Differ/releases/download/v0.22.1/Differ-0.22.1-win-x64-Setup.exe",
            InstallerSizeBytes: payload.Length,
            ExpectedSha256: expectedHash,
            ChecksumDownloadUrl: "https://github.com/Fahaxiki123/Differ/releases/download/v0.22.1/Differ-0.22.1-win-x64-Setup.exe.sha256");

        var first = await service.DownloadAndVerifyAsync(release);
        Assert.Equal("0.22.1", first.Version);
        Assert.Equal(expectedHash, first.Sha256);
        Assert.True(File.Exists(first.InstallerPath));
        Assert.Equal(1, downloadHits);

        // Second call reuses the verified file on disk without downloading again.
        var second = await service.DownloadAndVerifyAsync(release);
        Assert.Equal(first.InstallerPath, second.InstallerPath);
        Assert.Equal(1, downloadHits);
    }

    [Fact]
    public async Task DownloadAndVerifyDeletesTempFileWhenHashMismatchesOrRedirectIsUntrustedAsync()
    {
        using var fixture = new UpdateTestFixture();
        var payload = Encoding.UTF8.GetBytes("corrupted-bytes");
        var wrongHash = new string('0', 64);

        var mismatchHandler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload)
        });
        using var mismatchService = fixture.CreateService(currentVersion: "0.22.0", handler: mismatchHandler);
        var mismatchRelease = new AppReleaseInfo(
            "0.22.1", "v0.22.1", "Differ 0.22.1", "", "https://github.com/Fahaxiki123/Differ/releases/tag/v0.22.1",
            null, "Differ-0.22.1-win-x64-Setup.exe",
            "https://github.com/Fahaxiki123/Differ/releases/download/v0.22.1/Differ-0.22.1-win-x64-Setup.exe",
            payload.Length, wrongHash, null);

        var error = await Assert.ThrowsAsync<UpdateVerificationException>(() =>
            mismatchService.DownloadAndVerifyAsync(mismatchRelease));
        Assert.Equal(UpdateStrings.ErrorHashMismatch, error.Message);
        Assert.Empty(Directory.GetFiles(Path.Combine(fixture.UpdatesRoot, "0.22.1")));

        var untrustedRedirectHandler = new StubHandler(_ =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://untrusted.example.invalid/Differ-Setup.exe");
            return redirect;
        });
        using var redirectService = fixture.CreateService(currentVersion: "0.22.0", handler: untrustedRedirectHandler);
        var redirectError = await Assert.ThrowsAsync<UpdateVerificationException>(() =>
            redirectService.DownloadAndVerifyAsync(mismatchRelease));
        Assert.Equal(UpdateStrings.ErrorUnsafeHost, redirectError.Message);
    }

    [Fact]
    public void CleanupStaleDownloadsRemovesCurrentAndOlderVersionsOnly()
    {
        using var fixture = new UpdateTestFixture();
        var oldDir = Path.Combine(fixture.UpdatesRoot, "0.21.25");
        var currentDir = Path.Combine(fixture.UpdatesRoot, "0.22.0");
        var newerDir = Path.Combine(fixture.UpdatesRoot, "0.22.1");
        Directory.CreateDirectory(oldDir);
        Directory.CreateDirectory(currentDir);
        Directory.CreateDirectory(newerDir);
        File.WriteAllText(Path.Combine(oldDir, "Differ-Setup.exe"), "old");
        File.WriteAllText(Path.Combine(currentDir, "Differ-Setup.exe"), "cur");
        File.WriteAllText(Path.Combine(newerDir, "Differ-Setup.exe"), "new");

        using var service = fixture.CreateService(currentVersion: "0.22.0", handler: new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        service.CleanupStaleDownloads();

        Assert.False(Directory.Exists(oldDir));
        Assert.False(Directory.Exists(currentDir));
        Assert.True(Directory.Exists(newerDir));
    }

    [Fact]
    public void InstalledCopyDetectionMatchesNormalizedInstallLocation()
    {
        using var fixture = new UpdateTestFixture();
        var installDir = Path.Combine(fixture.Root, "Programs", "Differ");
        using var matching = fixture.CreateService("0.22.0", new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)),
            installedLocation: installDir + Path.DirectorySeparatorChar, currentBaseDirectory: installDir);
        using var different = fixture.CreateService("0.22.0", new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)),
            installedLocation: installDir, currentBaseDirectory: Path.Combine(fixture.Root, "DevBuild"));

        Assert.True(matching.IsCurrentProcessInstalledCopy());
        Assert.False(different.IsCurrentProcessInstalledCopy());
    }

    [Fact]
    public async Task DialogViewModelDownloadsVerifiesHandlesUnsavedAbortAndLaunchesWithoutRedownloadAsync()
    {
        using var fixture = new UpdateTestFixture();
        var fakeInstallerPath = Path.Combine(fixture.Root, "Differ-0.22.1-win-x64-Setup.exe");
        await File.WriteAllTextAsync(fakeInstallerPath, "verified");
        var release = new AppReleaseInfo(
            "0.22.1", "v0.22.1", "Differ 0.22.1", "更新说明",
            "https://github.com/Fahaxiki123/Differ/releases/tag/v0.22.1",
            DateTimeOffset.UtcNow, "Differ-0.22.1-win-x64-Setup.exe",
            "https://github.com/Fahaxiki123/Differ/releases/download/v0.22.1/Differ-0.22.1-win-x64-Setup.exe",
            1024, new string('b', 64), null);
        var fakeService = new FakeUpdateService(release, fakeInstallerPath);
        var allowInstall = false;
        var shutdownRequested = false;

        using var vm = new UpdateDialogViewModel(
            fakeService,
            confirmBeforeInstallAsync: () => Task.FromResult(allowInstall),
            requestShutdown: () => shutdownRequested = true,
            relaunchAfterInstall: true);

        await vm.InitializeAsync();
        Assert.True(vm.HasUpdateAvailable);
        Assert.True(vm.CanDownloadAndInstall);

        // First click downloads and verifies, then aborts cleanly due to unsaved edits.
        await vm.PrimaryActionCommand.ExecuteAsync(null);
        Assert.Equal(1, fakeService.DownloadCalls);
        Assert.Equal(0, fakeService.LaunchCalls);
        Assert.False(shutdownRequested);
        Assert.Equal(UpdateStrings.UnsavedChangesAborted, vm.StatusText);
        Assert.Equal(UpdateStrings.InstallDownloaded, vm.PrimaryActionText);

        // Second click reuses verified package without downloading again, launches, and shuts down.
        allowInstall = true;
        await vm.PrimaryActionCommand.ExecuteAsync(null);
        Assert.Equal(1, fakeService.DownloadCalls);
        Assert.Equal(1, fakeService.LaunchCalls);
        Assert.True(shutdownRequested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LaunchRechecksBytesAndRetainsReadHandleUntilHandoffAsync(bool installed)
    {
        using var fixture = new UpdateTestFixture();
        var folder = Directory.CreateDirectory(Path.Combine(fixture.UpdatesRoot, "0.23.1")).FullName;
        var path = Path.Combine(folder, "Differ-Setup.exe");
        var payload = Encoding.UTF8.GetBytes("local test data");
        var package = new VerifiedUpdatePackage("0.23.1", path, Convert.ToHexString(SHA256.HashData(payload)));
        var launches = 0;
        using var handler = new StubHandler(_ => throw new InvalidOperationException("Unexpected network call"));
        using var service = new GitHubAppUpdateService(
            fixture.Preferences, handler, "0.23.0", fixture.UpdatesRoot, () => installed ? fixture.Root : null, fixture.Root)
        {
            StartInstaller = info =>
            {
                launches++;
                Assert.Equal(path, info.FileName);
                Assert.Equal(folder, info.WorkingDirectory);
                Assert.Equal(!installed, info.UseShellExecute);
                if (installed)
                {
                    Assert.Equal(["/S", $"/WAITPID={Environment.ProcessId}", "/RELAUNCH=1"], info.ArgumentList);
                }
                else
                {
                    Assert.Empty(info.ArgumentList);
                }

                Assert.Throws<IOException>(() =>
                {
                    using var writer = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                });
                return true;
            }
        };

        Assert.False((await service.LaunchInstallerAsync(package, true)).Launched);
        await File.WriteAllBytesAsync(path, new byte[payload.Length]);
        var corrupt = await service.LaunchInstallerAsync(package, true);
        Assert.False(corrupt.Launched);
        Assert.Equal(UpdateStrings.ErrorCachedInstallerInvalid, corrupt.ErrorMessage);
        await File.WriteAllBytesAsync(path, payload);
        Assert.False((await service.LaunchInstallerAsync(package with { Version = "0.23.2" }, true)).Launched);
        Assert.False((await service.LaunchInstallerAsync(package with { Sha256 = "" }, true)).Launched);
        using (var writer = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            Assert.False((await service.LaunchInstallerAsync(package, true)).Launched);
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.LaunchInstallerAsync(package, true, new CancellationToken(canceled: true)));
        Assert.Equal(0, launches);

        var result = await service.LaunchInstallerAsync(package, true);
        Assert.True(result.Launched);
        Assert.Equal(installed, result.IsSilentInPlaceUpgrade);
        Assert.Equal(1, launches);
        using var released = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task CanceledInstallRevalidatesCachedPackageAndCanRecoverAfterItChangesAsync()
    {
        using var fixture = new UpdateTestFixture();
        var payload = Encoding.UTF8.GetBytes("offline fixture");
        var release = new AppReleaseInfo("0.23.1", "v0.23.1", "Differ", "", "https://github.com/", null,
            "Differ-Setup.exe", "https://github.com/Differ-Setup.exe", payload.Length,
            Convert.ToHexString(SHA256.HashData(payload)), null);
        var downloads = 0;
        var launches = 0;
        var allow = false;
        var shutdown = false;
        using var handler = new StubHandler(_ =>
        {
            downloads++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
        });
        using var service = new GitHubAppUpdateService(
            fixture.Preferences, handler, "0.23.0", fixture.UpdatesRoot, () => fixture.Root, fixture.Root)
        {
            StartInstaller = _ => { launches++; return true; }
        };
        using var vm = new UpdateDialogViewModel(service, release, () => Task.FromResult(allow), () => shutdown = true);
        await vm.PrimaryActionCommand.ExecuteAsync(null);
        Assert.Equal(UpdateStrings.InstallDownloaded, vm.PrimaryActionText);
        var path = Path.Combine(fixture.UpdatesRoot, release.Version, release.InstallerName!);
        await File.WriteAllBytesAsync(path, new byte[payload.Length]);
        allow = true;
        await vm.PrimaryActionCommand.ExecuteAsync(null);
        Assert.True(vm.IsError);
        Assert.Equal(UpdateStrings.ErrorCachedInstallerInvalid, vm.StatusText);
        Assert.Equal(UpdateStrings.DownloadAndUpdate, vm.PrimaryActionText);
        Assert.Equal(1, downloads);
        Assert.Equal(0, launches);
        Assert.False(shutdown);

        await vm.PrimaryActionCommand.ExecuteAsync(null);
        Assert.Equal(2, downloads);
        Assert.Equal(1, launches);
        Assert.True(shutdown);
        Assert.False(vm.IsError);
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class UpdateTestFixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "Differ.App.Tests", "Updates-" + Guid.NewGuid().ToString("N"));
        public string PreferencesPath => Path.Combine(Root, "Preferences.json");
        public string UpdatesRoot => Path.Combine(Root, "Updates");
        public UserPreferencesService Preferences { get; }

        public UpdateTestFixture()
        {
            Directory.CreateDirectory(Root);
            Preferences = new UserPreferencesService(PreferencesPath);
        }

        public GitHubAppUpdateService CreateService(
            string currentVersion,
            HttpMessageHandler handler,
            string? installedLocation = null,
            string? currentBaseDirectory = null) =>
            new(Preferences, handler, currentVersion, UpdatesRoot, () => installedLocation, currentBaseDirectory ?? Root);

        public void Dispose()
        {
            Preferences.Dispose();
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class FakeUpdateService(AppReleaseInfo release, string installerPath) : IAppUpdateService
    {
        public int DownloadCalls { get; private set; }
        public int LaunchCalls { get; private set; }
        public string CurrentVersion => "0.22.0";
        public string ReleasePageUrl => release.HtmlUrl;
        public bool AutoCheckEnabled { get; private set; } = true;
        public bool ShouldCheckAutomatically(DateTimeOffset nowUtc) => true;
        public Task SetAutoCheckEnabledAsync(bool enabled, CancellationToken cancellationToken = default) { AutoCheckEnabled = enabled; return Task.CompletedTask; }
        public Task SetSkippedVersionAsync(string? version, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool IsVersionSkipped(string version) => false;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(bool isAutomatic = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, CurrentVersion, release));
        public Task<VerifiedUpdatePackage> DownloadAndVerifyAsync(AppReleaseInfo info, IProgress<UpdateDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            DownloadCalls++;
            progress?.Report(new UpdateDownloadProgress(512, 1024));
            progress?.Report(new UpdateDownloadProgress(1024, 1024, IsVerifying: true));
            return Task.FromResult(new VerifiedUpdatePackage(info.Version, installerPath, info.ExpectedSha256!));
        }
        public Task<UpdateLaunchResult> LaunchInstallerAsync(
            VerifiedUpdatePackage package, bool relaunchAfterInstall, CancellationToken cancellationToken = default)
        {
            LaunchCalls++;
            return Task.FromResult(new UpdateLaunchResult(true, IsSilentInPlaceUpgrade: true));
        }
        public void CleanupStaleDownloads() { }
    }
}

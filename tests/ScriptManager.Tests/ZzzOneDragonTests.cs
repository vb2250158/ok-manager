using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class ZzzOneDragonTests : IDisposable
{
    private readonly string _tempRoot;

    public ZzzOneDragonTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    private static string RepoRoot
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private IReadOnlyList<ScriptManifest> LoadCatalog()
    {
        var paths = new AppPaths(_tempRoot);
        paths.EnsureDirectoriesExist();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot, "scripts"), "*.json"))
            File.Copy(file, Path.Combine(paths.ScriptsDirectory, Path.GetFileName(file)), overwrite: true);

        var result = new ManifestService(paths).LoadAll();
        Assert.Empty(result.Errors);
        return result.Manifests;
    }

    [Fact]
    public void ZzzOd_OffersMirrorChyanThenGitHubWithRuntimeFull_AndHasValidIcon()
    {
        var zzz = LoadCatalog().Single(m => m.Id == "zzz-od");

        var sources = zzz.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("ZZZ-OneDragon", sources[0].ResourceId);
        Assert.Equal(".zip", sources[0].PackageExtension);
        Assert.Equal("OneDragon-Anything/ZenlessZoneZero-OneDragon", sources[1].Repo);
        Assert.False(zzz.IsOkScript);
        Assert.True(zzz.RequiresAdmin);
        Assert.True(zzz.SupportsDesktop);
        Assert.True(zzz.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.ChildSession, zzz.DefaultSessionMode);
        Assert.Equal("ansi", zzz.OutputEncoding);
        Assert.Equal("ZenlessZoneZero.exe", zzz.GameWindow?.Process);
        Assert.Equal("OneDragon-RuntimeLauncher.exe", zzz.Executable);
        Assert.Equal(new[] { "OneDragon-Launcher.exe" }, zzz.AlternateExecutables);

        var iconFile = Path.Combine(RepoRoot, "scripts", zzz.Icon!);
        Assert.True(File.Exists(iconFile), $"Missing icon file: {iconFile}");
        Assert.True(new FileInfo(iconFile).Length > 0);

        // Latest GitHub releases ship updater zips, Installer.exe, Full-Environment, and WithRuntime-Full:
        // prefer WithRuntime-Full so the embedded runtime and models work out of the box.
        var v26Assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "ZenlessZoneZero-OneDragon-Environment.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-Launcher.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-RuntimeLauncher.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.6.1-Full-Environment.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.6.1-Full.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.6.1-Installer.exe" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.6.1-WithRuntime-Full.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.6.1-WithRuntime.zip" }
        };
        Assert.Equal(
            "ZenlessZoneZero-OneDragon-v2.6.1-WithRuntime-Full.zip",
            GitHubReleaseService.SelectBestAsset(v26Assets, sources[1].AssetPattern)!.Name);

        // Older releases without WithRuntime-Full fall back to Full-Environment.
        var legacyAssets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "ZenlessZoneZero-OneDragon-Launcher.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.3.3-Full-Environment.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.3.3-Full.zip" },
            new() { Name = "ZenlessZoneZero-OneDragon-v2.3.3-Installer.exe" }
        };
        Assert.Equal(
            "ZenlessZoneZero-OneDragon-v2.3.3-Full-Environment.zip",
            GitHubReleaseService.SelectBestAsset(legacyAssets, sources[1].AssetPattern)!.Name);
    }

    [Fact]
    public void ZzzOd_StartOpensGui_QueueRunsOneDragonAndClosesGame()
    {
        var zzz = LoadCatalog().Single(m => m.Id == "zzz-od");

        Assert.Equal(string.Empty, zzz.Arguments);

        var queued = ManifestService.CreateQueueRunManifest(zzz);
        Assert.Equal("zzz-od", queued.Id);
        Assert.Equal("OneDragon-RuntimeLauncher.exe", queued.Executable);
        Assert.Equal(new[] { "OneDragon-Launcher.exe" }, queued.AlternateExecutables);
        Assert.Equal("--onedragon --close-game", queued.Arguments);
        Assert.Equal(string.Empty, zzz.Arguments); // catalog manifest unchanged
    }

    [Fact]
    public async Task ZzzOd_TerminalFailureOverridesSuccessfulExitAfterCleanup()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        var runner = new OneDragonRunner(logs, failed: true);
        var coordinator = new ScriptExecutionCoordinator([runner], logs, paths,
            () => new RunMonitorOptions(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5)));
        var manifest = ManifestService.CreateQueueRunManifest(LoadCatalog().Single(m => m.Id == "zzz-od"));
        var result = await coordinator.RunAsync(ManifestService.Clone(manifest), runner.SessionMode);

        Assert.False(runner.Stopped);
        Assert.False(result.WasCancelled);
        Assert.Equal(0, result.ExitCode); // Keep the launcher's actual code in the report.
        Assert.Contains("指令[ 一条龙 ] 执行失败", result.ErrorMessage);
        var report = await File.ReadAllTextAsync(Assert.IsType<string>(result.ReportPath));
        Assert.Contains("关闭游戏成功", report);
        Assert.Contains("运行失败", report);
        Assert.DoesNotContain("已完成，但运行中发现问题", report);
    }

    [Theory]
    [InlineData(true, false, false)] // Intermediate failure followed by success.
    [InlineData(false, true, false)] // Manual GUI launches have no queue rules.
    [InlineData(true, true, true)]   // User stopped the run during cleanup.
    public async Task ZzzOd_RespectsRetriesGuiAndManualStop(bool queued, bool failed, bool cancelled)
    {
        using var logs = new LogHubService(new AppPaths(_tempRoot));
        var runner = new OneDragonRunner(logs, failed, cancelled);
        var coordinator = new ScriptExecutionCoordinator([runner], logs);
        var manifest = LoadCatalog().Single(m => m.Id == "zzz-od");
        if (queued) manifest = ManifestService.CreateQueueRunManifest(manifest);
        var result = await coordinator.RunAsync(manifest, runner.SessionMode);
        Assert.False(runner.Stopped);
        Assert.Equal(cancelled, result.WasCancelled);
        Assert.Null(result.ErrorMessage);
    }

    private sealed class OneDragonRunner(LogHubService logs, bool failed, bool cancelled = false) : IScriptSessionRunner
    {
        public ExecutionSessionMode SessionMode => ExecutionSessionMode.MainDesktop;
        public bool Stopped { get; private set; }
        public bool IsRunning(string scriptId) => false;
        public Task StopAllAsync(CancellationToken cancellationToken = default) => StopAsync("zzz-od", cancellationToken);
        public Task StopAsync(string scriptId, CancellationToken cancellationToken = default)
        {
            Stopped = true;
            return Task.CompletedTask;
        }

        public Task<ScriptRunResult> RunAsync(ScriptManifest manifest, string? argumentsOverride = null,
            CancellationToken cancellationToken = default, RunCapture? capture = null)
        {
            void Output(string line) => logs.Log(manifest.Id, LogLevelKind.StdErr, "stderr", line);
            Output("指令[ 进入游戏 ] 执行失败 返回状态 未知画面");
            Output("指令[ 一条龙 ] 节点 检测游戏窗口 -> 打开并进入游戏 返回状态 未知画面");
            Output(failed
                ? "[10:02:21.210] [operation.py 702] [ERROR]: 指令[ 一条龙 ] 执行失败 返回状态 未知画面"
                : "指令[ 一条龙 ] 执行成功");
            Output("关闭游戏成功");
            return Task.FromResult(new ScriptRunResult(manifest.Id, 0, cancelled));
        }
    }

    [Fact]
    public void ZzzOd_ResolvesRuntimeLauncherFirst_AndFallsBackToOriginalLauncher()
    {
        var zzz = LoadCatalog().Single(m => m.Id == "zzz-od");
        var paths = new AppPaths(_tempRoot);

        // Legacy / MirrorChyan install containing only OneDragon-Launcher.exe
        var legacyDir = Path.Combine(_tempRoot, "legacy");
        Directory.CreateDirectory(legacyDir);
        var legacyExe = Path.Combine(legacyDir, "OneDragon-Launcher.exe");
        File.WriteAllText(legacyExe, string.Empty);

        var legacyManifest = ManifestService.CreateEffectiveManifest(zzz, DownloadSourceType.Local, legacyDir);
        Assert.Equal(legacyExe, paths.ResolveExecutablePath(legacyManifest));
        Assert.Equal(legacyDir, ManifestService.FindLocalInstallDirectory(zzz, legacyDir));

        // When both exist, prefer OneDragon-RuntimeLauncher.exe (matches AUTO-MAS launcher priority)
        var runtimeExe = Path.Combine(legacyDir, "OneDragon-RuntimeLauncher.exe");
        File.WriteAllText(runtimeExe, string.Empty);
        Assert.Equal(runtimeExe, paths.ResolveExecutablePath(legacyManifest));

        // Subfolder detection works for either launcher
        var parentDir = Path.Combine(_tempRoot, "parent");
        var nestedDir = Path.Combine(parentDir, "ZenlessZoneZero-OneDragon");
        Directory.CreateDirectory(nestedDir);
        File.WriteAllText(Path.Combine(nestedDir, "OneDragon-Launcher.exe"), string.Empty);
        Assert.Equal(nestedDir, ManifestService.FindLocalInstallDirectory(zzz, parentDir));
    }

    [Fact]
    public void ZzzOd_ShortcutDiscoveryMatchesBothLauncherVariants()
    {
        var catalog = LoadCatalog();

        var legacyDir = Path.Combine(_tempRoot, "zzz-legacy");
        Directory.CreateDirectory(legacyDir);
        var legacyExe = Path.Combine(legacyDir, "OneDragon-Launcher.exe");
        File.WriteAllText(legacyExe, string.Empty);

        var legacyShortcuts = new[]
        {
            new ShortcutInfo(
                Path.Combine(_tempRoot, "绝区零一条龙.lnk"),
                legacyExe,
                legacyDir,
                null)
        };

        var legacyDetected = InstalledAppDiscoveryService.MatchShortcutsToCatalog(catalog, legacyShortcuts);
        var legacyMatch = Assert.Single(legacyDetected, d => d.ScriptId == "zzz-od");
        Assert.Equal(legacyDir, legacyMatch.InstallDirectory);
        Assert.Equal(DownloadSourceType.Local, legacyMatch.SourceType);

        var runtimeDir = Path.Combine(_tempRoot, "zzz-runtime");
        Directory.CreateDirectory(runtimeDir);
        var runtimeExe = Path.Combine(runtimeDir, "OneDragon-RuntimeLauncher.exe");
        File.WriteAllText(runtimeExe, string.Empty);

        var runtimeShortcuts = new[]
        {
            new ShortcutInfo(
                Path.Combine(_tempRoot, "绝区零一条龙-集成.lnk"),
                runtimeExe,
                runtimeDir,
                null)
        };

        var runtimeDetected = InstalledAppDiscoveryService.MatchShortcutsToCatalog(catalog, runtimeShortcuts);
        var runtimeMatch = Assert.Single(runtimeDetected, d => d.ScriptId == "zzz-od");
        Assert.Equal(runtimeDir, runtimeMatch.InstallDirectory);
    }

    [Fact]
    public void ProcessOutputEncoding_ResolvesUtf8AnsiGbkAndUnknown()
    {
        var utf8 = ProcessOutputEncoding.Resolve("utf-8", out var unknownUtf8);
        Assert.False(unknownUtf8);
        Assert.NotNull(utf8);
        Assert.Equal(65001, utf8!.CodePage);
        Assert.Empty(utf8.GetPreamble());

        var gbk = ProcessOutputEncoding.Resolve("gbk", out var unknownGbk);
        Assert.False(unknownGbk);
        Assert.NotNull(gbk);
        Assert.Equal(936, gbk!.CodePage);

        var ansi = ProcessOutputEncoding.Resolve("ansi", out var unknownAnsi);
        Assert.False(unknownAnsi);
        Assert.NotNull(ansi);
        Assert.True(ansi!.CodePage > 0);

        var empty = ProcessOutputEncoding.Resolve(" ", out var unknownEmpty);
        Assert.False(unknownEmpty);
        Assert.Null(empty);

        var bad = ProcessOutputEncoding.Resolve("not-a-real-encoding-xyz", out var unknownBad);
        Assert.True(unknownBad);
        Assert.Null(bad);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetACP();

    [Theory]
    [InlineData("ansi")]
    [InlineData(" SyStEm ")]
    [InlineData("DEFAULT")]
    public void ProcessOutputEncoding_AnsiFollowsSystemCodePageNotCulture(string alias)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var acp = (int)GetACP();
            // Always exercise a mismatch, even on a Japanese Windows installation.
            var culture = new System.Globalization.CultureInfo(acp == 932 ? "en-US" : "ja-JP");
            System.Globalization.CultureInfo.CurrentCulture = culture;
            Assert.NotEqual(acp, culture.TextInfo.ANSICodePage);

            var ansi = ProcessOutputEncoding.Resolve(alias, out var unknown);
            Assert.False(unknown);
            Assert.NotNull(ansi);
            Assert.Equal(acp, ansi.CodePage);
            Assert.Empty(ansi.GetPreamble());
            if (acp is 65001 or 936 or 950)
            {
                var bytes = System.Text.Encoding.GetEncoding(acp).GetBytes("中文");
                Assert.Equal("中文", ansi.GetString(bytes));
            }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

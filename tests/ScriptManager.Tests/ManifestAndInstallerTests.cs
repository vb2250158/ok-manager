using System.IO.Compression;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class ManifestAndInstallerTests : IDisposable
{
    private readonly string _tempRoot;

    public ManifestAndInstallerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void SampleManifests_LoadAndValidateCleanly()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var sampleScriptsDir = Path.Combine(repoRoot, "scripts");

        var paths = new AppPaths(_tempRoot);
        paths.EnsureDirectoriesExist();
        foreach (var file in Directory.EnumerateFiles(sampleScriptsDir, "*.json"))
        {
            File.Copy(file, Path.Combine(paths.ScriptsDirectory, Path.GetFileName(file)), overwrite: true);
        }

        var service = new ManifestService(paths);
        var result = service.LoadAll();

        Assert.Empty(result.Errors);
        Assert.Contains(result.Manifests, m => m.Id == "maa" && m.SupportsChildSession && m.SupportsEmulator && !m.DesktopTargetEnabledByDefault);
        Assert.Contains(result.Manifests, m => m.Id == "okww" && m.Source.Type == DownloadSourceType.MirrorChyan && m.Source.ResourceId == "okww" && m.SupportsChildSession && m.DefaultSessionMode == ExecutionSessionMode.ChildSession);
        var maasp = Assert.Single(result.Manifests, m => m.Id == "maasp");
        Assert.Equal("MaaSilverPalace.exe", maasp.Executable);
        Assert.True(maasp.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.MainDesktop, maasp.DefaultSessionMode);
        Assert.False(maasp.GetDownloadSources().Single(s => s.Type == DownloadSourceType.GitHubRelease).IncludePrereleases);
        var maaspQueue = ManifestService.CreateQueueRunManifest(maasp);
        Assert.Equal("MaaSilverPalace.exe", maaspQueue.Executable);
        Assert.Equal("--autostart --quit-after-run", maaspQueue.Arguments);
        Assert.NotNull(maaspQueue.FailureLogPattern);
        Assert.Matches(maaspQueue.FailureLogPattern!, "任务启动失败: 没有启用的任务");
        Assert.Matches(maaspQueue.FailureLogPattern!, "预任务执行失败：预任务退出码：1");
        Assert.DoesNotMatch(maaspQueue.FailureLogPattern!, "任务完成");
    }

    [Fact]
    public void AssetPatternMatcher_SelectsByPriorityOrder()
    {
        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "MAA-v5.0.0-linux-x64.tar.gz", BrowserDownloadUrl = "https://example.invalid/linux" },
            new() { Name = "MAA-v5.0.0-win-x64.zip", BrowserDownloadUrl = "https://example.invalid/win-zip" },
            new() { Name = "MAA-v5.0.0-win-arm64.zip", BrowserDownloadUrl = "https://example.invalid/arm" }
        };

        var match = GitHubReleaseService.SelectBestAsset(assets, "MAA-v*-win-x64.zip|*.7z|*.zip");

        Assert.NotNull(match);
        Assert.Equal("MAA-v5.0.0-win-x64.zip", match!.Name);
    }

    [Fact]
    public async Task ZipExtraction_StripsSingleTopLevelFolderAndBlocksPathTraversal()
    {
        var zipPath = Path.Combine(_tempRoot, "sample.zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("MAA-v5.1.0/MAA.exe");
            using (var writer = new StreamWriter(entry.Open()))
            {
                writer.Write("dummy-binary");
            }

            var cfg = archive.CreateEntry("MAA-v5.1.0/config/settings.json");
            using (var cfgWriter = new StreamWriter(cfg.Open()))
            {
                cfgWriter.Write("{}");
            }
        }

        var extractDir = Path.Combine(_tempRoot, "out");
        await InstallerService.ExtractArchiveAsync(zipPath, extractDir, stripTopLevelDirectory: true);

        Assert.True(File.Exists(Path.Combine(extractDir, "MAA.exe")));
        Assert.True(File.Exists(Path.Combine(extractDir, "config", "settings.json")));

        // Verify zip-slip protection
        var maliciousZip = Path.Combine(_tempRoot, "evil.zip");
        using (var archive = ZipFile.Open(maliciousZip, ZipArchiveMode.Create))
        {
            var evil = archive.CreateEntry("../escaped.txt");
            using var writer = new StreamWriter(evil.Open());
            writer.Write("bad");
        }

        var safeDir = Path.Combine(_tempRoot, "safe-out");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => InstallerService.ExtractArchiveAsync(maliciousZip, safeDir, stripTopLevelDirectory: false));
    }

    private static void WriteZip(string zipPath, params (string Name, string Content)[] entries)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(content);
        }
    }

    [Fact]
    public async Task Extraction_OverwritesHiddenSystemAndReadOnlyFiles()
    {
        // ALAS updates failed on toolkit\Git\dev\fd: Windows refuses to overwrite a hidden or
        // system file (and any read-only file) with "Access to the path is denied".
        var installDir = Path.Combine(_tempRoot, "alas");
        var fd = Path.Combine(installDir, "toolkit", "Git", "dev", "fd");
        Directory.CreateDirectory(Path.GetDirectoryName(fd)!);
        File.WriteAllText(fd, "old");
        File.SetAttributes(fd, FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly);
        Assert.Throws<UnauthorizedAccessException>(() => new FileStream(fd, FileMode.Create).Dispose());

        var zipPath = Path.Combine(_tempRoot, "alas.zip");
        WriteZip(zipPath, ("AzurLaneAutoScript/toolkit/Git/dev/fd", "new"), ("AzurLaneAutoScript/alas.py", "py"));

        await InstallerService.ExtractArchiveAsync(zipPath, installDir, stripTopLevelDirectory: true);

        Assert.Equal("new", File.ReadAllText(fd));
        Assert.False(File.GetAttributes(fd).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public void ApplyArchiveAttributes_RestoresHiddenAndSystemButNotReadOnly()
    {
        var path = Path.Combine(_tempRoot, "fd");
        File.WriteAllText(path, "!<symlink>");

        InstallerService.ApplyArchiveAttributes(
            path, (int)(FileAttributes.System | FileAttributes.Hidden | FileAttributes.ReadOnly));

        var attributes = File.GetAttributes(path);
        Assert.True(attributes.HasFlag(FileAttributes.System));
        Assert.True(attributes.HasFlag(FileAttributes.Hidden));
        Assert.False(attributes.HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(path, FileAttributes.Normal);
    }

    [Fact]
    public async Task IncrementalPackage_AppliesChangesJson()
    {
        var installDir = Path.Combine(_tempRoot, "app");
        Directory.CreateDirectory(Path.Combine(installDir, "old"));
        Directory.CreateDirectory(Path.Combine(installDir, "keep"));
        File.WriteAllText(Path.Combine(installDir, "a.txt"), "v1");
        File.WriteAllText(Path.Combine(installDir, "old", "b.txt"), "v1");
        File.WriteAllText(Path.Combine(installDir, "keep", "user.txt"), "user data");
        File.WriteAllText(Path.Combine(installDir, "unchanged.txt"), "v1");

        var package = Path.Combine(_tempRoot, "app-v2.zip");
        WriteZip(package,
            ("changes.json", """{"modified":["a.txt"],"added":["new/d.txt"],"deleted":["old/b.txt","gone.txt"],"added_dir":["new","empty"],"deleted_dir":["old","keep"]}"""),
            ("a.txt", "v2"),
            ("new/d.txt", "v2"));

        await InstallerService.ApplyIncrementalPackageAsync(package, installDir);

        Assert.Equal("v2", File.ReadAllText(Path.Combine(installDir, "a.txt")));
        Assert.Equal("v2", File.ReadAllText(Path.Combine(installDir, "new", "d.txt")));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(installDir, "unchanged.txt")));
        Assert.False(Directory.Exists(Path.Combine(installDir, "old")));
        Assert.True(Directory.Exists(Path.Combine(installDir, "empty")));
        // A listed folder that still holds files is kept.
        Assert.Equal("user data", File.ReadAllText(Path.Combine(installDir, "keep", "user.txt")));
        Assert.False(File.Exists(Path.Combine(installDir, InstallerService.IncrementalChangesFileName)));
        Assert.False(Directory.Exists(Path.Combine(_tempRoot, "app-v2.incremental")));
    }

    [Fact]
    public async Task Extraction_OpensAZipSavedUnderAnotherExtension()
    {
        // A MirrorChyan resource that moved from .7z to .zip is still saved as .7z by catalogs
        // that say packageExtension ".7z".
        var package = Path.Combine(_tempRoot, "okww-v2.7z");
        WriteZip(package, ("ok-ww/ok-ww.cmd", "cmd"), ("ok-ww/data/apps/ok-ww/app.json", "{}"));

        var installDir = Path.Combine(_tempRoot, "okww");
        await InstallerService.ExtractArchiveAsync(package, installDir, stripTopLevelDirectory: true);

        Assert.True(InstallerService.IsZipFile(package));
        Assert.Equal("cmd", File.ReadAllText(Path.Combine(installDir, "ok-ww.cmd")));
        Assert.True(File.Exists(Path.Combine(installDir, "data", "apps", "ok-ww", "app.json")));
    }

    [Fact]
    public async Task IncrementalPackage_StripsTheTopFolderTheInstallStripped()
    {
        // MirrorChyan diffs the uploaded archives, so its paths keep the archive's top folder.
        var installDir = Path.Combine(_tempRoot, "app");
        var appDir = Path.Combine(installDir, "data", "apps", "app");
        Directory.CreateDirectory(Path.Combine(appDir, "working", "configs"));
        File.WriteAllText(Path.Combine(appDir, "main.py"), "v1");
        File.WriteAllText(Path.Combine(appDir, "old.py"), "v1");
        File.WriteAllText(Path.Combine(appDir, "working", "configs", "user.json"), "user data");

        var package = Path.Combine(_tempRoot, "app-v2.zip");
        WriteZip(package,
            ("changes.json", """{"modified":["app/data/apps/app/main.py"],"added":["app/data/apps/app/new.py"],"deleted":["app/data/apps/app/old.py"],"added_dir":["app"]}"""),
            ("app/data/apps/app/main.py", "v2"),
            ("app/data/apps/app/new.py", "v2"));

        await InstallerService.ApplyIncrementalPackageAsync(package, installDir, stripTopLevelDirectory: true);

        Assert.Equal("v2", File.ReadAllText(Path.Combine(appDir, "main.py")));
        Assert.Equal("v2", File.ReadAllText(Path.Combine(appDir, "new.py")));
        Assert.False(File.Exists(Path.Combine(appDir, "old.py")));
        Assert.Equal("user data", File.ReadAllText(Path.Combine(appDir, "working", "configs", "user.json")));
        Assert.False(Directory.Exists(Path.Combine(installDir, "app")));
    }

    [Fact]
    public async Task IncrementalPackage_KeepsAFolderTheInstallHas()
    {
        // Every change is under "data/", which the install has: that is not a top folder.
        var installDir = Path.Combine(_tempRoot, "app");
        Directory.CreateDirectory(Path.Combine(installDir, "data"));
        File.WriteAllText(Path.Combine(installDir, "data", "a.txt"), "v1");

        var package = Path.Combine(_tempRoot, "app-v2.zip");
        WriteZip(package,
            ("changes.json", """{"modified":["data/a.txt"]}"""),
            ("data/a.txt", "v2"));

        await InstallerService.ApplyIncrementalPackageAsync(package, installDir, stripTopLevelDirectory: true);

        Assert.Equal("v2", File.ReadAllText(Path.Combine(installDir, "data", "a.txt")));
        Assert.False(File.Exists(Path.Combine(installDir, "a.txt")));
    }

    [Fact]
    public async Task IncrementalPackage_RejectsPathsOutsideTheInstallFolderBeforeChangingAnything()
    {
        var installDir = Path.Combine(_tempRoot, "app");
        Directory.CreateDirectory(installDir);
        File.WriteAllText(Path.Combine(installDir, "a.txt"), "v1");
        var outside = Path.Combine(_tempRoot, "outside.txt");
        File.WriteAllText(outside, "keep");

        var package = Path.Combine(_tempRoot, "evil.zip");
        WriteZip(package,
            ("changes.json", """{"modified":["a.txt"],"deleted":["../outside.txt"]}"""),
            ("a.txt", "v2"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => InstallerService.ApplyIncrementalPackageAsync(package, installDir));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(installDir, "a.txt")));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public async Task IncrementalPackage_WithoutChangesJsonFails()
    {
        var installDir = Path.Combine(_tempRoot, "app");
        var package = Path.Combine(_tempRoot, "bad.zip");
        WriteZip(package, ("a.txt", "v2"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => InstallerService.ApplyIncrementalPackageAsync(package, installDir));
        Assert.Contains("changes.json", ex.Message);
    }

    [Fact]
    public void InstallerArgs_ReplacesPlaceholdersCorrectly()
    {
        var args = InstallerService.BuildInstallerArgs(
            "/VERYSILENT /DIR=\"{installDir}\"",
            "/S",
            @"C:\Tools\ok-ww",
            @"C:\Downloads\setup.exe");

        Assert.Equal("/VERYSILENT /DIR=\"C:\\Tools\\ok-ww\"", args);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

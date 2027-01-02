using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class OkScriptCatalogTests : IDisposable
{
    private readonly string _tempRoot;

    public OkScriptCatalogTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    private static string RepoRoot
        => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private IReadOnlyList<ScriptManifest> LoadCatalog()
    {
        var scriptsDir = Path.Combine(RepoRoot, "scripts");
        var paths = new AppPaths(_tempRoot);
        paths.EnsureDirectoriesExist();
        foreach (var file in Directory.EnumerateFiles(scriptsDir, "*.json"))
            File.Copy(file, Path.Combine(paths.ScriptsDirectory, Path.GetFileName(file)), overwrite: true);

        var result = new ManifestService(paths).LoadAll();
        Assert.Empty(result.Errors);
        return result.Manifests;
    }

    [Fact]
    public void AllOkScriptSiteProjects_ArePresentValidAndMarkedOkScript()
    {
        var expectedIds = new[]
        {
            "okww",
            "ok-nte",
            "ok-end-field",
            "ok-gf2",
            "ok-ap",
            "ok-bd2",
            "ok-kes",
            "ok-sp",
            "ok-sp-xicheng-z",
            "ok-spa",
            "ok-star-resonance",
            "ok-onmyoji",
            "ok-duet-night-abyss",
            "ok-hbr"
        };

        var catalog = LoadCatalog();
        var byId = catalog.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);

        foreach (var id in expectedIds)
        {
            Assert.True(byId.TryGetValue(id, out var manifest), $"Missing manifest '{id}'.");
            Assert.True(manifest!.IsOkScript, $"'{id}' should have isOkScript=true.");
            Assert.True(manifest.SupportsChildSession, $"'{id}' should support child session.");
            Assert.Equal(ExecutionSessionMode.ChildSession, manifest.DefaultSessionMode);
            Assert.Equal("utf-8", manifest.OutputEncoding);
            Assert.False(string.IsNullOrWhiteSpace(manifest.Icon), $"'{id}' should specify an icon.");

            var iconFile = Path.Combine(RepoRoot, "scripts", manifest.Icon!);
            Assert.True(File.Exists(iconFile), $"Missing icon file for '{id}': {iconFile}");
            Assert.True(new FileInfo(iconFile).Length > 0, $"Empty icon file for '{id}': {iconFile}");
        }
    }

    [Theory]
    [InlineData("ok-nte", new[] { "ok-nte-win-x86_64-v1.5.14-body.zip", "ok-nte-win-x86_64-v1.5.14-full.zip", "ok-nte-win32.zip" }, "ok-nte-win-x86_64-v1.5.14-full.zip")]
    [InlineData("ok-end-field", new[] { "ok-ef-win32-China-setup-v2.0.31.exe", "ok-ef-win32-Global-setup-v2.0.31.exe", "ok-ef-win32-online-setup-v2.0.31.exe" }, "ok-ef-win32-China-setup-v2.0.31.exe")]
    [InlineData("ok-gf2", new[] { "ok-gf2-win32-china-setup-v1.3.3.exe", "ok-gf2-win32-global-setup-v1.3.3.exe", "ok-gf2-win32-v1.3.3.zip" }, "ok-gf2-win32-china-setup-v1.3.3.exe")]
    [InlineData("ok-ap", new[] { "ok-ap-win32-China-setup-v0.11.1-http-update.exe", "ok-ap-win32-China-setup-v0.11.1.exe", "ok-ap-win32-Global-full-v0.11.1.zip", "ok-ap-win32-China-full-v0.11.1.zip", "ok-ap-win32-China-update.json" }, "ok-ap-win32-China-full-v0.11.1.zip")]
    [InlineData("ok-bd2", new[] { "ok-bd2-shell-0.3.8-win-x64.zip", "ok-bd2-win32-China-setup-2.2.6.exe", "ok-bd2-win32.zip" }, "ok-bd2-win32-China-setup-2.2.6.exe")]
    [InlineData("ok-kes", new[] { "ok-kes-win32-China-setup.exe", "ok-kes-win32-online-setup.exe" }, "ok-kes-win32-China-setup.exe")]
    [InlineData("ok-sp", new[] { "ok-sp-win32-Standard-setup-0.2.0-http-update.exe", "ok-sp-win32-Standard-setup-0.2.0.exe", "ok-sp-win32-Standard-full-v0.2.0.zip", "ok-sp-win32-Standard-update.json" }, "ok-sp-win32-Standard-full-v0.2.0.zip")]
    [InlineData("ok-sp-xicheng-z", new[] { "ok-sp-win32-Windows-setup-0.0.30-http-update.exe", "ok-sp-win32-Windows-full-v0.0.30.zip" }, "ok-sp-win32-Windows-full-v0.0.30.zip")]
    [InlineData("maasp", new[] { "MaaSilverPalace-Setup-win-x86_64-1.1.3.zip", "MaaSilverPalace-linux-x86_64-1.1.3.zip", "MaaSilverPalace-win-x86_64-1.1.3.zip" }, "MaaSilverPalace-win-x86_64-1.1.3.zip")]
    [InlineData("ok-spa", new[] { "ok-spa-win32-Global-setup-0.15.3.exe", "ok-spa-win32-Global-patch-v0.15.2-v0.15.3.zip", "ok-spa-win32-Global-full-v0.15.3.zip" }, "ok-spa-win32-Global-full-v0.15.3.zip")]
    [InlineData("ok-star-resonance", new[] { "ok-star-resonance-win32-China-setup.exe", "ok-star-resonance-win32-Global-setup.exe", "ok-star-resonance-win32.zip" }, "ok-star-resonance-win32-China-setup.exe")]
    [InlineData("ok-onmyoji", new[] { "ok-Onmyoji-win32-China-setup.exe", "ok-Onmyoji-win32-Global-setup.exe", "ok-Onmyoji-win32-online-setup.exe" }, "ok-Onmyoji-win32-China-setup.exe")]
    [InlineData("ok-duet-night-abyss", new[] { "ok-dna-win32-China-setup.exe", "ok-dna-win32-Global-setup.exe", "ok-dna-win32.zip" }, "ok-dna-win32-China-setup.exe")]
    [InlineData("ok-hbr", new[] { "ok-hbr-win32-release-setup-1.0.3.exe", "SHA256SUMS.txt", "ok-hbr-win32-release-patch-1.0.1-1.0.3.zip", "ok-hbr-win32-release-1.0.3.zip" }, "ok-hbr-win32-release-1.0.3.zip")]
    [InlineData("ok-hbr", new[] { "ok-hbr-win32-release-setup-12.0.0.exe", "ok-hbr-win32-release-12.0.0.zip" }, "ok-hbr-win32-release-12.0.0.zip")]
    public void GitHubAssetPattern_SelectsExpectedReleaseAsset(string id, string[] assetNames, string expectedAsset)
    {
        var manifest = LoadCatalog().Single(m => m.Id == id);
        var github = manifest.GetDownloadSources().Single(s => s.Type == DownloadSourceType.GitHubRelease);
        var assets = assetNames.Select(name => new GitHubReleaseService.GitHubAssetDto { Name = name }).ToList();

        var selected = GitHubReleaseService.SelectBestAsset(assets, github.AssetPattern);

        Assert.NotNull(selected);
        Assert.Equal(expectedAsset, selected!.Name);
    }

    [Fact]
    public void DualSetupReleases_PreferHttpSetupForNsisAndFullZipForArchiveProjects()
    {
        foreach (var manifest in LoadCatalog().Where(m => m.IsOkScript))
        {
            var github = manifest.GetDownloadSources().Single(s => s.Type == DownloadSourceType.GitHubRelease);
            var name = Path.GetFileNameWithoutExtension(manifest.Executable);
            var primaryProfile = manifest.Id switch
            {
                "ok-sp" => "Standard",
                "ok-sp-xicheng-z" => "Windows",
                "ok-spa" => "Global",
                "ok-hbr" => "release",
                _ => "China"
            };
            var primary = $"{name}-win32-{primaryProfile}";
            var other = $"{name}-win32-{(primaryProfile == "Global" ? "China" : "Global")}";
            string[] names =
            [
                $"{other}-setup-1.2.3.exe", $"{primary}-setup-1.2.3.exe", $"{primary}-update.json",
                $"{other}-setup-1.2.3-http-update.exe", $"{other}-full-v1.2.3.zip",
                $"{primary}-full-v1.2.3.zip", $"{primary}-setup-1.2.3-http-update.exe"
            ];
            var expected = github.InstallerType == InstallerType.Archive
                ? $"{primary}-full-v1.2.3.zip" : $"{primary}-setup-1.2.3-http-update.exe";
            foreach (var order in new[] { names, names.Reverse().ToArray() })
            {
                var assets = order.Select(n => new GitHubReleaseService.GitHubAssetDto { Name = n }).ToList();
                Assert.Equal(expected, GitHubReleaseService.SelectBestAsset(assets, github.AssetPattern)?.Name);
            }
        }
    }

    [Theory]
    [InlineData("ok-nte", "ok-nte-zip", ".zip", InstallerType.Archive)]
    [InlineData("ok-end-field", "ok-end-field", ".exe", InstallerType.Nsis)]
    [InlineData("ok-gf2", "okgf2", ".exe", InstallerType.Nsis)]
    [InlineData("ok-ap", "OK-AzurPromilia", ".zip", InstallerType.Archive)]
    [InlineData("ok-kes", "ok-kes", ".exe", InstallerType.Nsis)]
    [InlineData("ok-sp", "ok-sp", ".zip", InstallerType.Archive)]
    [InlineData("ok-sp-xicheng-z", "Xicheng-Z_ok-sp", ".zip", InstallerType.Archive)]
    [InlineData("ok-spa", "yiboTvT_ok-spa", ".zip", InstallerType.Archive)]
    [InlineData("ok-onmyoji", "ok-Onmyoji", ".exe", InstallerType.Nsis)]
    [InlineData("ok-hbr", "ok-hbr", ".zip", InstallerType.Archive)]
    public void MirrorChyanEnabledOkScriptProjects_OfferMirrorChyanThenGitHub(
        string id,
        string expectedRid,
        string expectedExt,
        InstallerType expectedInstaller)
    {
        var manifest = LoadCatalog().Single(m => m.Id == id);
        var sources = manifest.GetDownloadSources();

        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal(expectedRid, sources[0].ResourceId);
        Assert.Equal(expectedExt, sources[0].PackageExtension);
        Assert.Equal(expectedInstaller, sources[0].InstallerType);
    }

    [Theory]
    [InlineData("ok-sp", "Els00Qan", "ok-sp.exe")]
    [InlineData("ok-sp-xicheng-z", "Xicheng-Z", "ok-sp.exe")]
    [InlineData("ok-spa", "yiboTvT", "ok-spa.cmd")]
    public void SilverPalace_IdentifiesEachAuthorAndPackage(string id, string owner, string launcher)
    {
        var manifest = LoadCatalog().Single(m => m.Id == id);
        Assert.Contains(owner, manifest.Name);
        Assert.All(manifest.NameI18n!.Values, name => Assert.Contains(owner, name));
        Assert.Equal($"installed/{id}", manifest.InstallDirectory);
        Assert.Equal(launcher, manifest.Executable);
        var sources = manifest.GetDownloadSources();
        Assert.Equal($"{owner}/{Path.GetFileNameWithoutExtension(launcher)}", sources[1].Repo);
        if (id != "ok-sp") Assert.Equal("win", sources[0].Os);
        Assert.Null(sources[0].Arch);
        Assert.StartsWith("https://pan.baidu.com/s/", manifest.ShareLinks!.Baidu);
        Assert.StartsWith("https://pan.quark.cn/s/", manifest.ShareLinks.Quark);
    }

    [Theory]
    [InlineData("Els00Qan/ok-sp", "ok-sp")]
    [InlineData("Xicheng-Z/ok-sp", "ok-sp-xicheng-z")]
    [InlineData("another/ok-sp", null)]
    public void OkSp_DiscoveryUsesRepositoryEvenWhenLauncherAndAppNamesMatch(string repo, string? expected)
    {
        var catalog = LoadCatalog().Where(m => m.Executable == "ok-sp.exe").ToArray();
        var root = Path.Combine(_tempRoot, "local");
        var app = Path.Combine(root, "data", "apps", "ok-sp");
        Directory.CreateDirectory(Path.Combine(app, "working"));
        var exe = Path.Combine(root, "ok-sp.exe");
        File.WriteAllText(exe, "");
        File.WriteAllText(Path.Combine(app, "app.json"), """{"name":"ok-sp"}""");
        var shortcut = new ShortcutInfo("ok-sp.lnk", exe, root, null);
        Assert.Empty(InstalledAppDiscoveryService.MatchShortcutsToCatalog(catalog, [shortcut]));

        File.WriteAllText(Path.Combine(app, "pyappify-package.json"), $$"""{"repository":"{{repo}}"}""");
        string[] ids = expected is null ? [] : [expected];
        Assert.Equal(ids, InstalledAppDiscoveryService.MatchShortcutsToCatalog(catalog, [shortcut]).Select(a => a.ScriptId));
        Assert.Equal(ids, InstalledAppDiscoveryService.MatchInstallDirectoriesToCatalog(catalog, [root]).Select(a => a.ScriptId));

        var clone = Directory.CreateDirectory(Path.Combine(_tempRoot, "clone")).FullName;
        Directory.CreateDirectory(Path.Combine(clone, ".git"));
        File.WriteAllText(Path.Combine(clone, ".git", "config"),
            $"[remote \"origin\"]\nurl = git@github.com:{repo}.git\n[remote \"upstream\"]\nurl = https://github.com/Els00Qan/ok-sp.git\n");
        File.WriteAllText(Path.Combine(clone, "main.py"), "");
        File.WriteAllText(Path.Combine(clone, "pyappify.yml"), "name: ok-sp\n");
        var gitShortcut = new ShortcutInfo("git.lnk", "python.exe", clone, "main.py");
        Assert.Equal(ids, InstalledAppDiscoveryService.MatchShortcutsToCatalog(catalog, [gitShortcut]).Select(a => a.ScriptId));
    }

    [Fact]
    public async Task OkAp_FullZipOverLegacyInstall_BecomesPackageInstallAndKeepsUserFiles()
    {
        // v0.10.x setups installed a Git-updated pyappify app. From v0.11.0 OK-AP ships a full ZIP
        // with pyappify-package.json, and MirrorChyan serves that ZIP when no os/arch is given.
        var manifest = LoadCatalog().Single(m => m.Id == "ok-ap");
        var paths = new AppPaths(_tempRoot);
        var installDir = paths.ResolveInstallDirectory(manifest);
        var appDir = Path.Combine(installDir, "data", "apps", "ok-ap");
        Directory.CreateDirectory(Path.Combine(appDir, "working", "configs"));
        Directory.CreateDirectory(Path.Combine(appDir, "repo"));
        File.WriteAllText(Path.Combine(appDir, "app.json"), """{"name":"ok-ap","current_version":"v0.10.10"}""");
        File.WriteAllText(Path.Combine(appDir, "working", "main.py"), "v0.10.10");
        File.WriteAllText(Path.Combine(appDir, "working", "configs", "user.json"), "user data");
        File.WriteAllText(Path.Combine(installDir, "ok-ap.exe"), "old launcher");
        Assert.Equal("v0.10.10", PyAppifyUpdateService.FindApp(installDir)!.ReadInstalledVersion());

        var package = Path.Combine(_tempRoot, "OK-AzurPromilia-v0.11.1" + manifest.Source.PackageExtension);
        using (var archive = System.IO.Compression.ZipFile.Open(package, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var (name, content) in new[]
                     {
                         ("ok-ap/ok-ap.exe", "new launcher"),
                         ("ok-ap/data/apps/ok-ap/app.json", """{"name":"ok-ap"}"""),
                         ("ok-ap/data/apps/ok-ap/pyappify-package.json",
                             """{"format":1,"app":"ok-ap","profile":"China","version":"v0.11.1","index_name":"ok-ap-win32-China-update.json","update":{"sources":[{"type":"mirrorchyan","rid":"OK-AzurPromilia"},{"type":"github","repo":"longer-sausage/ok-ap"}]}}"""),
                         ("ok-ap/data/apps/ok-ap/working/main.py", "v0.11.1")
                     })
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        var logs = new LogHubService(paths);
        using var installer = new InstallerService(paths, logs);
        await installer.InstallLocalPackageAsync(manifest, package, installDir);

        var app = PyAppifyUpdateService.FindApp(installDir);
        Assert.NotNull(app);
        Assert.True(app!.IsPackage);
        Assert.Equal("v0.11.1", app.ReadInstalledVersion());
        Assert.Equal("new launcher", File.ReadAllText(paths.ResolveExecutablePath(manifest)));
        Assert.Equal("v0.11.1", File.ReadAllText(Path.Combine(appDir, "working", "main.py")));
        Assert.Equal("user data", File.ReadAllText(Path.Combine(appDir, "working", "configs", "user.json")));
    }

    [Fact]
    public void OkHbr_ManifestMatchesUpstreamPackage()
    {
        var manifest = LoadCatalog().Single(m => m.Id == "ok-hbr");
        var sources = manifest.GetDownloadSources();

        // MirrorChyan serves the setup for win/x64 and the portable ZIP for os=win without arch;
        // without os the resource is not found.
        Assert.Equal("win", sources[0].Os);
        Assert.Null(sources[0].Arch);
        Assert.True(sources[0].StripTopLevelDirectory);
        Assert.Equal("HSLix/ok-hbr", sources[1].Repo);
        Assert.False(sources[1].IncludePrereleases);
        Assert.True(sources[1].StripTopLevelDirectory);
        Assert.Equal("installed/ok-hbr", manifest.InstallDirectory);
        Assert.Equal("ok-hbr.exe", manifest.Executable);
        Assert.True(manifest.RequiresAdmin);
        Assert.Empty(manifest.Arguments);
        var queue = ManifestService.CreateQueueRunManifest(manifest);
        Assert.Equal("-t DailyRoutineTask -e", queue.Arguments);
        Assert.Matches(queue.FailureLogPattern!, "TaskExecutor:一键日常 exception stopped");
        Assert.True(queue.QueueWaitForExitOnFailure);
        Assert.Equal("HeavenBurnsRed.exe", manifest.GameWindow!.Process);
        // The Bilibili launcher uses the same process name; only the game window carries this title.
        Assert.True(manifest.GameWindow.Matches("HeavenBurnsRed.exe", "HeavenBurnsRed"));
        Assert.False(manifest.GameWindow.Matches("HeavenBurnsRed.exe", "炽焰天穹 启动器"));
        Assert.Null(manifest.ShareLinks!.Baidu);
        Assert.StartsWith("https://pan.quark.cn/s/", manifest.ShareLinks.Quark);
    }

    [Theory]
    [InlineData(DownloadSourceType.GitHubRelease)]
    [InlineData(DownloadSourceType.MirrorChyan)]
    public async Task OkHbr_PortableZip_InstallsKeepsUserFilesAndUpdatesByFullArchive(DownloadSourceType sourceType)
    {
        // The portable ZIP has neither a Git URL nor PyAppify package metadata.
        var catalog = LoadCatalog().Single(m => m.Id == "ok-hbr");
        var manifest = ManifestService.CreateEffectiveManifest(catalog, sourceType, null);
        Assert.Equal(sourceType, manifest.Source.Type);
        var paths = new AppPaths(_tempRoot);
        var installDir = paths.ResolveInstallDirectory(manifest);
        var appDir = Path.Combine(installDir, "data", "apps", "ok-hbr");
        Directory.CreateDirectory(Path.Combine(appDir, "working", "configs"));
        File.WriteAllText(Path.Combine(appDir, "working", "configs", "user.json"), "user data");
        File.WriteAllText(Path.Combine(appDir, "working", "main.py"), "v1.0.1");

        var package = Path.Combine(_tempRoot, "ok-hbr-win32-release-1.0.3" + manifest.Source.PackageExtension);
        using (var archive = System.IO.Compression.ZipFile.Open(package, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var (name, content) in new[]
                     {
                         ("ok-hbr/ok-hbr.exe", "launcher"),
                         ("ok-hbr/ok-hbr.cmd", "@echo off"),
                         ("ok-hbr/data/apps/ok-hbr/app.json",
                             """{"name":"ok-hbr","current_version":"v1.0.3","current_profile":"release","profiles":[{"name":"release","main_script":"main.py","admin":true,"git_url":"","requirements":"requirements.txt","pip_args":"--no-deps"}]}"""),
                         ("ok-hbr/data/apps/ok-hbr/pyappify-portable.json", "{}"),
                         ("ok-hbr/data/apps/ok-hbr/python/python.exe", ""),
                         ("ok-hbr/data/apps/ok-hbr/working/config.py",
                             """config = {"onetime_tasks": [["title_entry", "TitleEntryTask"], ["daily_routine", "DailyRoutineTask"]]}"""),
                         ("ok-hbr/data/apps/ok-hbr/working/main.py", "v1.0.3")
                     })
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        using var logs = new LogHubService(paths);
        using (var installer = new InstallerService(paths, logs))
            await installer.InstallLocalPackageAsync(manifest, package, installDir);

        Assert.Equal("launcher", File.ReadAllText(paths.ResolveExecutablePath(manifest)));
        Assert.Equal("v1.0.3", File.ReadAllText(Path.Combine(appDir, "working", "main.py")));
        Assert.Equal("user data", File.ReadAllText(Path.Combine(appDir, "working", "configs", "user.json")));

        var app = PyAppifyUpdateService.FindApp(installDir)!;
        Assert.True(app.IsPortable);
        Assert.False(app.IsPackage);
        Assert.Equal("v1.0.3", app.ReadInstalledVersion());

        using var github = new GitHubReleaseService();
        using var mirror = new MirrorChyanService(() => null);
        var resolver = new ReleaseResolverService(github, mirror, new GitCheckoutService(logs), new PyAppifyUpdateService(logs), paths);
        Assert.Null(resolver.FindIncrementalApp(manifest));
        Assert.Null(resolver.FindUpdatableApp(manifest));
        Assert.Null(resolver.FindGitUpdatableApp(manifest));

        var local = ManifestService.CreateEffectiveManifest(catalog, DownloadSourceType.Local, installDir);
        Assert.Null(resolver.FindIncrementalApp(local));
        Assert.Equal("v1.0.3", resolver.TryReadLocalInstalledVersion(local));

        var tasks = OkScriptTaskService.LoadTasks(installDir);
        var daily = OkScriptTaskService.SelectDefaultTask(tasks, queueArguments: manifest.QueueArguments);
        Assert.Equal("DailyRoutineTask", daily!.ClassName);
        var launch = paths.ResolveLaunch(manifest, OkScriptTaskService.BuildTaskArguments(daily, headless: false));
        Assert.Equal(app.PythonExe, launch.ExecutablePath);
        Assert.Equal(app.WorkingDir, launch.WorkingDirectory);
        Assert.Contains("main.py", launch.Arguments);
        Assert.EndsWith("-t 2 -e", launch.Arguments);
        Assert.Equal("1", launch.EnvironmentVariables!["OK_DISABLE_PYAPPIFY"]);
    }

    [Fact]
    public void PlainPortableZip_WithInheritedGitUrl_StillUsesGit()
    {
        var catalog = LoadCatalog().Single(m => m.Id == "ok-ap");
        var manifest = ManifestService.CreateEffectiveManifest(catalog, DownloadSourceType.GitHubRelease, null);
        var paths = new AppPaths(_tempRoot);
        var appDir = Path.Combine(paths.ResolveInstallDirectory(manifest), "data", "apps", "ok-ap");
        Directory.CreateDirectory(Path.Combine(appDir, "working"));
        File.WriteAllText(paths.ResolveExecutablePath(manifest), "");
        File.WriteAllText(Path.Combine(appDir, "pyappify-portable.json"), "{}");
        File.WriteAllText(Path.Combine(appDir, "app.json"),
            """{"current_profile":"Global","profiles":[{"name":"China","git_url":"https://example.invalid/ok-ap.git"},{"name":"Global"}]}""");

        using var logs = new LogHubService(paths);
        using var github = new GitHubReleaseService();
        using var mirror = new MirrorChyanService(() => null);
        var resolver = new ReleaseResolverService(github, mirror, new GitCheckoutService(logs), new PyAppifyUpdateService(logs), paths);
        Assert.NotNull(resolver.FindIncrementalApp(manifest));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

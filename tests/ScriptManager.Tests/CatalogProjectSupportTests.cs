using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class CatalogProjectSupportTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly AppPaths _paths;
    private readonly string _repoRoot;

    public CatalogProjectSupportTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _paths = new AppPaths(_tempRoot);
        _paths.EnsureDirectoriesExist();
        _repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    }

    private IReadOnlyList<ScriptManifest> LoadCatalog()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(_repoRoot, "scripts"), "*.json"))
            File.Copy(file, Path.Combine(_paths.ScriptsDirectory, Path.GetFileName(file)), overwrite: true);

        var result = new ManifestService(_paths).LoadAll();
        Assert.Empty(result.Errors);
        return result.Manifests;
    }

    [Fact]
    public void OfficialWebsites_AreSeparateFromGitHubLinks()
    {
        var catalog = LoadCatalog();
        foreach (var project in catalog.Where(m => m.OfficialWebsiteUrl is not null))
        {
            Assert.NotNull(project.OfficialWebsite);
            Assert.NotEqual("github.com", project.OfficialWebsite.Host);
            Assert.NotEqual(project.HomepageUrl, project.OfficialWebsite.AbsoluteUri);
        }

        var maaend = catalog.Single(m => m.Id == "maaend");
        Assert.Equal("https://github.com/MaaEnd/MaaEnd", maaend.HomepageUrl);
        Assert.Equal("https://maaend.com/", maaend.OfficialWebsite?.AbsoluteUri);
        var whimbox = catalog.Single(m => m.Id == "whimbox");
        Assert.Equal("https://github.com/nikkigallery/Whimbox", whimbox.HomepageUrl);
        Assert.Equal("https://nikkigallery.vip/whimbox/", whimbox.OfficialWebsite?.AbsoluteUri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("docs/guide")]
    [InlineData("http://example.org/")]
    [InlineData("file:///C:/example.exe")]
    public void OfficialWebsite_RequiresAnAbsoluteHttpsUrl(string? url)
    {
        var manifest = new ScriptManifest { HomepageUrl = "https://github.com/sample/project", OfficialWebsiteUrl = url };
        Assert.Null(manifest.OfficialWebsite);
    }

    [Fact]
    public void MaaEndAndWhimbox_SupportChildSessionByDefault()
    {
        var catalog = LoadCatalog();

        var maaend = catalog.Single(m => m.Id == "maaend");
        Assert.True(maaend.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.ChildSession, maaend.DefaultSessionMode);
        Assert.Equal("Endfield.exe", maaend.GameWindow?.Process);
        Assert.Equal("--autostart --quit-after-run", ManifestService.CreateQueueRunManifest(maaend).Arguments);

        var whimbox = catalog.Single(m => m.Id == "whimbox");
        Assert.True(whimbox.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.ChildSession, whimbox.DefaultSessionMode);
        Assert.Equal("X6Game-Win64-Shipping.exe", whimbox.GameWindow?.Process);
    }

    [Fact]
    public void MaaPunish_DownloadsWinX64Archive_AndSupportsDirectRunAndChildSession()
    {
        var maaPunish = LoadCatalog().Single(m => m.Id == "maa-punish");

        var sources = maaPunish.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("MAA_Punish", sources[0].ResourceId);
        Assert.Equal("win", sources[0].Os);
        Assert.Equal("x86_64", sources[0].Arch);
        Assert.Equal("overflow65537/MAA_Punish", sources[1].Repo);

        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "MPA-android-v3.13.7.apk" },
            new() { Name = "MPA-linux-x86_64-v3.13.7.tar.gz" },
            new() { Name = "MPA-macos-aarch64-v3.13.7.tar.gz" },
            new() { Name = "MPA-win-aarch64-v3.13.7.zip" },
            new() { Name = "MPA-win-x86_64-v3.13.7.zip" }
        };
        Assert.Equal("MPA-win-x86_64-v3.13.7.zip", GitHubReleaseService.SelectBestAsset(assets, sources[1].AssetPattern)!.Name);

        Assert.Equal("FOS.exe", maaPunish.Executable);
        Assert.Equal(new[] { "MFW.exe" }, maaPunish.AlternateExecutables);
        var queued = ManifestService.CreateQueueRunManifest(maaPunish);
        Assert.Equal("FOS.exe", queued.Executable);
        Assert.Equal(new[] { "MFW.exe" }, queued.AlternateExecutables);
        Assert.Equal("--direct-run", queued.Arguments);
        Assert.Equal("PGR.exe", maaPunish.GameWindow?.Process);
        Assert.True(maaPunish.RequiresAdmin);
        Assert.True(maaPunish.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.MainDesktop, maaPunish.DefaultSessionMode);
        Assert.True(File.Exists(Path.Combine(_repoRoot, "scripts", maaPunish.Icon!)));
    }

    [Fact]
    public void MaaPunish_ResolvesFosFirst_AndFallsBackToLegacyMfw()
    {
        var maaPunish = LoadCatalog().Single(m => m.Id == "maa-punish");
        var tempRoot = Path.Combine(Path.GetTempPath(), $"ok-manager-maapunish-{Guid.NewGuid():N}");
        try
        {
            var paths = new AppPaths(tempRoot);
            var installDir = paths.ResolveInstallDirectory(maaPunish);
            Directory.CreateDirectory(installDir);

            // Legacy install with only MFW.exe still resolves.
            var legacyExe = Path.Combine(installDir, "MFW.exe");
            File.WriteAllText(legacyExe, string.Empty);
            Assert.Equal(legacyExe, paths.ResolveExecutablePath(maaPunish));

            // Upgraded install with FOS.exe alongside leftover MFW.exe prefers FOS.exe.
            var fosExe = Path.Combine(installDir, "FOS.exe");
            File.WriteAllText(fosExe, string.Empty);
            Assert.Equal(fosExe, paths.ResolveExecutablePath(maaPunish));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void MaaPetit_DownloadsWinX64Archive_AndSupportsAutoStartAndChildSession()
    {
        var maaPetit = LoadCatalog().Single(m => m.Id == "maapetit");

        var sources = maaPetit.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("MaaPetit", sources[0].ResourceId);
        Assert.Equal("win", sources[0].Os);
        Assert.Equal("x86_64", sources[0].Arch);
        Assert.Equal("architect9331/MaaPetit", sources[1].Repo);
        Assert.True(sources[1].IncludePrereleases);

        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "MaaPetit-v0.2.3-from-v0.2.2.patch.zip" },
            new() { Name = "MaaPetit-v0.2.3-source.zip" },
            new() { Name = "MaaPetit-v0.2.3-win-x86_64-setup.exe" },
            new() { Name = "MaaPetit-v0.2.3-win-x86_64.zip" }
        };
        Assert.Equal("MaaPetit-v0.2.3-win-x86_64.zip", GitHubReleaseService.SelectBestAsset(assets, sources[1].AssetPattern)!.Name);

        Assert.Equal("MaaPetit.exe", maaPetit.Executable);
        var queued = ManifestService.CreateQueueRunManifest(maaPetit);
        Assert.Equal("MaaPetit.exe", queued.Executable);
        Assert.Equal("--autostart --quit-after-run", queued.Arguments);
        Assert.Equal("PetitPlanet.exe", maaPetit.GameWindow?.Process);
        Assert.True(maaPetit.RequiresAdmin);
        Assert.True(maaPetit.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.ChildSession, maaPetit.DefaultSessionMode);
        Assert.True(File.Exists(Path.Combine(_repoRoot, "scripts", maaPetit.Icon!)));
    }

    [Fact]
    public void MaaNikki_DownloadsWinX64Archive_AndSupportsAutoStartAndChildSession()
    {
        var nikki = LoadCatalog().Single(m => m.Id == "maanikki");

        var sources = nikki.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("MaaNikki", sources[0].ResourceId);
        Assert.Equal("win", sources[0].Os);
        Assert.Equal("x86_64", sources[0].Arch);
        Assert.Equal("architect9331/MaaNikki", sources[1].Repo);
        Assert.True(sources[1].IncludePrereleases);

        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "MaaNikki-v0.10.0-from-v0.9.56.patch.zip" },
            new() { Name = "MaaNikki-v0.10.0-source.zip" },
            new() { Name = "MaaNikki-v0.10.0-macos-arm64.zip" },
            new() { Name = "MaaNikki-v0.10.0-win-x86_64-setup.exe" },
            new() { Name = "MaaNikki-v0.10.0-win-x86_64.zip" }
        };
        Assert.Equal("MaaNikki-v0.10.0-win-x86_64.zip", GitHubReleaseService.SelectBestAsset(assets, sources[1].AssetPattern)!.Name);

        Assert.Equal("MaaNikki.exe", nikki.Executable);
        Assert.Equal(string.Empty, nikki.Arguments);
        Assert.Equal("utf-8", nikki.OutputEncoding);
        var queued = ManifestService.CreateQueueRunManifest(nikki);
        Assert.Equal("MaaNikki.exe", queued.Executable);
        Assert.Equal("utf-8", queued.OutputEncoding);
        Assert.Matches(queued.FailureLogPattern!, "预任务执行失败");
        Assert.DoesNotMatch(queued.FailureLogPattern!, "本轮队列结束：完成 14 项（含跳过 9 项）");
        Assert.Equal("--autostart --quit-after-run", queued.Arguments);
        Assert.Equal("X6Game-Win64-Shipping.exe", nikki.GameWindow?.Process);
        Assert.True(nikki.RequiresAdmin);
        Assert.True(nikki.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.MainDesktop, nikki.DefaultSessionMode);
        Assert.True(File.Exists(Path.Combine(_repoRoot, "scripts", nikki.Icon!)));
    }

    [Fact]
    public async Task MaaNikki_AutoUpdateReadsInterfaceVersionAndPreservesExistingMxuSettings()
    {
        var manifest = LoadCatalog().Single(m => m.Id == "maanikki");
        manifest.Source = manifest.GetDownloadSources().Single(s => s.Type == DownloadSourceType.GitHubRelease);
        Assert.True(manifest.Source.AssetReleaseLookback > 0);
        var dir = _paths.ResolveInstallDirectory(manifest);
        Directory.CreateDirectory(Path.Combine(dir, "config"));
        var config = Path.Combine(dir, "config", "mxu-MaaNikki.json");
        const string saved = """{"instances":[{"name":"Daily"}]}""";
        File.WriteAllText(config, saved);
        File.WriteAllText(_paths.ResolveExecutablePath(manifest), "previous");
        File.WriteAllText(Path.Combine(dir, "interface.json"), """{"name":"MaaNikki","version":"0.9.56"}""");

        var state = new InstalledScriptState
        {
            AutoUpdateBeforeQueue = true,
            InstalledVersion = ReleaseResolverService.TryReadInstallFileVersion(dir)
        };
        Assert.Equal("0.9.56", state.InstalledVersion);
        var card = new ScriptManager.App.ViewModels.ScriptItemViewModel(manifest, state, _paths)
        {
            LatestRelease = new ReleaseInfo { TagName = "v0.10.0", Version = "0.10.0" }
        };
        Assert.True(card.IsInstalled && card.CanDownload && card.AutoUpdateBeforeQueue && card.HasUpdate);

        var payload = Directory.CreateDirectory(Path.Combine(_tempRoot, "payload")).FullName;
        File.WriteAllText(Path.Combine(payload, "interface.json"), """{"name":"MaaNikki","version":"0.10.0"}""");
        File.WriteAllText(Path.Combine(payload, "MaaNikki.exe"), "updated");
        var zip = Path.Combine(_tempRoot, "MaaNikki-v0.10.0-win-x86_64.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(payload, zip);
        using var logs = new LogHubService(_paths);
        using var installer = new InstallerService(_paths, logs);
        await installer.InstallLocalPackageAsync(manifest, zip, dir);
        card.InstalledVersion = ReleaseResolverService.TryReadInstallFileVersion(dir);
        Assert.Equal("0.10.0", card.InstalledVersion);
        Assert.False(card.HasUpdate);
        Assert.Equal("updated", File.ReadAllText(_paths.ResolveExecutablePath(manifest)));
        Assert.Equal(saved, File.ReadAllText(config));
    }

    [Fact]
    public void MxuProjects_CanRunASavedInstance()
    {
        var catalog = LoadCatalog();
        foreach (var id in new[] { "maafgo", "maaend", "m9a", "maapetit", "maanikki", "mra", "maa-auto-naruto" })
            Assert.True(MaaInstanceService.SupportsInstances(catalog.Single(m => m.Id == id)), id);
    }

    [Fact]
    public void MaaFgo_DownloadsWinX64MxuArchive_AndAutoStartsOnMainDesktop()
    {
        var maaFgo = LoadCatalog().Single(m => m.Id == "maafgo");

        var sources = maaFgo.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("MaaFgo", sources[0].ResourceId);
        Assert.Equal("win", sources[0].Os);
        Assert.Equal("x86_64", sources[0].Arch);
        Assert.Equal("xlxyvergil/MaaFgo", sources[1].Repo);

        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "MaaFGO-android-arm64-v8a-v2.0.47.apk" },
            new() { Name = "MaaFGO-android-x86_64-v2.0.47.apk" },
            new() { Name = "MaaFGO-SupportCE-DLC-v2.0.47.zip" },
            new() { Name = "MaaFgo-win-x86_64-v2.0.47-MXU.zip" }
        };
        Assert.Equal("MaaFgo-win-x86_64-v2.0.47-MXU.zip", GitHubReleaseService.SelectBestAsset(assets, sources[1].AssetPattern)!.Name);

        Assert.Equal("MaaFgo.exe", maaFgo.Executable);
        var queued = ManifestService.CreateQueueRunManifest(maaFgo);
        Assert.Equal("--autostart --quit-after-run", queued.Arguments);
        Assert.False(maaFgo.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.MainDesktop, maaFgo.DefaultSessionMode);
        Assert.True(File.Exists(Path.Combine(_repoRoot, "scripts", maaFgo.Icon!)));
    }

    [Fact]
    public void MaaBbb_DownloadsWinX64Archive_AndSupportsDirectRunAndChildSession()
    {
        var maaBbb = LoadCatalog().Single(m => m.Id == "maa-bbb");

        var sources = maaBbb.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("Maa_bbb", sources[0].ResourceId);
        Assert.Equal("win", sources[0].Os);
        Assert.Equal("x86_64", sources[0].Arch);
        Assert.Equal("miaojiuqing/Maa_bbb", sources[1].Repo);
        Assert.False(sources[1].IncludePrereleases);

        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "Maa_bbb-android-v1.13.24.apk" },
            new() { Name = "Maa_bbb-linux-x86_64-v1.13.24.zip" },
            new() { Name = "Maa_bbb-macos-aarch64-v1.13.24.zip" },
            new() { Name = "Maa_bbb-win-aarch64-v1.13.24.zip" },
            new() { Name = "Maa_bbb-win-x86_64-v1.13.24.zip" }
        };
        Assert.Equal("Maa_bbb-win-x86_64-v1.13.24.zip", GitHubReleaseService.SelectBestAsset(assets, sources[1].AssetPattern)!.Name);

        Assert.Equal("mab.exe", maaBbb.Executable);
        var queued = ManifestService.CreateQueueRunManifest(maaBbb);
        Assert.Equal("mab.exe", queued.Executable);
        Assert.Equal("--direct-run", queued.Arguments);
        Assert.Equal("BH3.exe", maaBbb.GameWindow?.Process);
        Assert.True(maaBbb.RequiresAdmin);
        Assert.True(maaBbb.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.MainDesktop, maaBbb.DefaultSessionMode);
        Assert.True(File.Exists(Path.Combine(_repoRoot, "scripts", maaBbb.Icon!)));
    }

    [Fact]
    public void Mra_DownloadsWinX64MxuArchive_AndAutoStartsOnMainDesktop()
    {
        var mra = LoadCatalog().Single(m => m.Id == "mra");

        var sources = mra.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("MaaJR-MXU", sources[0].ResourceId);
        Assert.Equal("win", sources[0].Os);
        Assert.Equal("x86_64", sources[0].Arch);
        Assert.Equal("Saratoga-Official/MRA", sources[1].Repo);

        // MRA ships three Windows front ends; only the MXU one takes --autostart --quit-after-run.
        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "MRA-android-universal-MFWAPP-v3.2.7.apk" },
            new() { Name = "MRA-win-aarch64-MXU-v3.2.7.zip" },
            new() { Name = "MRA-win-x86_64-MFAA-v3.2.7.zip" },
            new() { Name = "MRA-win-x86_64-MXU-v3.2.7.zip" },
            new() { Name = "MRA-win-x86_64-PiCLI-v3.2.7.zip" }
        };
        Assert.Equal("MRA-win-x86_64-MXU-v3.2.7.zip", GitHubReleaseService.SelectBestAsset(assets, sources[1].AssetPattern)!.Name);

        Assert.Equal("MRA.exe", mra.Executable);
        var queued = ManifestService.CreateQueueRunManifest(mra);
        Assert.Equal("--autostart --quit-after-run", queued.Arguments);
        Assert.False(mra.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.MainDesktop, mra.DefaultSessionMode);
        Assert.True(File.Exists(Path.Combine(_repoRoot, "scripts", mra.Icon!)));
    }

    [Fact]
    public void MaaAutoNaruto_DownloadsWinX64Archive_AndAutoStartsOnMainDesktop()
    {
        var naruto = LoadCatalog().Single(m => m.Id == "maa-auto-naruto");

        var sources = naruto.GetDownloadSources();
        Assert.Equal(new[] { DownloadSourceType.MirrorChyan, DownloadSourceType.GitHubRelease }, sources.Select(s => s.Type));
        Assert.Equal("MaaAutoNaruto", sources[0].ResourceId);
        Assert.Equal("win", sources[0].Os);
        Assert.Equal("x86_64", sources[0].Arch);
        Assert.Equal("duorua/narutomobile", sources[1].Repo);
        Assert.False(sources[1].IncludePrereleases);

        var assets = new List<GitHubReleaseService.GitHubAssetDto>
        {
            new() { Name = "MaaAutoNaruto-android-public-release-arm64-v1.4.20.apk" },
            new() { Name = "MaaAutoNaruto-linux-x86_64-v1.4.20.tar.gz" },
            new() { Name = "MaaAutoNaruto-macos-aarch64-v1.4.20.tar.gz" },
            new() { Name = "MaaAutoNaruto-win-aarch64-v1.4.20.zip" },
            new() { Name = "MaaAutoNaruto-win-x86_64-v1.4.20.zip" }
        };
        Assert.Equal("MaaAutoNaruto-win-x86_64-v1.4.20.zip", GitHubReleaseService.SelectBestAsset(assets, sources[1].AssetPattern)!.Name);

        Assert.Equal("MFAAvalonia.exe", naruto.Executable);
        var queued = ManifestService.CreateQueueRunManifest(naruto);
        Assert.Equal("--autostart --quit-after-run", queued.Arguments);
        Assert.False(naruto.SupportsChildSession);
        Assert.Equal(ExecutionSessionMode.MainDesktop, naruto.DefaultSessionMode);
        Assert.NotNull(naruto.ShareLinks?.Baidu);
        Assert.NotNull(naruto.ShareLinks?.Quark);
        Assert.True(File.Exists(Path.Combine(_repoRoot, "scripts", naruto.Icon!)));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

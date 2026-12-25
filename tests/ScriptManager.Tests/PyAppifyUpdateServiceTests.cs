using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class PyAppifyUpdateServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public PyAppifyUpdateServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "PyAppifyTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task MirrorZip_VerifiesBothDownloadsAndRetriesFailedDeltaOnceWithoutCurrentVersion()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        var handler = new CorruptZipHandler();
        using var http = new HttpClient(handler);
        using var mirror = new MirrorChyanService(() => "test-cdk", http);
        using var installer = new InstallerService(paths, logs, http);
        var app = new PyAppifyApp(_tempRoot, "demo", Path.Combine(_tempRoot, "data", "apps", "demo"));
        Directory.CreateDirectory(app.AppDir);
        File.WriteAllText(app.PackagePath, """{"version":"v1.0.0"}""");
        var release = new ReleaseInfo
        {
            TagName = "v1.0.1",
            ResolvedSource = new DownloadSource
            {
                Type = DownloadSourceType.MirrorChyan, ResourceId = "demo", PackageExtension = ".zip"
            }
        };
        var service = new PyAppifyUpdateService(logs);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateReleaseAsync(new ScriptManifest { Id = "demo" }, app, release, mirror, installer, null, default));
        Assert.Contains("SHA-256", error.Message);
        Assert.Equal(new[] { "v1.0.0", null }, handler.CurrentVersions);
        Assert.Equal(2, handler.Downloads);
        Assert.Equal("v1.0.0", app.ReadInstalledVersion());
        Assert.False(Directory.Exists(Path.Combine(app.AppDir, ".update")));
    }

    private sealed class CorruptZipHandler : HttpMessageHandler
    {
        public List<string?> CurrentVersions { get; } = [];
        public int Downloads { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "download.invalid")
            {
                Downloads++;
                return Task.FromResult(new HttpResponseMessage { Content = new StringContent("corrupt") });
            }
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            Assert.Equal("test-cdk", query["cdk"]);
            var current = query["current_version"];
            CurrentVersions.Add(current);
            var kind = current == null ? "full" : "incremental";
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent($$"""
                    {"code":0,"data":{"version_name":"v1.0.1","url":"https://download.invalid/zip",
                    "update_type":"{{kind}}","sha256":"{{new string('0', 64)}}" } }
                    """)
            });
        }
    }

    [Fact]
    public async Task NteGlobal_UsesSelectedProfileEvenWhenInstalledThroughMirror()
    {
        var (service, app, _, logs) = await CreateFixtureAsync();
        using var logScope = logs;
        using var github = new GitHubReleaseService();
        using var mirror = new MirrorChyanService(() => null);
        var resolver = new ReleaseResolverService(github, mirror, new GitCheckoutService(logs), service,
            new AppPaths(_tempRoot));
        var manifest = new ScriptManifest
        {
            Id = "ok-nte", InstallDirectory = app.InstallRoot, Executable = "ok-nte.exe",
            Source = new DownloadSource { Type = DownloadSourceType.MirrorChyan, ResourceId = "ok-nte-zip" }
        };
        File.WriteAllText(Path.Combine(app.InstallRoot, manifest.Executable), "");
        Assert.Null(resolver.FindIncrementalApp(manifest)); // Original China route.
        var global = PyAppifyUpdateService.ReadAppJson(app).Profile.GitUrl;
        File.WriteAllText(app.AppJsonPath, $$"""
            {"current_version":"v1.0.0","current_profile":"Global","profiles":[
              {"name":"China","git_url":"file:///missing-cn"},
              {"name":"Global","git_url":"{{global}}"}]}
            """);
        Assert.Equal(app, resolver.FindUpdatableApp(manifest));
        var release = await resolver.CheckLatestReleaseAsync(manifest);
        Assert.Equal("v1.0.1", release.TagName);
        Assert.Equal(app.UpdateAssetName, release.AssetName);
        await service.UpdateAsync(manifest, app, release.TagName, null, default);
        Assert.Equal("Global", PyAppifyUpdateService.ReadAppJson(app).Profile.Name);
        Assert.Equal("v1.0.1", app.ReadInstalledVersion());
    }

    [Fact]
    public async Task NteGlobal_MissingUpdateRouteCannotInheritChinaOrUseCatalogArchive()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var github = new GitHubReleaseService();
        using var mirror = new MirrorChyanService(() => null);
        var resolver = new ReleaseResolverService(github, mirror, new GitCheckoutService(logs),
            new PyAppifyUpdateService(logs), paths);
        var manifest = new ScriptManifest
        {
            Id = "ok-nte", InstallDirectory = _tempRoot, Executable = "ok-nte.exe",
            Source = new DownloadSource { Type = DownloadSourceType.Local }
        };
        var dir = Path.Combine(_tempRoot, "data", "apps", "ok-nte");
        Directory.CreateDirectory(Path.Combine(dir, "working"));
        File.WriteAllText(paths.ResolveExecutablePath(manifest), "");
        File.WriteAllText(Path.Combine(dir, "app.json"), """
            {"current_profile":"Global","profiles":[{"name":"China","git_url":"file:///china"},{"name":"Global"}]}
            """);
        Assert.Throws<InvalidDataException>(() => resolver.FindUpdatableApp(manifest));
        await Assert.ThrowsAsync<InvalidDataException>(() => resolver.CheckLatestReleaseAsync(manifest));

        File.WriteAllText(Path.Combine(dir, "pyappify-package.json"), """{"profile":"Global","version":"v1.0.0"}""");
        Assert.Throws<InvalidOperationException>(() => resolver.FindUpdatableApp(manifest));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => resolver.CheckLatestReleaseAsync(manifest));
        Assert.Contains("Global", error.Message);
    }

    [Fact]
    public async Task PlainPortableMarker_KeepsGitUpdatesAndDoesNotUseRootExe()
    {
        var (service, app, manifest, logs) = await CreateFixtureAsync();
        using var _ = logs;
        File.WriteAllText(Path.Combine(app.AppDir, "pyappify-portable.json"), "{}");
        File.WriteAllText(Path.Combine(app.InstallRoot, "demo.exe"), "custom");
        Assert.True(app.IsPortable);
        Assert.False(app.IsPackage);
        Assert.Null(app.ManagedLauncher);
        await service.UpdateAsync(manifest, app, "v1.0.1", null, CancellationToken.None);
        Assert.Equal("v1.0.1", app.ReadInstalledVersion());
        Assert.Equal("custom", File.ReadAllText(Path.Combine(app.InstallRoot, "demo.exe")));
    }

    [Fact]
    public async Task UpdateAsync_replaces_stale_repo_directory_without_HEAD()
    {
        var (service, app, manifest, logs) = await CreateFixtureAsync();
        using var _ = logs;

        // Simulate a leftover empty/incomplete repo directory without HEAD.
        Directory.CreateDirectory(app.RepoDir);
        File.WriteAllText(Path.Combine(app.RepoDir, "leftover.txt"), "stale");

        await service.UpdateAsync(manifest, app, "v1.0.1", progress: null, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(app.RepoDir, "HEAD")));
        Assert.False(File.Exists(Path.Combine(app.RepoDir, "leftover.txt")));
        Assert.Equal("v2", File.ReadAllText(Path.Combine(app.WorkingDir, "app.txt")).Trim());
        Assert.Equal("v1.0.1", PyAppifyUpdateService.ReadAppJson(app).CurrentVersion);
    }

    [Fact]
    public async Task UpdateAsync_replaces_stray_file_at_repo_path()
    {
        var (service, app, manifest, logs) = await CreateFixtureAsync();
        using var _ = logs;

        File.WriteAllText(app.RepoDir, "not a directory");

        await service.UpdateAsync(manifest, app, "v1.0.1", progress: null, CancellationToken.None);

        Assert.True(Directory.Exists(app.RepoDir));
        Assert.True(File.Exists(Path.Combine(app.RepoDir, "HEAD")));
        Assert.Equal("v2", File.ReadAllText(Path.Combine(app.WorkingDir, "app.txt")).Trim());
    }

    private async Task<(PyAppifyUpdateService Service, PyAppifyApp App, ScriptManifest Manifest, LogHubService Logs)> CreateFixtureAsync()
    {
        var originDir = Path.Combine(_tempRoot, "origin");
        Directory.CreateDirectory(originDir);

        await GitCli.CheckedAsync(originDir, new[] { "init", "--quiet" }, CancellationToken.None);
        await GitCli.CheckedAsync(originDir, new[] { "config", "user.email", "test@example.com" }, CancellationToken.None);
        await GitCli.CheckedAsync(originDir, new[] { "config", "user.name", "Test" }, CancellationToken.None);

        File.WriteAllText(Path.Combine(originDir, "app.txt"), "v1\n");
        await GitCli.CheckedAsync(originDir, new[] { "add", "app.txt" }, CancellationToken.None);
        await GitCli.CheckedAsync(originDir, new[] { "commit", "--quiet", "-m", "v1" }, CancellationToken.None);
        await GitCli.CheckedAsync(originDir, new[] { "tag", "v1.0.0" }, CancellationToken.None);

        File.WriteAllText(Path.Combine(originDir, "app.txt"), "v2\n");
        await GitCli.CheckedAsync(originDir, new[] { "add", "app.txt" }, CancellationToken.None);
        await GitCli.CheckedAsync(originDir, new[] { "commit", "--quiet", "-m", "v2" }, CancellationToken.None);
        await GitCli.CheckedAsync(originDir, new[] { "tag", "v1.0.1" }, CancellationToken.None);

        var installRoot = Path.Combine(_tempRoot, "install");
        var appDir = Path.Combine(installRoot, "data", "apps", "demo");
        var workingDir = Path.Combine(appDir, "working");
        Directory.CreateDirectory(workingDir);
        File.WriteAllText(Path.Combine(workingDir, "app.txt"), "v1\n");

        var gitUrl = new Uri(originDir).AbsoluteUri;
        File.WriteAllText(Path.Combine(appDir, "app.json"), $$"""
        {
          "current_version": "v1.0.0",
          "current_profile": "China",
          "profiles": [
            {
              "name": "China",
              "git_url": "{{gitUrl}}",
              "requirements": "",
              "pip_args": ""
            }
          ]
        }
        """);

        var logs = new LogHubService(new AppPaths(Path.Combine(_tempRoot, "logs")));
        var app = PyAppifyUpdateService.FindApp(installRoot)!;
        var manifest = new ScriptManifest { Id = "demo", Name = "Demo" };
        return (new PyAppifyUpdateService(logs), app, manifest, logs);
    }

    public void Dispose()
    {
        try { UninstallService.DeleteDirectoryAsync(_tempRoot, CancellationToken.None).GetAwaiter().GetResult(); } catch { }
    }
}

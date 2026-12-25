using System.Diagnostics;
using System.Net;
using System.Text;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class MirrorChyanTests
{
    private static ScriptManifest OkwwManifest() => new()
    {
        Id = "okww",
        Name = "OK-WW",
        Executable = "ok-ww.cmd",
        Source = new DownloadSource
        {
            Type = DownloadSourceType.MirrorChyan,
            ResourceId = "okww",
            Channel = "stable",
            PackageExtension = ".7z"
        }
    };

    [Fact]
    public void BuildLatestUrl_OmitsEmptyOsAndArch()
    {
        var url = MirrorChyanService.BuildLatestUrl(OkwwManifest().Source, "abc123", currentVersion: null);

        Assert.StartsWith("https://mirrorchyan.com/api/resources/okww/latest?", url);
        Assert.Contains("cdk=abc123", url);
        Assert.Contains("channel=stable", url);
        Assert.DoesNotContain("os=", url);
        Assert.DoesNotContain("arch=", url);
        Assert.DoesNotContain("current_version=", url);
    }

    [Fact]
    public async Task CheckLatest_MapsResponseToRelease()
    {
        const string body = """
            {"code":0,"msg":"success","data":{"version_name":"v3.8.18","version_number":380,
             "url":"https://mirrorchyan.com/api/resources/download/TOKEN","sha256":"ABCDEF",
             "channel":"stable","os":"","arch":"","filesize":217112261}}
            """;
        using var http = new HttpClient(new StubHandler(body));
        using var service = new MirrorChyanService(() => "cdk", http);

        var release = await service.CheckLatestReleaseAsync(OkwwManifest());

        Assert.Equal("v3.8.18", release.TagName);
        Assert.Equal("3.8.18", release.Version);
        Assert.Equal("okww-v3.8.18.7z", release.AssetName);
        Assert.Equal("https://mirrorchyan.com/api/resources/download/TOKEN", release.AssetDownloadUrl);
        Assert.Equal(217112261, release.AssetSizeBytes);
        Assert.Equal("ABCDEF", release.Sha256);
        Assert.False(release.IsPrerelease);
    }

    [Fact]
    public async Task CheckLatest_ReportsCdkErrors()
    {
        using var http = new HttpClient(new StubHandler("""{"code":7001,"msg":"expired","data":null}""", HttpStatusCode.Forbidden));
        using var service = new MirrorChyanService(() => "cdk", http);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckLatestReleaseAsync(OkwwManifest()));
        Assert.Contains("过期", ex.Message);
    }

    [Fact]
    public async Task CheckLatest_RequiresCdk()
    {
        using var http = new HttpClient(new StubHandler("{}"));
        using var service = new MirrorChyanService(() => null, http);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckLatestReleaseAsync(OkwwManifest()));
        Assert.Contains("CDK", ex.Message);
    }

    [Theory]
    [InlineData("incremental", true)]
    [InlineData("full", false)]
    [InlineData(null, false)]
    public async Task CheckLatest_ReadsUpdateType(string? updateType, bool incremental)
    {
        var type = updateType is null ? "" : $",\"update_type\":\"{updateType}\"";
        var body = "{\"code\":0,\"msg\":\"\",\"data\":{\"version_name\":\"v2.0.0\",\"url\":\"https://example.invalid/p.7z\",\"channel\":\"stable\",\"filesize\":10" + type + "}}";
        using var http = new HttpClient(new StubHandler(body));
        using var service = new MirrorChyanService(() => "cdk", http);

        var release = await service.CheckLatestReleaseAsync(OkwwManifest(), currentVersion: "v1.0.0");

        Assert.Equal(incremental, release.IsIncremental);
        Assert.Equal("v2.0.0", release.TagName);
    }

    [Fact]
    public async Task TryCheckIncremental_WorksForLocalManifestResolvedToMirrorChyan()
    {
        const string body = """
            {"code":0,"msg":"success","data":{"version_name":"v2.0.0","url":"https://example.invalid/inc.7z",
             "channel":"stable","filesize":10,"update_type":"incremental"}}
            """;
        using var http = new HttpClient(new StubHandler(body));
        using var mirror = new MirrorChyanService(() => "cdk", http);
        using var github = new GitHubReleaseService();
        var paths = new AppPaths(Path.GetTempPath());
        var logs = new LogHubService(paths);
        var resolver = new ReleaseResolverService(github, mirror, new GitCheckoutService(logs), new PyAppifyUpdateService(logs), paths);

        var mirrorSource = OkwwManifest().Source;
        var localManifest = new ScriptManifest
        {
            Id = "okww",
            Name = "OK-WW",
            Executable = "ok-ww.cmd",
            Source = new DownloadSource { Type = DownloadSourceType.Local },
            Sources = [mirrorSource]
        };
        var knownRelease = new ReleaseInfo
        {
            TagName = "v2.0.0",
            Version = "2.0.0",
            ResolvedSource = mirrorSource
        };

        var incremental = await resolver.TryCheckIncrementalReleaseAsync(localManifest, "v1.0.0", knownRelease: knownRelease);

        Assert.NotNull(incremental);
        Assert.True(incremental!.IsIncremental);
        Assert.Equal(DownloadSourceType.MirrorChyan, incremental.ResolvedSource?.Type);
    }

    [Fact]
    public void SanitizeLogMessage_RedactsCdkAndDownloadToken()
    {
        const string raw = "Failed GET https://mirrorchyan.com/api/resources/download/ABC123TOKEN?cdk=MY_SECRET_CDK&os=win";
        var sanitized = MirrorChyanService.SanitizeLogMessage(raw);

        Assert.DoesNotContain("ABC123TOKEN", sanitized);
        Assert.DoesNotContain("MY_SECRET_CDK", sanitized);
        Assert.Contains("/api/resources/download/[REDACTED]", sanitized);
        Assert.Contains("cdk=[REDACTED]", sanitized);
    }

    [Fact]
    public async Task ResolveForInstall_RefreshesStaleOrUntimestampedMirrorChyanUrl_AndReusesFreshOrGitHub()
    {
        var mirrorCalls = 0;
        using var mirrorHttp = new HttpClient(new FuncHandler(_ =>
        {
            mirrorCalls++;
            var body = $"{{\"code\":0,\"msg\":\"success\",\"data\":{{\"version_name\":\"v2.0.0\",\"url\":\"https://mirrorchyan.com/api/resources/download/FRESH_{mirrorCalls}\",\"channel\":\"stable\",\"filesize\":100}}}}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }));
        using var mirror = new MirrorChyanService(() => "cdk", mirrorHttp);
        using var github = new GitHubReleaseService();
        var paths = new AppPaths(Path.GetTempPath());
        using var logs = new LogHubService(paths);
        var resolver = new ReleaseResolverService(github, mirror, new GitCheckoutService(logs), new PyAppifyUpdateService(logs), paths);

        // 1. Fresh MirrorChyan release (< 2 min old) is reused without re-querying.
        var manifest = OkwwManifest();
        var fresh = new ReleaseInfo
        {
            TagName = "v2.0.0",
            Version = "2.0.0",
            AssetName = "okww-v2.0.0.7z",
            AssetDownloadUrl = "https://mirrorchyan.com/api/resources/download/REUSED_FRESH",
            FetchedAtUtc = DateTimeOffset.UtcNow
        };
        var resolvedFresh = await resolver.ResolveForInstallAsync(manifest, fresh);
        Assert.Equal("https://mirrorchyan.com/api/resources/download/REUSED_FRESH", resolvedFresh.AssetDownloadUrl);
        Assert.Equal(0, mirrorCalls);

        // 2. Stale MirrorChyan release (> 2 min old) is refreshed.
        var stale = new ReleaseInfo
        {
            TagName = "v2.0.0",
            Version = "2.0.0",
            AssetName = "okww-v2.0.0.7z",
            AssetDownloadUrl = "https://mirrorchyan.com/api/resources/download/EXPIRED",
            FetchedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-15)
        };
        var resolvedStale = await resolver.ResolveForInstallAsync(manifest, stale);
        Assert.Equal("https://mirrorchyan.com/api/resources/download/FRESH_1", resolvedStale.AssetDownloadUrl);
        Assert.NotNull(resolvedStale.FetchedAtUtc);
        Assert.Equal(1, mirrorCalls);

        // 3. Untimestamped cached release on a Local manifest resolved to MirrorChyan is refreshed.
        var localManifest = new ScriptManifest
        {
            Id = "okww",
            Name = "OK-WW",
            Executable = "ok-ww.cmd",
            Source = new DownloadSource { Type = DownloadSourceType.Local },
            Sources = [manifest.Source]
        };
        var untimestamped = new ReleaseInfo
        {
            TagName = "v2.0.0",
            Version = "2.0.0",
            AssetName = "okww-v2.0.0.7z",
            AssetDownloadUrl = "https://mirrorchyan.com/api/resources/download/OLD",
            ResolvedSource = manifest.Source
        };
        var resolvedLocal = await resolver.ResolveForInstallAsync(localManifest, untimestamped);
        Assert.Equal("https://mirrorchyan.com/api/resources/download/FRESH_2", resolvedLocal.AssetDownloadUrl);
        Assert.Equal(2, mirrorCalls);

        // 4. Cached GitHub release is reused regardless of age.
        var gitHubManifest = new ScriptManifest
        {
            Id = "gh-app",
            Name = "GH",
            Executable = "gh.exe",
            Source = new DownloadSource { Type = DownloadSourceType.GitHubRelease, Repo = "owner/repo" }
        };
        var oldGitHub = new ReleaseInfo
        {
            TagName = "v1.0.0",
            Version = "1.0.0",
            AssetName = "gh.zip",
            AssetDownloadUrl = "https://github.com/owner/repo/releases/download/v1.0.0/gh.zip",
            FetchedAtUtc = DateTimeOffset.UtcNow.AddHours(-5)
        };
        var resolvedGitHub = await resolver.ResolveForInstallAsync(gitHubManifest, oldGitHub);
        Assert.Same(oldGitHub, resolvedGitHub);
        Assert.Equal(2, mirrorCalls);
    }

    private sealed class FuncHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    /// <summary>
    /// Live check against the real API using the test-only CDK in the git-ignored
    /// mirrorchyan.local.json at the repo root. Does nothing when that file is absent.
    /// </summary>
    [Fact]
    public async Task Live_OkwwLatestRelease_HasDownloadUrl()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var cdkFile = Path.Combine(repoRoot, "mirrorchyan.local.json");
        if (!File.Exists(cdkFile))
            return;

        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(cdkFile));
        var cdk = doc.RootElement.GetProperty("cdk").GetString();

        using var service = new MirrorChyanService(() => cdk);
        var release = await service.CheckLatestReleaseAsync(OkwwManifest());

        Assert.StartsWith("v", release.TagName);
        Assert.StartsWith("https://", release.AssetDownloadUrl);
        Assert.False(string.IsNullOrWhiteSpace(release.Sha256));
        Assert.True(release.AssetSizeBytes > 0);
    }

    [Fact]
    public async Task JobObject_TracksChildrenAfterLauncherExits()
    {
        // A launcher that starts a child and exits immediately, like ok-ww.cmd.
        using var job = new JobObject();
        var psi = new ProcessStartInfo("cmd.exe", "/c start \"\" /b ping -n 3 127.0.0.1 >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var launcher = Process.Start(psi)!;
        job.AssignProcess(launcher);
        await launcher.WaitForExitAsync();

        Assert.True(job.ActiveProcessCount > 0);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var left = await job.WaitForScriptProcessesExitAsync(gameProcess: null, cts.Token);
        Assert.Empty(left);
        Assert.Equal(0, job.ActiveProcessCount);
    }

    private sealed class StubHandler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class AppUpdateTests : IDisposable
{
    private readonly string _root;
    private readonly string _app;
    private readonly string _payload;

    public AppUpdateTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        _app = Path.Combine(_root, "app");
        _payload = Path.Combine(_root, "payload");
        Directory.CreateDirectory(_app);
        Directory.CreateDirectory(_payload);
    }

    private static void Write(string dir, string rel, string content)
    {
        var path = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static void WriteManifest(string dir, params string[] files)
    {
        var manifest = new AppFileManifest
        {
            Version = "1.0.0",
            Files = files.Select(f => new AppFileEntry { Path = f }).ToList()
        };
        File.WriteAllText(Path.Combine(dir, AppUpdateService.FileManifestName), JsonSerializer.Serialize(manifest));
    }

    [Theory]
    [InlineData("1.2.4", "1.2.3", 1)]
    [InlineData("v1.10.0", "1.9.9", 1)]
    [InlineData("1.2.3", "v1.2.3", 0)]
    [InlineData("1.2.3", "1.2.3-beta.1", 1)]
    [InlineData("1.2.3-beta.2", "1.2.3-beta.1", 1)]
    [InlineData("1.2.3+abc", "1.2.3", 0)]
    [InlineData("garbage", "0.0.1", -1)]
    public void CompareVersions_OrdersSemanticVersions(string a, string b, int expected)
    {
        Assert.Equal(expected, Math.Sign(AppUpdateService.CompareVersions(a, b)));
    }

    [Theory]
    [InlineData("2.6.2", "2.3.3", false)]
    [InlineData("v2.6.2", "2.3.3", false)]
    [InlineData("2.3.3", "2.6.2", true)]
    [InlineData("2.6.2", "v2.6.2", false)]
    [InlineData("1.2.3-beta.1", "1.2.3", true)]
    [InlineData("1.2.3", "1.2.3-beta.1", false)]
    [InlineData(null, "1.0.0", true)]
    [InlineData("", "1.0.0", true)]
    [InlineData("1.0.0", null, false)]
    [InlineData("abc1234", "def5678", true)]
    [InlineData("abc1234", "abc1234", false)]
    public void IsUpdateAvailable_DoesNotOfferDowngrades(string? installed, string? latest, bool expected)
    {
        Assert.Equal(expected, AppUpdateService.IsUpdateAvailable(installed, latest));
    }

    [Fact]
    public void ApplyUpdate_ReplacesAddsAndRemovesFiles_AndKeepsUserData()
    {
        Write(_app, "ScriptManager.App.exe", "old exe");
        Write(_app, "Old.dll", "dropped in new version");
        Write(_app, "scripts/okww.json", "old manifest");
        Write(_app, "state.json", "user state");
        Write(_app, "installed/okww/ok-ww.exe", "user project");
        Write(_app, "NotInManifest.txt", "unknown file, left alone");
        WriteManifest(_app, "ScriptManager.App.exe", "Old.dll", "scripts/okww.json", "state.json", "installed/okww/ok-ww.exe");

        Write(_payload, "ScriptManager.App.exe", "new exe");
        Write(_payload, "New.dll", "new");
        Write(_payload, "scripts/okww.json", "new manifest");
        Write(_payload, "state.json", "must not overwrite");
        WriteManifest(_payload, "ScriptManager.App.exe", "New.dll", "scripts/okww.json");

        // Simulate a loaded file: rename must still work while it is open with delete sharing.
        using (new FileStream(Path.Combine(_app, "ScriptManager.App.exe"), FileMode.Open, FileAccess.Read,
                   FileShare.Read | FileShare.Delete))
        {
            AppUpdateService.ApplyUpdate(_payload, _app);
        }

        Assert.Equal("new exe", File.ReadAllText(Path.Combine(_app, "ScriptManager.App.exe")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(_app, "New.dll")));
        Assert.Equal("new manifest", File.ReadAllText(Path.Combine(_app, "scripts/okww.json")));
        Assert.False(File.Exists(Path.Combine(_app, "Old.dll")));
        Assert.Equal("user state", File.ReadAllText(Path.Combine(_app, "state.json")));
        Assert.Equal("user project", File.ReadAllText(Path.Combine(_app, "installed/okww/ok-ww.exe")));
        Assert.True(File.Exists(Path.Combine(_app, "NotInManifest.txt")));
        Assert.Contains("New.dll", File.ReadAllText(Path.Combine(_app, AppUpdateService.FileManifestName)));

        Assert.True(File.Exists(Path.Combine(_app, "ScriptManager.App.exe.old")));
        AppUpdateService.CleanupAfterUpdate(_app);
        Assert.False(File.Exists(Path.Combine(_app, "ScriptManager.App.exe.old")));
        Assert.False(File.Exists(Path.Combine(_app, "Old.dll.old")));
        Assert.False(File.Exists(Path.Combine(_app, AppUpdateService.CleanupListName)));
    }

    private static string Sha256(string text)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static void WriteHashedManifest(string dir, params (string Path, string Content)[] files)
    {
        var manifest = new AppFileManifest
        {
            Version = "1.1.0",
            Files = files.Select(f => new AppFileEntry { Path = f.Path, Sha256 = Sha256(f.Content) }).ToList()
        };
        File.WriteAllText(Path.Combine(dir, AppUpdateService.FileManifestName), JsonSerializer.Serialize(manifest));
    }

    [Fact]
    public void UpdatePackage_WithOnlyChangedFiles_KeepsUnchangedAndRemovesDropped()
    {
        // Installed 1.0.0: runtime (unchanged in 1.1.0), app exe (changed), Dropped.dll (gone in 1.1.0).
        Write(_app, "coreclr.dll", "runtime");
        Write(_app, "ScriptManager.App.exe", "exe 1.0");
        Write(_app, "Dropped.dll", "old");
        WriteManifest(_app, "coreclr.dll", "ScriptManager.App.exe", "Dropped.dll");

        // Update package for 1.1.0: only the changed exe and the full file list.
        Write(_payload, "ScriptManager.App.exe", "exe 1.1");
        WriteHashedManifest(_payload, ("coreclr.dll", "runtime"), ("ScriptManager.App.exe", "exe 1.1"));

        Assert.Empty(AppUpdateService.FindMissingFiles(_payload, _app));
        AppUpdateService.ApplyUpdate(_payload, _app);

        Assert.Equal("runtime", File.ReadAllText(Path.Combine(_app, "coreclr.dll")));
        Assert.Equal("exe 1.1", File.ReadAllText(Path.Combine(_app, "ScriptManager.App.exe")));
        Assert.False(File.Exists(Path.Combine(_app, "Dropped.dll")));
    }

    [Fact]
    public void FindMissingFiles_ReportsFilesTheInstalledCopyLacksOrHasInAnotherVersion()
    {
        // The user skipped a release that upgraded Avalonia: the update package does not carry it.
        Write(_app, "Avalonia.Base.dll", "avalonia 11");
        Write(_app, "ScriptManager.App.exe", "exe 1.0");
        Write(_payload, "ScriptManager.App.exe", "exe 1.2");
        WriteHashedManifest(_payload,
            ("Avalonia.Base.dll", "avalonia 12"),
            ("NewLib.dll", "new"),
            ("ScriptManager.App.exe", "exe 1.2"));

        var missing = AppUpdateService.FindMissingFiles(_payload, _app);

        Assert.Equal(new[] { "Avalonia.Base.dll", "NewLib.dll" }, missing.OrderBy(m => m));
    }

    [Fact]
    public void FindMissingFiles_RejectsPayloadWithoutFileList()
    {
        Write(_payload, "ScriptManager.App.exe", "exe");
        Assert.Equal(new[] { AppUpdateService.FileManifestName }, AppUpdateService.FindMissingFiles(_payload, _app));
    }

    [Fact]
    public void ApplyUpdate_RollsBackEverything_WhenAFileCannotBeReplaced()
    {
        Write(_app, "A.dll", "old a");
        Write(_app, "B.dll", "old b");
        Write(_payload, "A.dll", "new a");
        Write(_payload, "B.dll", "new b");
        Write(_payload, "C.dll", "new c");

        // Opened without delete sharing: it cannot be renamed, so the update must fail.
        var locked = new[] { "A.dll", "B.dll" }
            .Select(n => Path.Combine(_app, n))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Last();
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => AppUpdateService.ApplyUpdate(_payload, _app));
        }

        Assert.Equal("old a", File.ReadAllText(Path.Combine(_app, "A.dll")));
        Assert.Equal("old b", File.ReadAllText(Path.Combine(_app, "B.dll")));
        Assert.False(File.Exists(Path.Combine(_app, "A.dll.old")));
        Assert.False(File.Exists(Path.Combine(_app, AppUpdateService.CleanupListName)));
    }

    [Fact]
    public void ExtractChangelogNotes_ReturnsSectionsNewerThanCurrent()
    {
        const string changelog = """
            # 更新日志

            说明文字

            ## v1.3.0 (2026-12-10)
            - 新功能 C

            ## v1.2.0 (2026-12-01)
            - 新功能 B

            ## v1.1.0 (2026-11-28)
            - 新功能 A
            """;

        var notes = AppUpdateService.ExtractChangelogNotes(changelog, "1.1.0", "1.3.0");

        Assert.Contains("## v1.3.0 (2026-12-10)", notes);
        Assert.Contains("新功能 C", notes);
        Assert.Contains("新功能 B", notes);
        Assert.DoesNotContain("新功能 A", notes);
        Assert.DoesNotContain("说明文字", notes);
        Assert.True(notes.IndexOf("新功能 C", StringComparison.Ordinal) < notes.IndexOf("新功能 B", StringComparison.Ordinal));
    }

    [Fact]
    public void ExtractReleaseBodyNotes_TakesChineseSection()
    {
        const string body = """
            ### 更新日志 (中文)

            - 修复 A

            ### Changelog (English)

            - Fixed A

            ### 下载 / Downloads
            """;

        Assert.Equal("- 修复 A", AppUpdateService.ExtractReleaseBodyNotes(body));
    }

    [Fact]
    public async Task CheckForUpdate_UsesMirrorChyanFirstWithoutSpendingCdkQuota()
    {
        Uri? mirrorRequest = null;
        var gitHubCalled = false;
        const string mirrorBody = """
            {"code":0,"msg":"success","data":{"version_name":"v0.1.6","version_number":3,
             "channel":"stable","os":"windows","arch":"",
             "release_note":"### 更新日志 (中文)\n\n- Mirror酱 更新\n\n### 下载 / Downloads"}}
            """;
        using var mirrorHttp = new HttpClient(new FuncHandler(req =>
        {
            mirrorRequest = req.RequestUri;
            return JsonResponse(mirrorBody);
        }));
        using var gitHubHttp = new HttpClient(new FuncHandler(_ =>
        {
            gitHubCalled = true;
            throw new InvalidOperationException("GitHub should not be called when MirrorChyan succeeds.");
        }));

        using var mirror = new MirrorChyanService(() => "test-cdk", mirrorHttp);
        using var gitHub = new GitHubReleaseService(gitHubHttp);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, gitHubHttp);

        var update = await updater.CheckForUpdateAsync("0.1.4");

        Assert.NotNull(update);
        Assert.False(gitHubCalled);
        Assert.NotNull(mirrorRequest);
        Assert.Contains("/ok-manager/latest?", mirrorRequest!.AbsoluteUri);
        Assert.Contains("cdk=&", mirrorRequest.Query);
        Assert.DoesNotContain("test-cdk", mirrorRequest.AbsoluteUri);
        Assert.Contains("os=win", mirrorRequest.Query);
        Assert.DoesNotContain("arch=", mirrorRequest.Query);
        Assert.Contains("current_version=v0.1.4", mirrorRequest.Query);
        Assert.Equal("0.1.6", update!.Version);
        Assert.Equal("v0.1.6", update.TagName);
        Assert.Equal("Mirror酱", update.SourceLabel);
        Assert.Equal("- Mirror酱 更新", update.Notes);
        Assert.True(update.ResolvesFromMirrorChyan);
        Assert.True(update.CanApply);
        Assert.Equal("0.1.4", update.CurrentVersion);
        // Download URL is deferred until DownloadAsync so startup checks do not spend quota or cache expiring links.
        Assert.Null(update.UpdatePackage);
        Assert.Null(update.FullPackage);
        Assert.Equal(0, update.DownloadSize);
    }

    [Fact]
    public async Task ValidateMirrorChyanCdk_TakesMirrorChyansIncrementalPackageAsAnUpdatePackage()
    {
        const string mirrorBody = """
            {"code":0,"msg":"success","data":{"version_name":"v0.1.6","version_number":3,
             "url":"https://mirrorchyan.com/api/resources/download/INC","sha256":"ABCDEF",
             "update_type":"incremental","filesize":1234,"release_note":""}}
            """;
        using var mirrorHttp = new HttpClient(new FuncHandler(_ => JsonResponse(mirrorBody)));
        using var gitHubHttp = new HttpClient(new FuncHandler(_ => throw new InvalidOperationException("no GitHub")));
        using var mirror = new MirrorChyanService(() => "test-cdk", mirrorHttp);
        using var gitHub = new GitHubReleaseService(gitHubHttp);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, gitHubHttp);

        var update = await updater.ValidateMirrorChyanCdkAsync("test-cdk", "0.1.4");

        Assert.NotNull(update!.UpdatePackage);
        Assert.Null(update.FullPackage);
        Assert.False(update.UpdatePackage!.CanRangeRead);
        Assert.False(update.SizeIsUpperBound);
        Assert.Equal(1234, update.DownloadSize);
        Assert.NotNull(update.MirrorChyanUrlFetchedAtUtc);
    }

    [Fact]
    public async Task CheckForUpdate_ReturnsNullWhenMirrorChyanSaysAlreadyLatest()
    {
        var gitHubCalled = false;
        const string mirrorBody = """
            {"code":0,"msg":"current version is latest","data":{"version_name":"v0.1.5","version_number":2,
             "url":null,"sha256":null,"channel":"stable","os":"windows","arch":"","filesize":null}}
            """;
        using var mirrorHttp = new HttpClient(new FuncHandler(_ => JsonResponse(mirrorBody)));
        using var gitHubHttp = new HttpClient(new FuncHandler(_ =>
        {
            gitHubCalled = true;
            throw new InvalidOperationException("GitHub should not be called when MirrorChyan reports latest.");
        }));

        using var mirror = new MirrorChyanService(() => "test-cdk", mirrorHttp);
        using var gitHub = new GitHubReleaseService(gitHubHttp);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, gitHubHttp);

        var update = await updater.CheckForUpdateAsync("0.1.5");

        Assert.Null(update);
        Assert.False(gitHubCalled);
    }

    [Fact]
    public async Task CheckForUpdate_FallsBackToGitHubWhenMirrorChyanFails()
    {
        const string gitHubBody = """
            {"tag_name":"v0.1.6","html_url":"https://github.com/ok-oldking/ok-manager/releases/tag/v0.1.6",
             "body":"### 更新日志 (中文)\n\n- GitHub 回退","prerelease":false,"draft":false,
             "assets":[{"name":"OK-Manager-v0.1.6-update.7z","browser_download_url":"https://github.com/dl/update.7z","size":12345}]}
            """;
        using var mirrorHttp = new HttpClient(new FuncHandler(_ =>
            JsonResponse("""{"code":7001,"msg":"expired","data":null}""", HttpStatusCode.Forbidden)));
        using var gitHubHttp = new HttpClient(new FuncHandler(req =>
            req.RequestUri!.Host == "raw.githubusercontent.com"
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : JsonResponse(gitHubBody)));

        using var mirror = new MirrorChyanService(() => "expired-cdk", mirrorHttp);
        using var gitHub = new GitHubReleaseService(gitHubHttp);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, gitHubHttp);

        var update = await updater.CheckForUpdateAsync("0.1.5");

        Assert.NotNull(update);
        Assert.Equal("GitHub", update!.SourceLabel);
        Assert.Equal("0.1.6", update.Version);
        Assert.Equal("https://github.com/dl/update.7z", update.UpdatePackage!.Url);
    }

    [Fact]
    public async Task CheckForUpdate_SkipsMirrorChyanWhenNoCdkSet()
    {
        var mirrorCalled = false;
        const string gitHubBody = """
            {"tag_name":"v0.1.6","html_url":"https://github.com/ok-oldking/ok-manager/releases/tag/v0.1.6",
             "body":"### 更新日志 (中文)\n\n- GitHub 直连","prerelease":false,"draft":false,
             "assets":[{"name":"OK-Manager-v0.1.6-update.7z","browser_download_url":"https://github.com/dl/update.7z","size":12345}]}
            """;
        using var mirrorHttp = new HttpClient(new FuncHandler(_ =>
        {
            mirrorCalled = true;
            throw new InvalidOperationException("MirrorChyan should not be called without CDK.");
        }));
        using var gitHubHttp = new HttpClient(new FuncHandler(req =>
            req.RequestUri!.Host == "raw.githubusercontent.com"
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : JsonResponse(gitHubBody)));

        using var mirror = new MirrorChyanService(() => null, mirrorHttp);
        using var gitHub = new GitHubReleaseService(gitHubHttp);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, gitHubHttp);

        var update = await updater.CheckForUpdateAsync("0.1.5");

        Assert.NotNull(update);
        Assert.False(mirrorCalled);
        Assert.Equal("GitHub", update!.SourceLabel);
    }

    [Fact]
    public async Task ValidateMirrorChyanCdk_UsesCandidateCdkAndReturnsUpdate()
    {
        Uri? capturedUri = null;
        const string mirrorBody = """
            {"code":0,"msg":"success","data":{"version_name":"v0.2.0","version_number":20,
             "url":"https://mirrorchyan.com/api/resources/download/TOKEN","sha256":"ABCDEF",
             "channel":"stable","filesize":54321,"release_note":"- MirrorChyan update"}}
            """;
        using var mirrorHttp = new HttpClient(new FuncHandler(req =>
        {
            capturedUri = req.RequestUri;
            return JsonResponse(mirrorBody);
        }));
        using var gitHubHttp = new HttpClient(new FuncHandler(_ =>
            throw new InvalidOperationException("GitHub should not be called during CDK validation.")));

        using var mirror = new MirrorChyanService(() => "old-stored-cdk", mirrorHttp);
        using var gitHub = new GitHubReleaseService(gitHubHttp);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, gitHubHttp);

        var update = await updater.ValidateMirrorChyanCdkAsync("  candidate-cdk  ", "0.1.5");

        Assert.NotNull(capturedUri);
        Assert.Contains("/api/resources/ok-manager/latest?", capturedUri!.AbsoluteUri);
        Assert.Contains("cdk=candidate-cdk", capturedUri.Query);
        Assert.NotNull(update);
        Assert.Equal("Mirror酱", update!.SourceLabel);
        Assert.Equal("0.2.0", update.Version);
    }

    [Fact]
    public async Task ValidateMirrorChyanCdk_ReturnsNullWhenUpToDate()
    {
        const string mirrorBody = """
            {"code":0,"msg":"success","data":{"version_name":"v0.2.0","version_number":20,
             "url":"","channel":"stable"}}
            """;
        using var mirrorHttp = new HttpClient(new FuncHandler(_ => JsonResponse(mirrorBody)));
        using var gitHubHttp = new HttpClient(new FuncHandler(_ =>
            throw new InvalidOperationException("GitHub should not be called during CDK validation.")));

        using var mirror = new MirrorChyanService(() => null, mirrorHttp);
        using var gitHub = new GitHubReleaseService(gitHubHttp);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, gitHubHttp);

        var update = await updater.ValidateMirrorChyanCdkAsync("valid-cdk", "0.2.0");

        Assert.Null(update);
    }

    [Fact]
    public async Task ValidateMirrorChyanCdk_ThrowsOnInvalidCdkWithoutGitHubFallback()
    {
        using var mirrorHttp = new HttpClient(new FuncHandler(_ =>
            JsonResponse("""{"code":7002,"msg":"invalid cdk","data":null}""", HttpStatusCode.Forbidden)));
        using var gitHubHttp = new HttpClient(new FuncHandler(_ =>
            throw new InvalidOperationException("GitHub should not be called during CDK validation.")));

        using var mirror = new MirrorChyanService(() => null, mirrorHttp);
        using var gitHub = new GitHubReleaseService(gitHubHttp);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, gitHubHttp);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => updater.ValidateMirrorChyanCdkAsync("bad-cdk", "0.1.5"));

        Assert.Contains("无效", ex.Message);
    }

    [Fact]
    public async Task ValidateMirrorChyanCdk_ThrowsWhenNewerVersionHasNoDownloadUrl()
    {
        const string mirrorBody = """
            {"code":0,"msg":"success","data":{"version_name":"v0.2.0","version_number":20,
             "url":"","channel":"stable"}}
            """;
        using var mirrorHttp = new HttpClient(new FuncHandler(_ => JsonResponse(mirrorBody)));
        using var gitHubHttp = new HttpClient(new FuncHandler(_ =>
            throw new InvalidOperationException("GitHub should not be called during CDK validation.")));

        using var mirror = new MirrorChyanService(() => null, mirrorHttp);
        using var gitHub = new GitHubReleaseService(gitHubHttp);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, gitHubHttp);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => updater.ValidateMirrorChyanCdkAsync("bad-cdk", "0.1.5"));

        Assert.Contains("CDK", ex.Message);
    }

    [Fact]
    public async Task ValidateMirrorChyanCdk_RejectsEmptyCdk()
    {
        using var mirrorHttp = new HttpClient(new FuncHandler(_ =>
            throw new InvalidOperationException("HTTP should not be called for empty CDK.")));
        using var gitHubHttp = new HttpClient(new FuncHandler(_ =>
            throw new InvalidOperationException("GitHub should not be called.")));

        using var mirror = new MirrorChyanService(() => null, mirrorHttp);
        using var gitHub = new GitHubReleaseService(gitHubHttp);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, gitHubHttp);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => updater.ValidateMirrorChyanCdkAsync("   ", "0.1.5"));

        Assert.Contains("CDK", ex.Message);
    }

    /// <summary>
    /// Live check against MirrorChyan for OK-Manager itself using mirrorchyan.local.json at the repo root.
    /// Does nothing when that file is absent.
    /// </summary>
    [Fact]
    public async Task Live_AppUpdate_ResolvesFromMirrorChyan()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var cdkFile = Path.Combine(repoRoot, "mirrorchyan.local.json");
        if (!File.Exists(cdkFile))
            return;

        using var doc = JsonDocument.Parse(File.ReadAllText(cdkFile));
        var cdk = doc.RootElement.GetProperty("cdk").GetString();

        using var mirror = new MirrorChyanService(() => cdk);
        using var gitHub = new GitHubReleaseService();
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror);

        var update = await updater.CheckForUpdateAsync("0.1.0");

        Assert.NotNull(update);
        Assert.Equal("Mirror酱", update!.SourceLabel);
        Assert.StartsWith("v", update.TagName);
        Assert.True(update.ResolvesFromMirrorChyan);
        Assert.True(update.CanApply);
        Assert.False(string.IsNullOrWhiteSpace(update.Notes));

        var validated = await updater.ValidateMirrorChyanCdkAsync(cdk, "0.1.0");
        Assert.NotNull(validated);
        var package = validated!.UpdatePackage ?? validated.FullPackage;
        Assert.NotNull(package);
        Assert.StartsWith("https://", package!.Url);
        Assert.False(string.IsNullOrWhiteSpace(package.Sha256));
        Assert.True(package.Size > 0);

        // Passing the latest version back should report already up to date (null).
        var upToDate = await updater.CheckForUpdateAsync(update.Version);
        Assert.Null(upToDate);
    }

    /// <summary>A full zip the way tools/build-release.ps1 builds one: entries compressed one by one, app-files.json last.</summary>
    private static byte[] BuildFullZip(Dictionary<string, string> files, string version)
    {
        var manifest = new AppFileManifest
        {
            Version = version,
            Files = files.Select(f => new AppFileEntry
            {
                Path = f.Key,
                Size = Encoding.UTF8.GetByteCount(f.Value),
                Sha256 = Sha256Of(f.Value)
            }).ToList()
        };
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files.Append(new(AppUpdateService.FileManifestName, JsonSerializer.Serialize(manifest))))
            {
                using var entry = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        }
        return buffer.ToArray();
    }

    private static string Sha256Of(string text)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>Installs <paramref name="files"/> into the app folder with a file list, as an install has.</summary>
    private void Install(Dictionary<string, string> files)
    {
        foreach (var (name, content) in files) Write(_app, name, content);
        var manifest = new AppFileManifest
        {
            Version = "1.0.0",
            Files = files.Select(f => new AppFileEntry { Path = f.Key, Size = f.Value.Length, Sha256 = Sha256Of(f.Value) }).ToList()
        };
        File.WriteAllText(Path.Combine(_app, AppUpdateService.FileManifestName), JsonSerializer.Serialize(manifest));
    }

    /// <summary>Serves <paramref name="body"/>, answering Range requests the way GitHub's download CDN does (or not).</summary>
    private static HttpResponseMessage Serve(HttpRequestMessage request, byte[] body, bool ranges, List<string> log)
    {
        var range = request.Headers.Range?.Ranges.FirstOrDefault();
        log.Add(range is null ? "whole" : $"{range.From}-{range.To}");
        if (!ranges || range?.From is not { } from)
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        var to = Math.Min(range.To ?? body.Length - 1, body.Length - 1);
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
        {
            Content = new ByteArrayContent(body[(int)from..(int)(to + 1)])
        };
        response.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, body.Length);
        return response;
    }

    private static readonly Dictionary<string, string> OldFiles = new()
    {
        ["ScriptManager.App.exe"] = "app v1",
        ["agent/ScriptManager.Agent.exe"] = "agent v1",
        ["runtime/big.dll"] = new string('r', 200_000),
        ["dropped.dll"] = "gone in v2"
    };

    private static readonly Dictionary<string, string> NewFiles = new()
    {
        ["ScriptManager.App.exe"] = "app v2",
        ["agent/ScriptManager.Agent.exe"] = "agent v1",
        ["runtime/big.dll"] = new string('r', 200_000),
        ["added.dll"] = "new in v2"
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DownloadAsync_ReadsOnlyTheChangedFilesOutOfTheFullZip_OrAllOfItWithoutRanges(bool serverDoesRanges)
    {
        Install(OldFiles);
        var zip = BuildFullZip(NewFiles, "2.0.0");
        var requests = new List<string>();
        using var http = new HttpClient(new FuncHandler(req => Serve(req, zip, serverDoesRanges, requests)));
        using var gitHub = new GitHubReleaseService(http);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, httpClient: http);
        var logs = new List<string>();
        updater.Log = logs.Add;

        var update = new AppUpdateInfo
        {
            Version = "2.0.0",
            TagName = "v2.0.0",
            SourceLabel = "GitHub",
            FullPackage = new AppUpdatePackage("OK-Manager-v2.0.0-full.zip", "https://example.invalid/full.zip", zip.Length, null, CanRangeRead: true)
        };
        var payload = await updater.DownloadAsync(update, _app);
        AppUpdateService.ApplyUpdate(payload, _app);

        Assert.Equal("app v2", File.ReadAllText(Path.Combine(_app, "ScriptManager.App.exe")));
        Assert.Equal("new in v2", File.ReadAllText(Path.Combine(_app, "added.dll")));
        Assert.False(File.Exists(Path.Combine(_app, "dropped.dll")));
        Assert.Equal(200_000, new FileInfo(Path.Combine(_app, "runtime", "big.dll")).Length);
        if (serverDoesRanges)
        {
            // Open (0-0), the index at the end, then the changed files: never the whole package.
            Assert.DoesNotContain("whole", requests);
            Assert.False(Directory.Exists(Path.Combine(payload, "runtime")));
            Assert.Contains(logs, l => l.Contains("2/4"));
        }
        else
        {
            Assert.Contains("whole", requests);
            Assert.Contains(logs, l => l.Contains("full.zip"));
        }
    }

    [Fact]
    public async Task DownloadAsync_FallsBackToGitHub_WhenMirrorChyansIncrementalPackageIsForAnotherVersion()
    {
        Install(OldFiles);
        // Mirror酱 built this package against the files of v1 as released, but this install's big.dll differs
        // (say, a hand-replaced file), so the package alone would not give the new version.
        File.WriteAllText(Path.Combine(_app, "runtime", "big.dll"), "a different build");
        var fullZip = BuildFullZip(NewFiles, "2.0.0");
        var incrementalWithFullList = RebuildWithManifest(new() { ["ScriptManager.App.exe"] = "app v2", ["changes.json"] = "{}" }, NewFiles);

        var mirrorRequests = new List<string>();
        var requests = new List<string>();
        const string release = """
            {"tag_name":"v2.0.0","name":"v2.0.0","html_url":"https://github.com/x/y","prerelease":false,"draft":false,
             "assets":[{"name":"OK-Manager-v2.0.0-full.zip","browser_download_url":"https://github.com/dl/full.zip","size":1}]}
            """;
        using var http = new HttpClient(new FuncHandler(req => req.RequestUri!.AbsoluteUri switch
        {
            var u when u.Contains("/releases") => JsonResponse(release),
            var u when u.Contains("mirror") => Serve(req, incrementalWithFullList, ranges: true, mirrorRequests),
            _ => Serve(req, fullZip, ranges: true, requests)
        }));
        using var gitHub = new GitHubReleaseService(http);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, httpClient: http);

        var update = new AppUpdateInfo
        {
            Version = "2.0.0",
            TagName = "v2.0.0",
            SourceLabel = "Mirror酱",
            UpdatePackage = new AppUpdatePackage("OK-Manager-v2.0.0-mirror-update.zip", "https://mirror.invalid/inc", incrementalWithFullList.Length, null)
        };
        var payload = await updater.DownloadAsync(update, _app);
        AppUpdateService.ApplyUpdate(payload, _app);

        Assert.Equal(new string('r', 200_000), File.ReadAllText(Path.Combine(_app, "runtime", "big.dll")));
        Assert.Equal("app v2", File.ReadAllText(Path.Combine(_app, "ScriptManager.App.exe")));
        Assert.Equal("whole", Assert.Single(mirrorRequests));
        Assert.NotEmpty(requests);
        Assert.DoesNotContain("whole", requests);
    }

    [Theory]
    [InlineData("full")]
    [InlineData("incremental")]
    public async Task DownloadAsync_FetchesMirrorChyanPackageOnceWithoutRanges(string updateType)
    {
        Install(OldFiles);
        var package = updateType == "full"
            ? BuildFullZip(NewFiles, "2.0.0")
            : RebuildWithManifest(
                new() { ["ScriptManager.App.exe"] = "app v2", ["added.dll"] = "new in v2", ["changes.json"] = "{\"deleted\":[\"dropped.dll\"]}" },
                NewFiles);
        const string url = "https://mirrorchyan.com/api/resources/download/TOKEN";
        var mirrorQueries = new List<string>();
        var requests = new List<string>();
        using var http = new HttpClient(new FuncHandler(req =>
        {
            Assert.Equal(url, req.RequestUri!.AbsoluteUri);
            Assert.Equal(HttpMethod.Get, req.Method);
            return Serve(req, package, ranges: true, requests);
        }));
        using var mirrorHttp = new HttpClient(new FuncHandler(req =>
        {
            mirrorQueries.Add(req.RequestUri!.Query);
            var hasCdk = req.RequestUri.Query.Contains("cdk=test-cdk", StringComparison.Ordinal);
            return JsonResponse(JsonSerializer.Serialize(new
            {
                code = 0,
                data = hasCdk
                    ? new { version_name = "v2.0.0", url = (string?)url, update_type = (string?)updateType, filesize = (long?)package.Length }
                    : new { version_name = "v2.0.0", url = (string?)null, update_type = (string?)null, filesize = (long?)null }
            }));
        }));
        using var mirror = new MirrorChyanService(() => "test-cdk", mirrorHttp);
        using var gitHub = new GitHubReleaseService(http);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, http);

        var update = await updater.CheckForUpdateAsync("1.0.0");
        Assert.NotNull(update);
        Assert.Single(mirrorQueries);
        Assert.Contains("cdk=&", mirrorQueries[0]);
        Assert.Empty(requests);
        var payload = await updater.DownloadAsync(update, _app);
        Assert.Equal(2, mirrorQueries.Count);
        Assert.Contains("cdk=test-cdk", mirrorQueries[1]);
        Assert.Equal("whole", Assert.Single(requests));
        AppUpdateService.ApplyUpdate(payload, _app);

        Assert.Equal("app v2", File.ReadAllText(Path.Combine(_app, "ScriptManager.App.exe")));
        Assert.False(File.Exists(Path.Combine(_app, "dropped.dll")));
        Assert.False(File.Exists(Path.Combine(_app, "changes.json")));
    }

    [Fact]
    public async Task DownloadAsync_RefreshesStaleCachedMirrorChyanUrlBeforeDownloading()
    {
        Install(OldFiles);
        var package = BuildFullZip(NewFiles, "2.0.0");
        const string staleUrl = "https://mirrorchyan.com/api/resources/download/STALE_TOKEN";
        const string freshUrl = "https://mirrorchyan.com/api/resources/download/FRESH_TOKEN";
        var downloadUrls = new List<string>();
        var mirrorCalls = 0;

        using var http = new HttpClient(new FuncHandler(req =>
        {
            downloadUrls.Add(req.RequestUri!.AbsoluteUri);
            if (req.RequestUri.AbsoluteUri == staleUrl)
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            return Serve(req, package, ranges: false, new List<string>());
        }));
        using var mirrorHttp = new HttpClient(new FuncHandler(_ =>
        {
            mirrorCalls++;
            return JsonResponse(JsonSerializer.Serialize(new
            {
                code = 0,
                data = new { version_name = "v2.0.0", url = freshUrl, update_type = "full", filesize = package.Length }
            }));
        }));
        using var mirror = new MirrorChyanService(() => "test-cdk", mirrorHttp);
        using var gitHub = new GitHubReleaseService(http);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, http);

        var staleUpdate = new AppUpdateInfo
        {
            Version = "2.0.0",
            TagName = "v2.0.0",
            SourceLabel = "Mirror酱",
            ResolvesFromMirrorChyan = true,
            CurrentVersion = "1.0.0",
            MirrorChyanUrlFetchedAtUtc = DateTimeOffset.UtcNow.AddHours(-2),
            FullPackage = new AppUpdatePackage("OK-Manager-v2.0.0-full.zip", staleUrl, package.Length, null)
        };

        var payload = await updater.DownloadAsync(staleUpdate, _app);
        AppUpdateService.ApplyUpdate(payload, _app);

        Assert.Equal(1, mirrorCalls);
        Assert.Equal(new[] { freshUrl }, downloadUrls);
        Assert.Equal("app v2", File.ReadAllText(Path.Combine(_app, "ScriptManager.App.exe")));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task DownloadAsync_RetriesOnceWithFreshMirrorChyanUrl_OnExpiredHttpStatus(HttpStatusCode expiredStatus)
    {
        Install(OldFiles);
        var package = BuildFullZip(NewFiles, "2.0.0");
        const string firstUrl = "https://mirrorchyan.com/api/resources/download/EXPIRED_SECRET_TOK";
        const string retryUrl = "https://mirrorchyan.com/api/resources/download/RETRY_SECRET_TOK";
        var downloadUrls = new List<string>();
        var logs = new List<string>();

        using var http = new HttpClient(new FuncHandler(req =>
        {
            downloadUrls.Add(req.RequestUri!.AbsoluteUri);
            if (req.RequestUri.AbsoluteUri == firstUrl)
                return new HttpResponseMessage(expiredStatus);
            return Serve(req, package, ranges: false, new List<string>());
        }));
        using var mirrorHttp = new HttpClient(new FuncHandler(_ => JsonResponse(JsonSerializer.Serialize(new
        {
            code = 0,
            data = new { version_name = "v2.0.0", url = retryUrl, update_type = "full", filesize = package.Length }
        }))));
        using var mirror = new MirrorChyanService(() => "super-secret-cdk", mirrorHttp);
        using var gitHub = new GitHubReleaseService(http);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, http) { Log = logs.Add };

        var freshLookingUpdate = new AppUpdateInfo
        {
            Version = "2.0.0",
            TagName = "v2.0.0",
            SourceLabel = "Mirror酱",
            ResolvesFromMirrorChyan = true,
            CurrentVersion = "1.0.0",
            MirrorChyanUrlFetchedAtUtc = DateTimeOffset.UtcNow,
            FullPackage = new AppUpdatePackage("OK-Manager-v2.0.0-full.zip", firstUrl, package.Length, null)
        };

        var payload = await updater.DownloadAsync(freshLookingUpdate, _app);
        AppUpdateService.ApplyUpdate(payload, _app);

        Assert.Equal(new[] { firstUrl, retryUrl }, downloadUrls);
        Assert.Equal("app v2", File.ReadAllText(Path.Combine(_app, "ScriptManager.App.exe")));
        Assert.Contains(logs, l => l.Contains(((int)expiredStatus).ToString()));
        Assert.DoesNotContain(logs, l => l.Contains("EXPIRED_SECRET_TOK") || l.Contains("RETRY_SECRET_TOK") || l.Contains("super-secret-cdk"));
    }

    [Fact]
    public async Task DownloadAsync_FallsBackToGitHub_WhenMirrorChyanDownloadStillReturns404AfterRefresh()
    {
        Install(OldFiles);
        var fullZip = BuildFullZip(NewFiles, "2.0.0");
        const string mirrorUrl1 = "https://mirrorchyan.com/api/resources/download/TOK_ONE";
        const string mirrorUrl2 = "https://mirrorchyan.com/api/resources/download/TOK_TWO";
        var mirrorApiCalls = 0;
        var mirrorDownloadUrls = new List<string>();
        var githubRequests = new List<string>();
        var logs = new List<string>();

        const string release = """
            {"tag_name":"v2.0.0","name":"v2.0.0","html_url":"https://github.com/x/y","prerelease":false,"draft":false,
             "assets":[{"name":"OK-Manager-v2.0.0-full.zip","browser_download_url":"https://github.com/dl/full.zip","size":1}]}
            """;

        using var http = new HttpClient(new FuncHandler(req => req.RequestUri!.AbsoluteUri switch
        {
            var u when u.Contains("/releases") => JsonResponse(release),
            var u when u.Contains("mirrorchyan.com") => RecordAndReturn404(u),
            _ => Serve(req, fullZip, ranges: true, githubRequests)
        }));
        using var mirrorHttp = new HttpClient(new FuncHandler(_ =>
        {
            mirrorApiCalls++;
            var url = mirrorApiCalls == 1 ? mirrorUrl1 : mirrorUrl2;
            return JsonResponse(JsonSerializer.Serialize(new
            {
                code = 0,
                data = new { version_name = "v2.0.0", url, update_type = "full", filesize = fullZip.Length }
            }));
        }));
        using var mirror = new MirrorChyanService(() => "super-secret-cdk", mirrorHttp);
        using var gitHub = new GitHubReleaseService(http);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, http) { Log = logs.Add };

        var update = new AppUpdateInfo
        {
            Version = "2.0.0",
            TagName = "v2.0.0",
            SourceLabel = "Mirror酱",
            ResolvesFromMirrorChyan = true,
            CurrentVersion = "1.0.0"
        };

        var payload = await updater.DownloadAsync(update, _app);
        AppUpdateService.ApplyUpdate(payload, _app);

        Assert.Equal(2, mirrorApiCalls);
        Assert.Equal(new[] { mirrorUrl1, mirrorUrl2 }, mirrorDownloadUrls);
        Assert.NotEmpty(githubRequests);
        Assert.Equal("app v2", File.ReadAllText(Path.Combine(_app, "ScriptManager.App.exe")));
        Assert.Contains(logs, l => l.Contains("GitHub"));
        Assert.DoesNotContain(logs, l => l.Contains("TOK_ONE") || l.Contains("TOK_TWO") || l.Contains("super-secret-cdk"));

        HttpResponseMessage RecordAndReturn404(string uri)
        {
            mirrorDownloadUrls.Add(uri);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task DownloadAsync_FallsBackToGitHub_WhenMirrorChyanResolutionFailsAtDownloadTime()
    {
        Install(OldFiles);
        var fullZip = BuildFullZip(NewFiles, "2.0.0");
        var githubRequests = new List<string>();
        var logs = new List<string>();

        const string release = """
            {"tag_name":"v2.0.0","name":"v2.0.0","html_url":"https://github.com/x/y","prerelease":false,"draft":false,
             "assets":[{"name":"OK-Manager-v2.0.0-full.zip","browser_download_url":"https://github.com/dl/full.zip","size":1}]}
            """;

        using var http = new HttpClient(new FuncHandler(req => req.RequestUri!.AbsoluteUri switch
        {
            var u when u.Contains("/releases") => JsonResponse(release),
            _ => Serve(req, fullZip, ranges: true, githubRequests)
        }));
        using var mirrorHttp = new HttpClient(new FuncHandler(_ =>
            JsonResponse("""{"code":7003,"msg":"quota exceeded","data":null}""", HttpStatusCode.Forbidden)));
        using var mirror = new MirrorChyanService(() => "super-secret-cdk", mirrorHttp);
        using var gitHub = new GitHubReleaseService(http);
        using var updater = new AppUpdateService(new AppPaths(_root), gitHub, mirror, http) { Log = logs.Add };

        var update = new AppUpdateInfo
        {
            Version = "2.0.0",
            TagName = "v2.0.0",
            SourceLabel = "Mirror酱",
            ResolvesFromMirrorChyan = true,
            CurrentVersion = "1.0.0"
        };

        var payload = await updater.DownloadAsync(update, _app);
        AppUpdateService.ApplyUpdate(payload, _app);

        Assert.NotEmpty(githubRequests);
        Assert.Equal("app v2", File.ReadAllText(Path.Combine(_app, "ScriptManager.App.exe")));
        Assert.Contains(logs, l => l.Contains("GitHub"));
        Assert.DoesNotContain(logs, l => l.Contains("super-secret-cdk"));
    }

    [Fact]
    public async Task AboutViewModel_LogsSanitizedError_WhenAppUpdateFails()
    {
        var paths = new AppPaths(_root);
        using var logHub = new LogHubService(paths);
        var stateStore = new StateStoreService(paths);
        var appState = new ScriptManager.Core.Models.AppState();
        using var http = new HttpClient(new FuncHandler(_ =>
            throw new HttpRequestException(
                "GET https://mirrorchyan.com/api/resources/download/SECRET_DL_TOKEN?cdk=SECRET_CDK failed: 404")));
        using var mirror = new MirrorChyanService(() => "SECRET_CDK", http);
        using var gitHub = new GitHubReleaseService(http);
        using var updater = new AppUpdateService(paths, gitHub, mirror, http);

        var vm = new ScriptManager.App.ViewModels.AboutViewModel(stateStore, appState, updater, logHub)
        {
            ConfirmHandler = (_, _, _) => Task.FromResult(true)
        };
        vm.ApplyDiscoveredUpdate(new AppUpdateInfo
        {
            Version = "2.0.0",
            TagName = "v2.0.0",
            SourceLabel = "Mirror酱",
            ResolvesFromMirrorChyan = true
        });
        Assert.Contains("v2.0.0", vm.UpdateStatus);
        Assert.DoesNotContain("1 KB", vm.UpdateStatus);

        await vm.InstallAppUpdateCommand.ExecuteAsync(null);

        var logPath = logHub.GetLogFilePath("system");
        Assert.True(File.Exists(logPath));
        var logText = File.ReadAllText(logPath);
        Assert.Contains("v2.0.0", logText);
        Assert.Contains("[REDACTED]", logText);
        Assert.DoesNotContain("SECRET_DL_TOKEN", logText);
        Assert.DoesNotContain("SECRET_CDK", logText);
        Assert.DoesNotContain("SECRET_DL_TOKEN", vm.UpdateStatus);
        Assert.DoesNotContain("SECRET_CDK", vm.UpdateStatus);
    }

    /// <summary>A package holding <paramref name="files"/> and the file list of the whole of <paramref name="version"/>.</summary>
    private static byte[] RebuildWithManifest(Dictionary<string, string> files, Dictionary<string, string> version)
    {
        var manifest = new AppFileManifest
        {
            Version = "2.0.0",
            Files = version.Select(f => new AppFileEntry { Path = f.Key, Size = Encoding.UTF8.GetByteCount(f.Value), Sha256 = Sha256Of(f.Value) }).ToList()
        };
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files.Append(new(AppUpdateService.FileManifestName, JsonSerializer.Serialize(manifest))))
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        }
        return buffer.ToArray();
    }

    private static HttpResponseMessage JsonResponse(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class FuncHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(handler(request));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }
}

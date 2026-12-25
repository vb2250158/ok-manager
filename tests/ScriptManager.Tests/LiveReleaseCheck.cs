using System.Text.Json;
using ScriptManager.Core.Services;
using Xunit.Abstractions;

namespace ScriptManager.Tests;

/// <summary>
/// The self-update against OK-Manager's real releases. CI never runs this: point <c>OKM_LIVE_INSTALL</c> at an
/// extracted older release (its full.7z unpacked), and the test updates a copy of it to the latest release the
/// way the app does, then checks every file of the new version against its hash.
/// <code>
/// $env:OKM_LIVE_INSTALL='C:\temp\ok-manager-v0.1.42'; dotnet test --filter LiveReleaseCheck -l "console;verbosity=detailed"
/// </code>
/// The Mirror酱 case also needs <c>mirrorchyan.local.json</c> (<c>{"cdk":"..."}</c>) in the repository root.
/// </summary>
public sealed class LiveReleaseCheck(ITestOutputHelper output)
{
    [Fact]
    public Task An_older_release_updates_from_GitHub() => UpdateAsync(cdk: null);

    [Fact]
    public async Task An_older_release_updates_from_MirrorChyan()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var cdkFile = Path.Combine(repoRoot, "mirrorchyan.local.json");
        if (!File.Exists(cdkFile))
            return;
        using var doc = JsonDocument.Parse(File.ReadAllText(cdkFile));
        await UpdateAsync(doc.RootElement.GetProperty("cdk").GetString());
    }

    private async Task UpdateAsync(string? cdk)
    {
        var source = Environment.GetEnvironmentVariable("OKM_LIVE_INSTALL");
        if (string.IsNullOrWhiteSpace(source))
            return; // not pointed at an older install

        var work = Path.Combine(Path.GetTempPath(), "okm-live-" + Guid.NewGuid().ToString("N")[..8]);
        var installed = Path.Combine(work, "app");
        CopyTree(source, installed);
        try
        {
            var olderVersion = AppUpdateService.ReadFileManifest(Path.Combine(installed, AppUpdateService.FileManifestName))!.Version;

            using var mirror = cdk is null ? null : new MirrorChyanService(() => cdk);
            using var gitHub = new GitHubReleaseService();
            using var updater = new AppUpdateService(new AppPaths(work), gitHub, mirror);
            var logs = new List<string>();
            updater.Log = line => { logs.Add(line); output.WriteLine(line); };

            var update = await updater.CheckForUpdateAsync(olderVersion);
            Assert.NotNull(update);
            var package = update!.UpdatePackage ?? update.FullPackage ?? update.FullArchivePackage;
            output.WriteLine($"{olderVersion} -> {update.Version} from {update.SourceLabel}: {package?.Name ?? "(deferred)"}, " +
                             $"{update.DownloadSize / 1048576d:F1} MB, range-readable={update.FullPackage?.CanRangeRead}");

            var payload = await updater.DownloadAsync(update, installed);
            var fetched = Directory.EnumerateFiles(payload, "*", SearchOption.AllDirectories).ToList();
            output.WriteLine($"payload: {fetched.Count} files, {fetched.Sum(f => new FileInfo(f).Length) / 1048576d:F2} MB");

            AppUpdateService.ApplyUpdate(payload, installed);

            var expected = AppUpdateService.ReadFileManifest(Path.Combine(installed, AppUpdateService.FileManifestName))!;
            Assert.Equal(update.Version, expected.Version);
            foreach (var entry in expected.Files)
            {
                var path = Path.Combine(installed, entry.Path);
                Assert.True(File.Exists(path), entry.Path);
                Assert.Equal(entry.Sha256, AppUpdateService.ComputeSha256(path));
            }
            output.WriteLine($"all {expected.Files.Count} files of {expected.Version} match");
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }

    private static void CopyTree(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}

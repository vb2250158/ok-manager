using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>A newer OK-Manager release found on GitHub.</summary>
public sealed class AppUpdateInfo
{
    public string Version { get; init; } = string.Empty;
    public string TagName { get; init; } = string.Empty;
    public DateTimeOffset? PublishedAt { get; init; }
    public string? ReleaseUrl { get; init; }

    /// <summary>Update notes: the changelog sections of every version newer than the running one.</summary>
    public string Notes { get; init; } = string.Empty;

    /// <summary>Human-readable source label, e.g. "Mirror酱" or "GitHub".</summary>
    public string SourceLabel { get; init; } = string.Empty;

    /// <summary>
    /// Files changed since the previous release (GitHub's update.7z), or Mirror酱's own incremental package for
    /// the installed version. Null when there is none.
    /// </summary>
    public AppUpdatePackage? UpdatePackage { get; init; }

    /// <summary>
    /// The whole app. When <see cref="AppUpdatePackage.CanRangeRead"/> (full.zip), an update reads only the
    /// files that changed out of it with range requests, whatever version is installed.
    /// </summary>
    public AppUpdatePackage? FullPackage { get; init; }

    /// <summary>The whole app as a solid 7z (smaller to download in one piece than the zip); GitHub only.</summary>
    public AppUpdatePackage? FullArchivePackage { get; init; }

    /// <summary>
    /// True when the update comes from Mirror酱 and its temporary download URL should be resolved (or refreshed)
    /// at download time rather than cached indefinitely from an earlier startup check.
    /// </summary>
    public bool ResolvesFromMirrorChyan { get; init; }

    /// <summary>Running version used during the check, forwarded to Mirror酱 as <c>current_version</c> at download time.</summary>
    public string? CurrentVersion { get; init; }

    /// <summary>UTC timestamp when a Mirror酱 download URL attached to this info was fetched, if any.</summary>
    public DateTimeOffset? MirrorChyanUrlFetchedAtUtc { get; init; }

    /// <summary>False when the release has no package the app can apply (the user must run the installer).</summary>
    public bool CanApply => UpdatePackage is not null || FullPackage is not null || FullArchivePackage is not null || ResolvesFromMirrorChyan;

    /// <summary>
    /// What the download costs at most. A range-readable full package nearly always costs far less, which
    /// <see cref="SizeIsUpperBound"/> says.
    /// </summary>
    public long DownloadSize => (UpdatePackage ?? FullPackage ?? FullArchivePackage)?.Size ?? 0;

    public bool SizeIsUpperBound => UpdatePackage is null && FullPackage is { CanRangeRead: true };
}

/// <param name="CanRangeRead">
/// A full zip worth reading the changed files out of with range requests. A hope, not a promise: a server
/// that will not range it, or a file that turns out not to be such a zip, sends the updater to the whole download.
/// </param>
public sealed record AppUpdatePackage(string Name, string Url, long Size, string? Sha256, bool CanRangeRead = false);

/// <summary>
/// Self-update of OK-Manager from its GitHub releases or Mirror酱. A release carries
/// <list type="bullet">
/// <item><c>OK-Manager-vX.Y.Z-setup.exe</c>: the full installer, for new installs;</item>
/// <item><c>OK-Manager-vX.Y.Z-full.zip</c>: the whole app, each file compressed on its own and the file list
/// (<c>app-files.json</c>, with hashes) last. On GitHub the updater uses range requests to fetch the index, file
/// list and changed files (<see cref="RangeUpdate"/>). Mirror酱 serves either this zip or its own incremental
/// package in a single download;</item>
/// <item><c>OK-Manager-vX.Y.Z-update.7z</c> and <c>-full.7z</c>: the files changed since the previous release, and the
/// whole app, for installs up to v0.1.42 whose updater knows only these; also the fallbacks here.</item>
/// </list>
/// Whatever is downloaded, every file it does not contain is checked against the installed copy by hash before
/// anything is applied; a package that falls short sends the updater on to the next.
/// <para>
/// Applying works while the app is running: Windows lets a loaded exe or DLL be renamed, so each file
/// being replaced is moved aside to <c>*.old</c> and the new one copied in. Any failure rolls every
/// change back. The <c>*.old</c> files are listed in <c>update-cleanup.txt</c> and deleted on the next start.
/// User data (installed projects, downloads, logs, state.json) is never touched.
/// </para>
/// </summary>
public sealed class AppUpdateService : IDisposable
{
    public const string DefaultRepo = "ok-oldking/ok-manager";
    public const string DefaultMirrorChyanResourceId = "ok-manager";
    public const string UpdatePackagePattern = "OK-Manager-*-update.7z";
    public const string FullPackagePattern = "OK-Manager-*-full.7z";
    public const string FullZipPattern = "OK-Manager-*-full.zip";
    public const string FileManifestName = "app-files.json";
    public const string CleanupListName = "update-cleanup.txt";
    private const string MirrorChangesFileName = "changes.json";
    public const string AppExecutableName = "ScriptManager.App.exe";
    private const string ChangelogZhFileName = "CHANGELOG.zh-CN.md";
    private const string ChangelogEnFileName = "CHANGELOG.md";

    /// <summary>Top-level entries of the app folder that belong to the user and are never replaced or removed.</summary>
    private static readonly HashSet<string> ProtectedEntries = new(StringComparer.OrdinalIgnoreCase)
    {
        "installed", "downloads", "logs", "state.json", "state.json.tmp", CleanupListName
    };

    private readonly AppPaths _paths;
    private readonly GitHubReleaseService _gitHub;
    private readonly MirrorChyanService? _mirrorChyan;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly string _repo;
    private readonly string _mirrorChyanResourceId;

    /// <summary>Where the updater says what it did (range requests, fallbacks); the app sends it to its log.</summary>
    public Action<string>? Log { get; set; }

    public AppUpdateService(
        AppPaths paths,
        GitHubReleaseService gitHub,
        MirrorChyanService? mirrorChyan = null,
        HttpClient? httpClient = null,
        string repo = DefaultRepo,
        string mirrorChyanResourceId = DefaultMirrorChyanResourceId)
    {
        _paths = paths;
        _gitHub = gitHub;
        _mirrorChyan = mirrorChyan;
        _repo = repo;
        _mirrorChyanResourceId = mirrorChyanResourceId;
        if (httpClient is not null)
        {
            _http = httpClient;
        }
        else
        {
            _http = new HttpClient(UpdateProxy.Shared.CreateHandler()) { Timeout = TimeSpan.FromMinutes(20) };
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OK-Manager", CurrentVersion));
            _ownsHttpClient = true;
        }
    }

    /// <summary>Version of the running app, e.g. "1.2.3" (from the assembly's informational version).</summary>
    public static string CurrentVersion { get; } = ReadCurrentVersion();

    private static string ReadCurrentVersion()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(AppUpdateService).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                   ?? assembly.GetName().Version?.ToString(3)
                   ?? "0.0.0";
        var plus = info.IndexOf('+'); // the SDK appends "+<commit>"
        return plus >= 0 ? info[..plus] : info;
    }

    /// <summary>
    /// Returns the latest release when it is newer than <paramref name="currentVersion"/>, else null.
    /// Uses MirrorChyan first when a CDK is configured (via a CDK-less version check so startup/background checks
    /// do not spend daily CDK quota or cache short-lived download URLs), falling back to GitHub Releases on failure.
    /// </summary>
    public async Task<AppUpdateInfo?> CheckForUpdateAsync(string? currentVersion = null, CancellationToken cancellationToken = default)
    {
        currentVersion ??= CurrentVersion;

        if (_mirrorChyan is { HasCdk: true })
        {
            try
            {
                var (handled, mirrorUpdate) = await TryCheckMirrorChyanVersionAsync(currentVersion, cancellationToken)
                    .ConfigureAwait(false);
                if (handled)
                    return mirrorUpdate;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Fall back to GitHub Releases when MirrorChyan fails (e.g. network error).
            }
        }

        var release = await _gitHub.FetchLatestReleaseAsync(_repo, includePrereleases: false, cancellationToken)
            .ConfigureAwait(false);
        var latest = GitHubReleaseService.NormalizeVersion(release.TagName);
        if (CompareVersions(latest, currentVersion) <= 0)
            return null;

        var notes = await FetchNotesAsync(release, currentVersion, latest, cancellationToken).ConfigureAwait(false);

        return new AppUpdateInfo
        {
            Version = latest,
            TagName = release.TagName,
            PublishedAt = release.PublishedAt,
            ReleaseUrl = release.HtmlUrl,
            Notes = notes,
            SourceLabel = "GitHub",
            UpdatePackage = ToPackage(GitHubReleaseService.SelectBestAsset(release.Assets, UpdatePackagePattern)),
            FullPackage = ToPackage(GitHubReleaseService.SelectBestAsset(release.Assets, FullZipPattern), canRangeRead: true),
            FullArchivePackage = ToPackage(GitHubReleaseService.SelectBestAsset(release.Assets, FullPackagePattern))
        };
    }

    /// <summary>
    /// Validates a candidate MirrorChyan CDK by checking for an OK-Manager update with it.
    /// Returns the available update when a newer version exists, or null when already up to date.
    /// Throws when the CDK is empty, invalid, expired, or rejected by MirrorChyan.
    /// </summary>
    public async Task<AppUpdateInfo?> ValidateMirrorChyanCdkAsync(
        string? cdk,
        string? currentVersion = null,
        CancellationToken cancellationToken = default)
    {
        if (_mirrorChyan is null)
            throw new InvalidOperationException("MirrorChyan service is not configured.");

        var trimmed = cdk?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            throw new InvalidOperationException("未设置 Mirror酱 CDK，请在「设置」页填写。");

        currentVersion ??= CurrentVersion;
        var (handled, update) = await TryCheckMirrorChyanAsync(currentVersion, trimmed, cancellationToken)
            .ConfigureAwait(false);
        if (!handled)
        {
            throw new InvalidOperationException("Mirror酱 未返回下载地址，请确认 CDK 有效且属于该资源。");
        }

        return update;
    }

    private DownloadSource CreateMirrorChyanSource() => new()
    {
        Type = DownloadSourceType.MirrorChyan,
        ResourceId = _mirrorChyanResourceId,
        Channel = "stable",
        Os = "win",
        Arch = null,
        PackageExtension = ".7z"
    };

    /// <summary>
    /// Checks Mirror酱 for a newer OK-Manager version without sending the CDK, avoiding daily quota usage
    /// and ensuring no short-lived download link is cached before the user starts updating.
    /// </summary>
    private async Task<(bool Handled, AppUpdateInfo? Update)> TryCheckMirrorChyanVersionAsync(
        string currentVersion, CancellationToken cancellationToken)
    {
        var result = await _mirrorChyan!
            .CheckVersionAsync(CreateMirrorChyanSource(), FormatTag(currentVersion), cancellationToken)
            .ConfigureAwait(false);
        var latest = GitHubReleaseService.NormalizeVersion(result.VersionName);
        if (CompareVersions(latest, currentVersion) <= 0)
            return (true, null);

        var tagName = string.IsNullOrWhiteSpace(result.VersionName) ? $"v{latest}" : result.VersionName;
        return (true, new AppUpdateInfo
        {
            Version = latest,
            TagName = tagName,
            PublishedAt = null,
            ReleaseUrl = $"https://github.com/{_repo}/releases/tag/{Uri.EscapeDataString(tagName)}",
            Notes = ExtractReleaseBodyNotes(result.ReleaseNote),
            SourceLabel = "Mirror酱",
            ResolvesFromMirrorChyan = true,
            CurrentVersion = currentVersion
        });
    }

    private async Task<(bool Handled, AppUpdateInfo? Update)> TryCheckMirrorChyanAsync(
        string currentVersion, string? cdkOverride, CancellationToken cancellationToken)
    {
        var source = CreateMirrorChyanSource();

        var currentTag = FormatTag(currentVersion);
        var result = cdkOverride is null
            ? await _mirrorChyan!.CheckLatestResourceAsync(source, currentTag, cancellationToken).ConfigureAwait(false)
            : await _mirrorChyan!.CheckLatestResourceWithCdkAsync(source, cdkOverride, currentTag, cancellationToken).ConfigureAwait(false);
        var latest = GitHubReleaseService.NormalizeVersion(result.VersionName);
        if (CompareVersions(latest, currentVersion) <= 0)
            return (true, null);

        if (string.IsNullOrWhiteSpace(result.Url))
            return (false, null);

        var tagName = string.IsNullOrWhiteSpace(result.VersionName) ? $"v{latest}" : result.VersionName;
        // Each GET to a Mirror酱 download link costs CDK quota, including probes and individual ranges.
        // Download either package in one request. The link has no file name, so use update_type.
        var package = new AppUpdatePackage(
            result.IsIncremental ? $"OK-Manager-{tagName}-mirror-update.zip" : $"OK-Manager-{tagName}-full.zip",
            result.Url,
            result.FileSize,
            string.IsNullOrWhiteSpace(result.Sha256) ? null : result.Sha256.Trim().ToLowerInvariant(),
            CanRangeRead: false);

        return (true, new AppUpdateInfo
        {
            Version = latest,
            TagName = tagName,
            PublishedAt = null,
            ReleaseUrl = $"https://github.com/{_repo}/releases/tag/{Uri.EscapeDataString(tagName)}",
            Notes = ExtractReleaseBodyNotes(result.ReleaseNote),
            SourceLabel = "Mirror酱",
            ResolvesFromMirrorChyan = true,
            CurrentVersion = currentVersion,
            MirrorChyanUrlFetchedAtUtc = DateTimeOffset.UtcNow,
            UpdatePackage = result.IsIncremental ? package : null,
            FullPackage = result.IsIncremental ? null : package
        });
    }

    private static string FormatTag(string version)
    {
        var normalized = GitHubReleaseService.NormalizeVersion(version);
        return string.IsNullOrWhiteSpace(normalized) ? string.Empty : "v" + normalized;
    }

    private static AppUpdatePackage? ToPackage(GitHubReleaseService.GitHubAssetDto? asset, bool canRangeRead = false)
        => asset is null
            ? null
            : new AppUpdatePackage(asset.Name, asset.BrowserDownloadUrl, asset.Size, ParseSha256Digest(asset.Digest), canRangeRead);

    /// <summary>
    /// Update notes: the changelog at the release tag, cut to the versions after the current one.
    /// Falls back to the Chinese section of the release body (written from the same changelog).
    /// </summary>
    private async Task<string> FetchNotesAsync(
        GitHubReleaseService.GitHubReleaseDto release, string currentVersion, string latestVersion, CancellationToken ct)
    {
        try
        {
            var changelogFile = Loc.CurrentLanguage == AppLanguage.En ? ChangelogEnFileName : ChangelogZhFileName;
            var url = $"https://raw.githubusercontent.com/{_repo}/{Uri.EscapeDataString(release.TagName)}/{changelogFile}";
            using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var changelog = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var notes = ExtractChangelogNotes(changelog, currentVersion, latestVersion);
                if (!string.IsNullOrWhiteSpace(notes))
                    return notes;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            // Fall back to the release body.
        }

        return ExtractReleaseBodyNotes(release.Body);
    }

    /// <summary>
    /// Joins the <c>## vX.Y.Z</c> sections of <paramref name="changelog"/> whose version is newer than
    /// <paramref name="currentVersion"/> and not newer than <paramref name="latestVersion"/>, newest first.
    /// </summary>
    public static string ExtractChangelogNotes(string changelog, string currentVersion, string latestVersion)
    {
        var result = new StringBuilder();
        var include = false;
        foreach (var rawLine in changelog.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var token = line[3..].Trim().Split(' ', 2)[0].Trim('[', ']');
                var version = GitHubReleaseService.NormalizeVersion(token);
                include = TryParseVersion(version, out _, out _)
                          && CompareVersions(version, currentVersion) > 0
                          && CompareVersions(version, latestVersion) <= 0;
                if (include)
                {
                    if (result.Length > 0) result.AppendLine();
                    result.AppendLine(line);
                }
                continue;
            }

            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                include = false;
                continue;
            }

            if (include)
                result.AppendLine(line);
        }

        return result.ToString().Trim();
    }

    /// <summary>The "更新日志 (中文)" section of a release body, or the whole body without the downloads section.</summary>
    public static string ExtractReleaseBodyNotes(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return string.Empty;

        var lines = body.Replace("\r\n", "\n").Split('\n');
        var start = Array.FindIndex(lines, l => l.StartsWith("### 更新日志", StringComparison.Ordinal));
        if (start < 0)
            return body.Trim();

        var end = Array.FindIndex(lines, start + 1, l => l.StartsWith("### ", StringComparison.Ordinal));
        var section = lines[(start + 1)..(end < 0 ? lines.Length : end)];
        return string.Join('\n', section).Trim();
    }

    private static string? ParseSha256Digest(string? digest)
    {
        const string prefix = "sha256:";
        return digest is not null && digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? digest[prefix.Length..].Trim().ToLowerInvariant()
            : null;
    }

    /// <summary>
    /// Downloads what is needed to update <paramref name="targetDir"/> and returns the extracted folder for
    /// <see cref="ApplyUpdate"/>: the small update package when the installed copy has every other file of the
    /// new version, otherwise the full package.
    /// </summary>
    public async Task<string> DownloadAsync(
        AppUpdateInfo update,
        string targetDir,
        IProgress<InstallProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!update.CanApply)
            throw new InvalidOperationException("该版本没有提供更新包，请下载完整安装包进行安装。");

        var workDir = Path.Combine(_paths.DownloadsDirectory, "app-update");
        if (Directory.Exists(workDir))
            Directory.Delete(workDir, recursive: true);
        Directory.CreateDirectory(workDir);

        var isMirrorChyan = IsMirrorChyanUpdate(update);
        Exception? mirrorFailure = null;
        if (isMirrorChyan)
        {
            var (mirrorPayload, error) = await TryDownloadFromMirrorChyanAsync(
                update, workDir, targetDir, progress, cancellationToken).ConfigureAwait(false);
            if (mirrorPayload is not null)
                return mirrorPayload;
            mirrorFailure = error;
        }
        else
        {
            // 1. The changed files out of the full zip, with range requests.
            if (update.FullPackage is { CanRangeRead: true } rangeable &&
                await TryRangeUpdateAsync(rangeable, workDir, targetDir, progress, cancellationToken).ConfigureAwait(false) is { } ranged)
            {
                return ranged;
            }

            // 2. The update package, when the install has every other file of the new version.
            if (update.UpdatePackage is { } delta &&
                await TryWholeAsync(delta, workDir, "update", targetDir, progress, cancellationToken).ConfigureAwait(false) is { } patched)
            {
                return patched;
            }

            // 3. The whole app in one download: the 7z (smaller), else the zip.
            if ((update.FullArchivePackage ?? update.FullPackage) is { } whole &&
                await TryWholeAsync(whole, workDir, "full", targetDir, progress, cancellationToken).ConfigureAwait(false) is { } complete)
            {
                return complete;
            }
        }

        // 4. Mirror酱 fell short (e.g. expired/failing download link, quota/CDK failure, or an older package): the release on GitHub.
        if (update.SourceLabel != "GitHub")
        {
            var (zip, archive) = await ResolveGitHubFullPackagesAsync(update.TagName, cancellationToken).ConfigureAwait(false);
            if (zip is not null &&
                await TryRangeUpdateAsync(zip, workDir, targetDir, progress, cancellationToken).ConfigureAwait(false) is { } githubRanged)
            {
                return githubRanged;
            }
            if ((archive ?? zip) is { } githubWhole &&
                await TryWholeAsync(githubWhole, workDir, "github-full", targetDir, progress, cancellationToken).ConfigureAwait(false) is { } githubComplete)
            {
                return githubComplete;
            }
        }

        if (mirrorFailure is not null)
            throw mirrorFailure;

        throw new InvalidOperationException("没有可用的更新包能补齐本地缺少的文件，请下载完整安装包进行安装。");
    }

    private static bool IsMirrorChyanUpdate(AppUpdateInfo update)
        => update.ResolvesFromMirrorChyan || string.Equals(update.SourceLabel, "Mirror酱", StringComparison.Ordinal);

    private bool HasFreshMirrorChyanUrl(AppUpdateInfo update)
        => (update.UpdatePackage is not null || update.FullPackage is not null)
           && update.MirrorChyanUrlFetchedAtUtc is { } fetchedAt
           && (DateTimeOffset.UtcNow - fetchedAt) < MirrorChyanService.DownloadUrlFreshness;

    private async Task<(string? Payload, Exception? Error)> TryDownloadFromMirrorChyanAsync(
        AppUpdateInfo update,
        string workDir,
        string targetDir,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        var active = update;
        if (!HasFreshMirrorChyanUrl(active) && _mirrorChyan is { HasCdk: true })
        {
            var (refreshed, resolveError) = await TryResolveMirrorChyanPackageAsync(active, progress, cancellationToken)
                .ConfigureAwait(false);
            if (refreshed is null)
                return (null, resolveError);
            active = refreshed;
        }

        var retriedExpiredUrl = false;
        while (true)
        {
            var package = active.UpdatePackage ?? active.FullPackage;
            var folderName = active.UpdatePackage is not null ? "update" : "full";
            if (package is null)
                return (null, null);

            try
            {
                var payload = await TryWholeAsync(package, workDir, folderName, targetDir, progress, cancellationToken)
                    .ConfigureAwait(false);
                return (payload, null);
            }
            catch (HttpRequestException ex) when (!cancellationToken.IsCancellationRequested)
            {
                TryDeleteDirectory(Path.Combine(workDir, folderName));
                if (!retriedExpiredUrl
                    && MirrorChyanService.IsExpiredDownloadStatus(ex.StatusCode)
                    && _mirrorChyan is { HasCdk: true })
                {
                    retriedExpiredUrl = true;
                    Log?.Invoke($"Mirror酱 下载链接返回 HTTP {(int)ex.StatusCode!.Value}，正在重新获取下载地址并重试。");
                    var (refreshed, resolveError) = await TryResolveMirrorChyanPackageAsync(update, progress, cancellationToken)
                        .ConfigureAwait(false);
                    if (refreshed is not null)
                    {
                        active = refreshed;
                        continue;
                    }
                    return (null, resolveError ?? ex);
                }

                var sanitized = MirrorChyanService.SanitizeLogMessage(ex.Message);
                Log?.Invoke($"从 Mirror酱 下载 {package.Name} 失败（{sanitized}），改为从 GitHub 下载。");
                return (null, ex);
            }
        }
    }

    private async Task<(AppUpdateInfo? Resolved, Exception? Error)> TryResolveMirrorChyanPackageAsync(
        AppUpdateInfo update,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new InstallProgressReport("获取下载地址", 0, Detail: "正在从 Mirror酱 获取下载地址..."));
        try
        {
            var (handled, resolved) = await TryCheckMirrorChyanAsync(
                update.CurrentVersion ?? CurrentVersion, cdkOverride: null, cancellationToken).ConfigureAwait(false);
            if (handled && resolved is not null && (resolved.UpdatePackage is not null || resolved.FullPackage is not null))
                return (resolved, null);

            Log?.Invoke("Mirror酱 未返回有效下载地址，改为从 GitHub 下载。");
            return (null, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var sanitized = MirrorChyanService.SanitizeLogMessage(ex.Message);
            Log?.Invoke($"从 Mirror酱 获取下载地址失败（{sanitized}），改为从 GitHub 下载。");
            return (null, ex);
        }
    }

    /// <summary>
    /// Reads the changed files out of a full zip with range requests. Null when that cannot be done (a server that
    /// ignores ranges, a package laid out some other way, or so much changed that the whole download is no worse).
    /// </summary>
    private async Task<string?> TryRangeUpdateAsync(
        AppUpdatePackage package, string workDir, string targetDir, IProgress<InstallProgressReport>? progress, CancellationToken cancellationToken)
    {
        var payload = Path.Combine(workDir, "ranged");
        try
        {
            var remote = await HttpRemoteFile.OpenAsync(_http, package.Url, cancellationToken).ConfigureAwait(false);
            var result = await RangeUpdate.PrepareAsync(remote, targetDir, payload, progress, cancellationToken).ConfigureAwait(false);
            Log?.Invoke($"按需读取 {package.Name}：{result.ChangedFiles}/{result.TotalFiles} 个文件有变化，" +
                        $"下载 {result.FetchedBytes / 1048576d:F1} MB（{result.Requests} 次请求，完整包 {remote.Length / 1048576d:F1} MB）。");
            return payload;
        }
        catch (RangeUpdateException ex)
        {
            Log?.Invoke($"无法按需读取 {package.Name}（{ex.Message}），改为下载完整包。");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException && !cancellationToken.IsCancellationRequested)
        {
            Log?.Invoke($"按需读取 {package.Name} 失败（{ex.Message}），改为下载完整包。");
        }

        TryDeleteDirectory(payload);
        return null;
    }

    /// <summary>Downloads and extracts a package; null (and nothing left behind) when it does not complete the install.</summary>
    private async Task<string?> TryWholeAsync(
        AppUpdatePackage package, string workDir, string folderName, string targetDir,
        IProgress<InstallProgressReport>? progress, CancellationToken cancellationToken)
    {
        var payload = await DownloadAndExtractAsync(package, workDir, folderName, progress, cancellationToken).ConfigureAwait(false);
        progress?.Report(new InstallProgressReport("校验中", 94, Detail: "正在核对本地文件..."));
        var missing = await Task.Run(() => FindMissingFiles(payload, targetDir), cancellationToken).ConfigureAwait(false);
        if (missing.Count == 0)
            return payload;

        Log?.Invoke($"{package.Name} 缺少 {missing.Count} 个文件（如 {missing[0]}），改用下一个更新包。");
        TryDeleteDirectory(payload);
        return null;
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the next update, which clears the work folder.
        }
    }

    /// <summary>The release's full zip and 7z on GitHub, for a Mirror酱 update whose own package fell short.</summary>
    private async Task<(AppUpdatePackage? Zip, AppUpdatePackage? Archive)> ResolveGitHubFullPackagesAsync(
        string tagName, CancellationToken cancellationToken)
    {
        try
        {
            var release = await _gitHub.FetchLatestReleaseAsync(_repo, includePrereleases: false, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(tagName) &&
                CompareVersions(release.TagName, tagName) != 0)
            {
                return (null, null);
            }
            return (ToPackage(GitHubReleaseService.SelectBestAsset(release.Assets, FullZipPattern), canRangeRead: true),
                    ToPackage(GitHubReleaseService.SelectBestAsset(release.Assets, FullPackagePattern)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return (null, null);
        }
    }

    private async Task<string> DownloadAndExtractAsync(
        AppUpdatePackage package,
        string workDir,
        string folderName,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        var packagePath = Path.Combine(workDir, Path.GetFileName(package.Name));
        using (var response = await _http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                   .ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? package.Size;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var target = new FileStream(packagePath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true);

            var buffer = new byte[1 << 16];
            long received = 0;
            var lastReport = DateTime.MinValue;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;
                if (DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(150))
                {
                    lastReport = DateTime.UtcNow;
                    var pct = total > 0 ? received * 80.0 / total : 0;
                    progress?.Report(new InstallProgressReport("下载中", pct, received, total));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(package.Sha256))
        {
            progress?.Report(new InstallProgressReport("校验中", 82, Detail: "正在校验 SHA-256..."));
            var actual = await InstallerService.ComputeSha256Async(packagePath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actual, package.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(packagePath);
                throw new InvalidOperationException($"{package.Name} SHA-256 校验失败（期望 {package.Sha256}，实际 {actual}）。");
            }
        }

        progress?.Report(new InstallProgressReport("解压中", 86, Detail: $"正在解压 {package.Name}..."));
        var payloadDir = Path.Combine(workDir, folderName);
        // Rejects entries that would land outside payloadDir.
        await InstallerService.ExtractArchiveAsync(packagePath, payloadDir, stripTopLevelDirectory: false, progress: null, cancellationToken)
            .ConfigureAwait(false);
        File.Delete(packagePath);
        return payloadDir;
    }

    /// <summary>
    /// Files of the new version (per the payload's <c>app-files.json</c>) that are neither in the payload nor
    /// already installed in <paramref name="targetDir"/> with the same SHA-256. Empty means the payload is enough.
    /// </summary>
    public static List<string> FindMissingFiles(string payloadDir, string targetDir)
    {
        var manifest = ReadFileManifest(Path.Combine(payloadDir, FileManifestName));
        if (manifest is null || manifest.Files.Count == 0)
            return new List<string> { FileManifestName };
        if (!manifest.Files.Any(f => string.Equals(f.Path, AppExecutableName, StringComparison.OrdinalIgnoreCase)))
            return new List<string> { AppExecutableName };

        var missing = new List<string>();
        foreach (var entry in manifest.Files)
        {
            if (string.IsNullOrWhiteSpace(entry.Path) || !IsSafeRelative(entry.Path) || IsProtected(entry.Path))
                continue;
            if (File.Exists(Path.Combine(payloadDir, entry.Path)))
                continue;

            var installed = Path.Combine(targetDir, entry.Path);
            if (!File.Exists(installed) || string.IsNullOrWhiteSpace(entry.Sha256) ||
                !string.Equals(ComputeSha256(installed), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                missing.Add(entry.Path);
            }
        }

        return missing;
    }

    public static string ComputeSha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>
    /// Replaces the app files in <paramref name="targetDir"/> with those in <paramref name="payloadDir"/>.
    /// Files listed in the installed <c>app-files.json</c> but not in the new version's are removed.
    /// All-or-nothing: on failure every change is undone and the exception rethrown.
    /// </summary>
    public static void ApplyUpdate(string payloadDir, string targetDir)
    {
        payloadDir = Path.GetFullPath(payloadDir);
        targetDir = Path.GetFullPath(targetDir);

        var payloadManifest = ReadFileManifest(Path.Combine(payloadDir, FileManifestName));
        var newFiles = Directory.EnumerateFiles(payloadDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(payloadDir, f))
            .Where(rel => !IsProtected(rel))
            // Mirror酱's incremental packages carry its own changes.json, which is not part of the app.
            .Where(rel => !(string.Equals(rel, MirrorChangesFileName, StringComparison.OrdinalIgnoreCase) &&
                            payloadManifest?.Files.Any(f => string.Equals(f.Path, MirrorChangesFileName, StringComparison.OrdinalIgnoreCase)) != true))
            .ToList();

        // The new version's files: its file list when it has one (an update package holds only the changed
        // files; the rest are already installed), otherwise what the payload contains.
        var newVersionFiles = ReadFileManifest(Path.Combine(payloadDir, FileManifestName))?.Files
            .Select(f => f.Path)
            .Append(FileManifestName)
            .Concat(newFiles)
            ?? newFiles;
        var newSet = new HashSet<string>(newVersionFiles.Select(NormalizeRelative), StringComparer.OrdinalIgnoreCase);

        var removed = (ReadFileManifest(Path.Combine(targetDir, FileManifestName))?.Files ?? new List<AppFileEntry>())
            .Select(f => f.Path)
            .Where(rel => !string.IsNullOrWhiteSpace(rel) && IsSafeRelative(rel) && !IsProtected(rel))
            .Where(rel => !newSet.Contains(NormalizeRelative(rel)))
            .Where(rel => File.Exists(Path.Combine(targetDir, rel)))
            .ToList();

        // (dest, backup): backup is where the previous file was moved, null when dest did not exist before.
        var changes = new List<(string Dest, string? Backup)>();
        try
        {
            foreach (var rel in newFiles)
            {
                var dest = Path.Combine(targetDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                string? backup = null;
                if (File.Exists(dest))
                {
                    backup = MoveAside(dest);
                }
                changes.Add((dest, backup));
                File.Copy(Path.Combine(payloadDir, rel), dest, overwrite: false);
            }

            foreach (var rel in removed)
            {
                var dest = Path.Combine(targetDir, rel);
                changes.Add((dest, MoveAside(dest)));
            }
        }
        catch
        {
            Rollback(changes);
            throw;
        }

        var backups = changes.Where(c => c.Backup is not null).Select(c => c.Backup!).ToList();
        if (backups.Count > 0)
        {
            try
            {
                File.AppendAllLines(Path.Combine(targetDir, CleanupListName), backups, new UTF8Encoding(false));
            }
            catch
            {
                // The update itself succeeded; leftover *.old files are harmless.
            }
        }
    }

    /// <summary>Deletes the <c>*.old</c> files of a previous update. Call at startup, before anything is loaded from them.</summary>
    public static void CleanupAfterUpdate(string targetDir)
    {
        var listPath = Path.Combine(targetDir, CleanupListName);
        if (File.Exists(listPath))
        {
            var remaining = new List<string>();
            foreach (var path in File.ReadAllLines(listPath).Where(l => !string.IsNullOrWhiteSpace(l)))
            {
                try
                {
                    if (File.Exists(path))
                    {
                        File.SetAttributes(path, FileAttributes.Normal);
                        File.Delete(path);
                    }
                }
                catch
                {
                    remaining.Add(path); // still locked (e.g. the old agent is running); retry next start
                }
            }

            try
            {
                if (remaining.Count == 0) File.Delete(listPath);
                else File.WriteAllLines(listPath, remaining, new UTF8Encoding(false));
            }
            catch
            {
                // best effort
            }
        }

        try
        {
            var workDir = Path.Combine(targetDir, "downloads", "app-update");
            if (Directory.Exists(workDir))
                Directory.Delete(workDir, recursive: true);
        }
        catch
        {
            // best effort
        }
    }

    private static string MoveAside(string path)
    {
        var backup = path + ".old";
        for (var i = 1; File.Exists(backup); i++)
        {
            try
            {
                File.SetAttributes(backup, FileAttributes.Normal);
                File.Delete(backup);
            }
            catch
            {
                backup = $"{path}.{i}.old"; // an older backup is still locked
            }
        }

        File.Move(path, backup);
        return backup;
    }

    private static void Rollback(List<(string Dest, string? Backup)> changes)
    {
        for (var i = changes.Count - 1; i >= 0; i--)
        {
            var (dest, backup) = changes[i];
            try
            {
                if (File.Exists(dest) && (backup is null || File.Exists(backup)))
                    File.Delete(dest);
                if (backup is not null && File.Exists(backup))
                    File.Move(backup, dest);
            }
            catch
            {
                // Keep undoing the rest.
            }
        }
    }

    private static bool IsProtected(string relativePath)
    {
        var first = NormalizeRelative(relativePath).Split('/', 2)[0];
        return ProtectedEntries.Contains(first)
               || first.EndsWith(".local.json", StringComparison.OrdinalIgnoreCase)
               || relativePath.EndsWith(".old", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeRelative(string relativePath)
        => !Path.IsPathRooted(relativePath)
           && !NormalizeRelative(relativePath).Split('/').Any(part => part is ".." or "." or "");

    private static string NormalizeRelative(string relativePath) => relativePath.Replace('\\', '/');

    public static AppFileManifest? ReadFileManifest(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<AppFileManifest>(File.ReadAllText(path))
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Compares "1.2.3" / "v1.2.3" / "1.2.3-beta.1" versions; a prerelease sorts before its release.</summary>
    public static int CompareVersions(string? a, string? b)
    {
        var okA = TryParseVersion(a, out var va, out var preA);
        var okB = TryParseVersion(b, out var vb, out var preB);
        if (!okA || !okB)
            return okA.CompareTo(okB); // an unparseable version is the oldest

        var cmp = va.CompareTo(vb);
        if (cmp != 0) return cmp;
        if (preA.Length == 0 || preB.Length == 0)
            return preB.Length.CompareTo(preA.Length); // the one without a suffix is newer
        return string.Compare(preA, preB, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns true when <paramref name="latestVersion"/> is newer than <paramref name="installedVersion"/>.
    /// Uses semantic version ordering when both parse (so a newer local install like 2.6.2 is not offered a
    /// downgrade to 2.3.3), and falls back to string inequality for non-numeric tags such as git commit hashes.
    /// </summary>
    public static bool IsUpdateAvailable(string? installedVersion, string? latestVersion)
    {
        if (string.IsNullOrWhiteSpace(latestVersion))
            return false;
        if (string.IsNullOrWhiteSpace(installedVersion))
            return true;

        var normInstalled = GitHubReleaseService.NormalizeVersion(installedVersion);
        var normLatest = GitHubReleaseService.NormalizeVersion(latestVersion);
        if (string.Equals(normInstalled, normLatest, StringComparison.OrdinalIgnoreCase))
            return false;

        if (TryParseVersion(installedVersion, out _, out _) && TryParseVersion(latestVersion, out _, out _))
            return CompareVersions(latestVersion, installedVersion) > 0;

        return true;
    }

    private static bool TryParseVersion(string? raw, out Version version, out string prerelease)
    {
        version = new Version(0, 0, 0);
        prerelease = string.Empty;
        var text = GitHubReleaseService.NormalizeVersion(raw);
        var plus = text.IndexOf('+');
        if (plus >= 0) text = text[..plus];
        var dash = text.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = text[(dash + 1)..];
            text = text[..dash];
        }

        if (!Version.TryParse(text.Contains('.') ? text : text + ".0", out var parsed))
            return false;
        version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
        return true;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _http.Dispose();
    }
}

public sealed class AppFileManifest
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    [JsonPropertyName("files")]
    public List<AppFileEntry> Files { get; set; } = new();
}

public sealed class AppFileEntry
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sha256")]
    public string? Sha256 { get; set; }
}

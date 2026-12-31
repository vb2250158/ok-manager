using System.Text.Json.Nodes;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>Routes "latest release" lookups to the right backend for each manifest's source type.</summary>
public sealed class ReleaseResolverService
{
    private readonly GitHubReleaseService _gitHub;
    private readonly MirrorChyanService _mirrorChyan;
    private readonly GitCheckoutService _gitCheckout;
    private readonly PyAppifyUpdateService _pyAppify;
    private readonly AppPaths _paths;

    public ReleaseResolverService(
        GitHubReleaseService gitHub,
        MirrorChyanService mirrorChyan,
        GitCheckoutService gitCheckout,
        PyAppifyUpdateService pyAppify,
        AppPaths paths)
    {
        _gitHub = gitHub;
        _mirrorChyan = mirrorChyan;
        _gitCheckout = gitCheckout;
        _pyAppify = pyAppify;
        _paths = paths;
    }

    /// <summary>
    /// A MirrorChyan installer and its package updates can have different platform
    /// filters or resource IDs. Only package installs carry their own ZIP routes.
    /// </summary>
    public PyAppifyApp? FindIncrementalApp(ScriptManifest manifest)
    {
        if (manifest.Source.Type is not (DownloadSourceType.GitHubRelease or DownloadSourceType.Local or DownloadSourceType.MirrorChyan)) return null;
        var installDir = _paths.ResolveInstallDirectory(manifest);
        var app = File.Exists(_paths.ResolveExecutablePath(manifest)) ? PyAppifyUpdateService.FindApp(installDir) : null;
        if (app is null || app.IsPackage) return app;

        // #129: ok-nte-zip and the catalog archives do not select a region. An installed
        // Global profile has its own tag repository, even after a MirrorChyan install.
        if (manifest.Id == "ok-nte" && UsesGlobalProfile(app))
        {
            if (!GitCli.IsAvailable())
                throw new InvalidOperationException("请安装 Git for Windows 或使用 OK-NTE 启动器更新 Global 版本。");
            return app;
        }
        if (manifest.Source.Type == DownloadSourceType.MirrorChyan) return null;

        // Plain portable ZIPs such as OK-HBR can omit the Git URL. Use the catalog archive then.
        return app.IsPortable && PyAppifyUpdateService.ReadGitProfile(app) is null ? null : app;
    }

    private static bool UsesGlobalProfile(PyAppifyApp app)
    {
        var json = JsonNode.Parse(File.ReadAllText(app.AppJsonPath));
        if ((string?)json?["current_profile"] != "Global") return false;
        // Legacy PyAppify inherits missing keys from the first (China) profile.
        var profile = json["profiles"]?.AsArray().OfType<JsonObject>()
            .FirstOrDefault(p => (string?)p["name"] == "Global");
        if (string.IsNullOrWhiteSpace((string?)profile?["git_url"]))
            throw new InvalidDataException("OK-NTE Global 配置缺少更新仓库，请在项目启动器中检查版本设置。");
        return true;
    }

    /// <summary>
    /// Package archives can include Git profiles from the build. Checking out one of
    /// those profiles would leave the package manifest and bundled dependencies stale.
    /// </summary>
    public PyAppifyApp? FindGitUpdatableApp(ScriptManifest manifest)
        => GitCli.IsAvailable() && FindIncrementalApp(manifest) is { IsPackage: false } app ? app : null;

    public PyAppifyApp? FindUpdatableApp(ScriptManifest manifest)
    {
        var app = FindIncrementalApp(manifest);
        if (app is null) return null;
        if (app.IsPackage) return ResolvePackageSources(manifest, app).Count > 0 ? app : null;
        return GitCli.IsAvailable() || app.ManagedLauncher is not null ? app : null;
    }

    private List<DownloadSource> ResolvePackageSources(ScriptManifest manifest, PyAppifyApp app)
    {
        var sources = PackageSources(app, manifest.Source.Type).ToList();
        if (sources.Count == 0 && manifest.Id == "ok-nte" && app.ReadPackage().Profile == "Global")
            throw new InvalidOperationException("未找到 OK-NTE Global 更新源，请使用项目启动器更新。");
        return sources;
    }

    // Background checks only read metadata. The bundled Python runs on explicit update.
    private IEnumerable<DownloadSource> PackageSources(PyAppifyApp app, DownloadSourceType selected)
    {
        if (!app.HasPackageUpdater) yield break;
        var package = app.ReadPackage();
        var sources = package.Update?["sources"] as JsonArray;
        var entries = sources?.OfType<JsonObject>().ToList() ?? [];
        if (entries.Count == 0) entries.Add(new JsonObject());
        var hasAlternative = entries.Any(s => !IsMirror(s));
        if (selected == DownloadSourceType.MirrorChyan)
            entries = entries.OrderByDescending(IsMirror).ToList();

        foreach (var entry in entries)
        {
            if (IsMirror(entry))
            {
                if ((string?)entry["rid"] is not { Length: > 0 } rid) continue;
                if (hasAlternative && (selected == DownloadSourceType.GitHubRelease || !_mirrorChyan.HasCdk)) continue;
                // Never inherit the NSIS platform: an omitted OS/arch selects the original ZIP.
                yield return new DownloadSource
                {
                    Type = DownloadSourceType.MirrorChyan, ResourceId = rid,
                    Channel = (string?)entry["channel"] ?? "stable",
                    Os = (string?)entry["os"], Arch = (string?)entry["arch"],
                    PackageExtension = ".zip", InstallerType = InstallerType.Archive
                };
                continue;
            }
            if (string.IsNullOrWhiteSpace(package.IndexName)) continue;
            switch (((string?)entry["type"] ?? "github").ToLowerInvariant())
            {
                case "github":
                    var repo = (string?)entry["repo"] ?? package.Repository;
                    if (!string.IsNullOrWhiteSpace(repo))
                        yield return new DownloadSource
                        {
                            Type = DownloadSourceType.GitHubRelease, Repo = repo,
                            AssetPattern = package.IndexName, AssetReleaseLookback = 10
                        };
                    break;
                case "http":
                    if (Uri.TryCreate((string?)entry["url"], UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
                        yield return new DownloadSource
                        {
                            Type = DownloadSourceType.DirectUrl,
                            DirectUrl = url.AbsoluteUri.TrimEnd('/') + "/" + Uri.EscapeDataString(package.IndexName)
                        };
                    break;
            }
        }

        static bool IsMirror(JsonObject entry) =>
            string.Equals((string?)entry["type"], "mirrorchyan", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads the installed version from the install's own files: MAA's assembly version, a pyappify
    /// app.json, a MaaFramework interface.json (MaaEnd, MXU projects) or March7th's version.txt.
    /// Without it an install that was not installed by OK-Manager (auto-detected, or updated by itself)
    /// has no known version, and every release counts as an update.
    /// </summary>
    public string? TryReadLocalInstalledVersion(ScriptManifest manifest)
    {
        var installDir = _paths.ResolveInstallDirectory(manifest);
        if (manifest.AppAdapter == ScriptAppAdapter.Maa)
            return TryReadMaaVersion(installDir);

        // Any pyappify app (ok-script projects) updates itself, whichever source installed it.
        var app = File.Exists(_paths.ResolveExecutablePath(manifest)) ? PyAppifyUpdateService.FindApp(installDir) : null;
        if (app is not null)
        {
            try
            {
                var version = app.ReadInstalledVersion();
                return string.IsNullOrWhiteSpace(version) ? null : version.Trim();
            }
            catch
            {
                return null;
            }
        }

        return TryReadInstallFileVersion(installDir, manifest.VersionFile);
    }

    /// <summary>
    /// The version a packaged install writes into its own files: the manifest's <paramref name="versionFile"/>,
    /// <c>interface.json</c> of a MaaFramework project (its release CI stamps the release tag there) or
    /// <c>assets/config/version.txt</c> (March7thAssistant, AALC). Placeholder versions of untagged builds
    /// are ignored.
    /// </summary>
    public static string? TryReadInstallFileVersion(string installDir, string? versionFile = null)
    {
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir)) return null;

        if (!string.IsNullOrWhiteSpace(versionFile))
            return Normalize(TryReadVersionFile(Path.Combine(installDir, versionFile)));

        if (Normalize(RunAdapters.MaaFrameworkInterfaceReader.TryRead(installDir)?.Version) is { } interfaceVersion)
            return interfaceVersion;

        return Normalize(TryReadVersionFile(Path.Combine(installDir, "assets", "config", "version.txt")));

        static string? Normalize(string? version)
        {
            version = version?.Trim().Trim('"', '\'').Trim();
            if (string.IsNullOrEmpty(version)) return null;
            // A version that does not parse, or the 0.0.x / 0.1.0 placeholders of local builds, says nothing.
            if (AppUpdateService.CompareVersions(version, null) <= 0) return null;
            var bare = version.TrimStart('v', 'V');
            return bare is "0.0.0" or "0.0.1" or "0.1.0" ? null : version;
        }
    }

    private static string? TryReadVersionFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".exe":
                case ".dll":
                {
                    var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductVersion;
                    var plus = version?.IndexOf('+') ?? -1;
                    return plus >= 0 ? version![..plus] : version;
                }
                case ".py":
                {
                    var match = System.Text.RegularExpressions.Regex.Match(
                        File.ReadAllText(path), @"__version__\s*=\s*['""]([^'""]+)['""]");
                    return match.Success ? match.Groups[1].Value : null;
                }
                case ".json":
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path), new System.Text.Json.JsonDocumentOptions
                    {
                        CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
                        AllowTrailingCommas = true
                    });
                    return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                           && doc.RootElement.TryGetProperty("version", out var v)
                           && v.ValueKind == System.Text.Json.JsonValueKind.String
                        ? v.GetString()
                        : null;
                }
                default:
                    return File.ReadLines(path).FirstOrDefault();
            }
        }
        catch
        {
            return null; // Unreadable file: no version.
        }
    }

    /// <summary>
    /// Whether the version an install reports on disk (<see cref="TryReadLocalInstalledVersion"/>) should replace
    /// the recorded <paramref name="recordedVersion"/>. Apps that update themselves only move forward, so an older
    /// on-disk version is stale, not a downgrade: OK-NTE packages from v1.5.19 on keep the previous version in
    /// app.json, and adopting it offered the same 380 MB update again after every install (#45). Versions that do
    /// not parse (commit hashes) are adopted whenever they differ, as before.
    /// </summary>
    public static bool ShouldAdoptLocalVersion(string? recordedVersion, string localVersion)
    {
        if (string.IsNullOrWhiteSpace(localVersion)) return false;
        if (string.IsNullOrWhiteSpace(recordedVersion)) return true;
        if (string.Equals(localVersion, recordedVersion, StringComparison.Ordinal)) return false;

        var compare = AppUpdateService.CompareVersions(localVersion, recordedVersion);
        var bothParse = AppUpdateService.CompareVersions(localVersion, null) > 0
                        && AppUpdateService.CompareVersions(recordedVersion, null) > 0;
        return !bothParse || compare > 0;
    }

    /// <summary>
    /// The version of an MAA install as its own files report it. MAA updates itself, so the version
    /// recorded when OK-Manager installed it goes stale. MAA.dll (the WPF GUI assembly) carries the
    /// full release tag as its product version; MAA.exe is a native stub with only the numeric part.
    /// </summary>
    public static string? TryReadMaaVersion(string installDir)
    {
        foreach (var file in new[] { "MAA.dll", "MAA.exe" })
        {
            var path = Path.Combine(installDir, file);
            if (!File.Exists(path)) continue;
            try
            {
                var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductVersion;
                if (string.IsNullOrWhiteSpace(version)) continue;
                var plus = version.IndexOf('+');
                if (plus >= 0) version = version[..plus];
                version = version.Trim();
                // 0.0.1 is the placeholder of a local, untagged build.
                if (version.Length == 0 || version.TrimStart('v', 'V') == "0.0.1") continue;
                return version;
            }
            catch
            {
                // Unreadable version resource: try the next file.
            }
        }

        return null;
    }

    /// <summary>
    /// Returns the manifest to pass to <see cref="InstallerService.InstallAsync"/> for a release.
    /// For <see cref="DownloadSourceType.Local"/> installs, substitutes the resolved download source
    /// while preserving the local <see cref="ScriptManifest.InstallDirectory"/>.
    /// </summary>
    public ScriptManifest CreateInstallManifest(ScriptManifest manifest, ReleaseInfo release)
    {
        if (manifest.Source.Type != DownloadSourceType.Local)
            return manifest;

        var source = release.ResolvedSource
                     ?? SelectLocalDownloadSources(manifest).FirstOrDefault()
                     ?? throw new InvalidOperationException("该项目没有配置可用的在线更新源。");

        return CloneWithSource(manifest, source);
    }

    public Task<ReleaseInfo> CheckLatestReleaseAsync(
        ScriptManifest manifest,
        CancellationToken cancellationToken = default)
    {
        var installed = FindIncrementalApp(manifest);
        if (installed is { IsPackage: true } package)
        {
            var sources = ResolvePackageSources(manifest, package);
            if (sources.Count > 0) return CheckPackageReleaseAsync(package, sources, cancellationToken);
        }
        else if (installed is not null && GitCli.IsAvailable())
            return _pyAppify.CheckLatestAsync(manifest, installed, cancellationToken);

        return manifest.Source.Type switch
        {
            DownloadSourceType.MirrorChyan => _mirrorChyan.CheckLatestReleaseAsync(manifest, currentVersion: null, cancellationToken),
            DownloadSourceType.GitCheckout => _gitCheckout.CheckLatestAsync(manifest, cancellationToken),
            DownloadSourceType.Local => CheckLocalLatestReleaseAsync(manifest, cancellationToken),
            _ => _gitHub.CheckLatestReleaseAsync(manifest, cancellationToken)
        };
    }

    /// <summary>
    /// Returns a release ready to download for <paramref name="manifest"/>. Reuses <paramref name="cachedRelease"/>
    /// for stable URLs (GitHub / DirectUrl) or very recent Mirror酱 responses, and re-queries Mirror酱 when the
    /// cached temporary download URL is missing a fetch timestamp or older than
    /// <see cref="MirrorChyanService.DownloadUrlFreshness"/>.
    /// </summary>
    public Task<ReleaseInfo> ResolveForInstallAsync(
        ScriptManifest manifest,
        ReleaseInfo? cachedRelease,
        CancellationToken cancellationToken = default)
    {
        if (cachedRelease is { AssetDownloadUrl.Length: > 0 } known)
        {
            if (!IsMirrorChyanRelease(manifest, known))
                return Task.FromResult(known);

            if (known.FetchedAtUtc is { } fetchedAt && (DateTimeOffset.UtcNow - fetchedAt) < MirrorChyanService.DownloadUrlFreshness)
                return Task.FromResult(known);
        }

        return CheckLatestReleaseAsync(manifest, cancellationToken);
    }

    public static bool IsMirrorChyanRelease(ScriptManifest manifest, ReleaseInfo? release)
    {
        if (release?.ResolvedSource?.Type == DownloadSourceType.MirrorChyan)
            return true;
        if (manifest.Source.Type == DownloadSourceType.MirrorChyan)
            return true;
        return Uri.TryCreate(release?.AssetDownloadUrl, UriKind.Absolute, out var uri)
               && uri.Host.EndsWith("mirrorchyan.com", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<ReleaseInfo> CheckPackageReleaseAsync(PyAppifyApp app, List<DownloadSource> sources, CancellationToken ct)
    {
        for (var i = 0; ; i++)
        {
            var source = sources[i];
            try
            {
                if (source.Type == DownloadSourceType.GitHubRelease)
                {
                    var release = await _gitHub.CheckLatestReleaseAsync(new ScriptManifest { Source = source }, ct).ConfigureAwait(false);
                    // Never offer the update index itself to the archive installer.
                    return new ReleaseInfo
                    {
                        TagName = release.TagName, Version = release.Version, Name = release.Name,
                        HtmlUrl = release.HtmlUrl, PublishedAt = release.PublishedAt, AssetName = app.UpdateAssetName
                    };
                }
                var tag = source.Type == DownloadSourceType.MirrorChyan
                    ? (await _mirrorChyan.CheckVersionAsync(source, app.ReadInstalledVersion(), ct).ConfigureAwait(false)).VersionName
                    : await _pyAppify.CheckHttpVersionAsync(app, source.DirectUrl!, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(tag))
                    throw new InvalidDataException("Missing PyAppify package version.");
                return new ReleaseInfo
                {
                    TagName = tag, Version = GitHubReleaseService.NormalizeVersion(tag), Name = tag,
                    AssetName = app.UpdateAssetName, ResolvedSource = source
                };
            }
            catch (Exception) when (i + 1 < sources.Count && !ct.IsCancellationRequested)
            {
                // Try the next source from this installed profile.
            }
        }
    }

    /// <summary>
    /// For a project installed from MirrorChyan, asks MirrorChyan for an incremental package from
    /// <paramref name="installedVersion"/> to the latest version. Returns null when MirrorChyan only
    /// has the full package (not every update has an incremental one), the project does not come
    /// from MirrorChyan, or the request fails; the caller then downloads the full package.
    /// </summary>
    public async Task<ReleaseInfo?> TryCheckIncrementalReleaseAsync(
        ScriptManifest manifest,
        string? installedVersion,
        CancellationToken cancellationToken = default,
        ReleaseInfo? knownRelease = null)
    {
        if (string.IsNullOrWhiteSpace(installedVersion))
            return null;

        var effectiveManifest = manifest.Source.Type == DownloadSourceType.Local && knownRelease is not null
            ? CreateInstallManifest(manifest, knownRelease)
            : manifest;

        if (effectiveManifest.Source.Type != DownloadSourceType.MirrorChyan)
            return null;

        try
        {
            var release = await _mirrorChyan.CheckLatestReleaseAsync(effectiveManifest, installedVersion, cancellationToken).ConfigureAwait(false);
            if (!release.IsIncremental)
                return null;

            if (manifest.Source.Type == DownloadSourceType.Local)
                release.ResolvedSource = effectiveManifest.Source;
            return release;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<ReleaseInfo> CheckLocalLatestReleaseAsync(
        ScriptManifest manifest,
        CancellationToken cancellationToken)
    {
        var candidates = SelectLocalDownloadSources(manifest);
        if (candidates.Count == 0)
            throw new InvalidOperationException("该项目没有配置可用的在线更新源。");

        Exception? lastError = null;
        foreach (var source in candidates)
        {
            var effective = CloneWithSource(manifest, source);
            try
            {
                var release = source.Type == DownloadSourceType.MirrorChyan
                    ? await _mirrorChyan.CheckLatestReleaseAsync(effective, currentVersion: null, cancellationToken).ConfigureAwait(false)
                    : await _gitHub.CheckLatestReleaseAsync(effective, cancellationToken).ConfigureAwait(false);
                release.ResolvedSource = source;
                return release;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                lastError = ex;
            }
        }

        throw lastError ?? new InvalidOperationException("该项目没有配置可用的在线更新源。");
    }

    private IReadOnlyList<DownloadSource> SelectLocalDownloadSources(ScriptManifest manifest)
    {
        var downloadable = manifest.GetDownloadSources()
            .Where(s => s.Type is not (DownloadSourceType.Local or DownloadSourceType.GitCheckout))
            .ToList();

        if (_mirrorChyan.HasCdk)
            return downloadable;

        var nonMirror = downloadable.Where(s => s.Type != DownloadSourceType.MirrorChyan).ToList();
        return nonMirror.Count > 0 ? nonMirror : downloadable;
    }

    private static ScriptManifest CloneWithSource(ScriptManifest manifest, DownloadSource source)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<ScriptManifest>(
            System.Text.Json.JsonSerializer.Serialize(manifest, ManifestService.JsonOptions),
            ManifestService.JsonOptions)!;
        copy.ManifestPath = manifest.ManifestPath;
        copy.Source = source;
        return copy;
    }
}

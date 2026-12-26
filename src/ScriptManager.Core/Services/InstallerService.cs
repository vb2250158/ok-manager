using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using ScriptManager.Core.Models;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace ScriptManager.Core.Services;

public sealed class QueueDownloadStalledException()
    : TimeoutException(Localization.Loc.Format("Scripts_QueueTimeoutMinutes", InstallerService.QueueNetworkTimeout.TotalMinutes));

public sealed class InstallerService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly LogHubService _logs;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    // SharpCompress caps LZMA/LZMA2 dictionaries at 64 MiB by default as a guard against untrusted input.
    // Packages come from the publishers configured in scripts/*.json (MirrorChyan ones are SHA-256
    // verified first), and 7-Zip "ultra" archives such as OK-WW's use a 64 MiB+ dictionary.
    private const long MaxLzmaDictionaryBytes = 1536L * 1024 * 1024;

    static InstallerService()
    {
        if (DictionarySizeLimits.Lzma < MaxLzmaDictionaryBytes)
            DictionarySizeLimits.Lzma = MaxLzmaDictionaryBytes;
        if (DictionarySizeLimits.Lzma2 < MaxLzmaDictionaryBytes)
            DictionarySizeLimits.Lzma2 = MaxLzmaDictionaryBytes;
    }

    public InstallerService(AppPaths paths, LogHubService logs, HttpClient? httpClient = null)
    {
        _paths = paths;
        _logs = logs;

        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _http = new HttpClient(UpdateProxy.Shared.CreateHandler())
            {
                Timeout = TimeSpan.FromMinutes(20)
            };
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OK-Manager", "1.0"));
            _ownsHttpClient = true;
        }
    }

    // A queue wrapper borrows the existing client. Manual downloads keep their own lifetime.
    public static readonly TimeSpan QueueNetworkTimeout = TimeSpan.FromMinutes(2);
    private TimeProvider? QueueClock { get; init; }
    public InstallerService ForQueueDownloads(TimeProvider? clock = null) =>
        new(_paths, _logs, _http) { QueueClock = clock ?? TimeProvider.System };

    private async ValueTask<T> ReadNetworkAsync<T>(Func<CancellationToken, ValueTask<T>> read, CancellationToken stop)
    {
        if (QueueClock is null) return await read(stop).ConfigureAwait(false);

        stop.ThrowIfCancellationRequested();
        // Give each network read a fresh idle window. Never abandon a read in flight or
        // include disk writes, verification, installation or rollback in its deadline.
        using var idle = new CancellationTokenSource(QueueNetworkTimeout, QueueClock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop, idle.Token);
        try
        {
            var result = await read(linked.Token).ConfigureAwait(false);
            if (linked.IsCancellationRequested)
            {
                // A handler may return headers after cancellation, before the caller owns the response.
                if (result is HttpResponseMessage response) response.Dispose();
                linked.Token.ThrowIfCancellationRequested();
            }
            return result;
        }
        catch (Exception) when (idle.IsCancellationRequested)
        {
            stop.ThrowIfCancellationRequested();
            throw new QueueDownloadStalledException();
        }
    }

    public async Task InstallAsync(
        ScriptManifest manifest,
        ReleaseInfo release,
        IProgress<InstallProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _paths.EnsureDirectoriesExist();
        var installDir = _paths.ResolveInstallDirectory(manifest);
        Directory.CreateDirectory(installDir);

        var packagePath = await DownloadVerifiedAsync(manifest.Id, release, progress, cancellationToken).ConfigureAwait(false);

        if (release.IsIncremental)
        {
            _logs.LogInfo(manifest.Id, $"正在应用 Mirror酱 增量更新包（{release.TagName}）...", "安装器");
            await ApplyIncrementalPackageAsync(
                packagePath, installDir, progress, cancellationToken, manifest.Source.StripTopLevelDirectory).ConfigureAwait(false);
        }
        else
        {
            await InstallLocalPackageAsync(manifest, packagePath, installDir, progress, cancellationToken)
                .ConfigureAwait(false);
        }

        var exePath = _paths.ResolveExecutablePath(manifest);
        if (!File.Exists(exePath))
        {
            _logs.LogWarning(
                manifest.Id,
                $"安装已完成，但在配置路径「{exePath}」未找到可执行文件，请检查脚本配置。",
                "安装器");
        }
        else
        {
            _logs.LogInfo(manifest.Id, $"已将 {manifest.Name}（{release.TagName}）安装至 {installDir}。", "安装器");
        }

        progress?.Report(new InstallProgressReport("安装完成", 100, Detail: $"已安装 {release.TagName}"));

        try { File.Delete(packagePath); } catch { /* best effort: packages can be hundreds of MB */ }
    }

    internal async Task<string> DownloadVerifiedAsync(string id, ReleaseInfo release,
        IProgress<InstallProgressReport>? progress, CancellationToken cancellationToken)
    {
        var downloadDir = Path.Combine(_paths.DownloadsDirectory, id);
        Directory.CreateDirectory(downloadDir);
        var packagePath = Path.Combine(downloadDir, release.AssetName);

        // Log only the host: MirrorChyan download links carry a per-CDK token.
        var host = Uri.TryCreate(release.AssetDownloadUrl, UriKind.Absolute, out var uri) ? uri.Host : "?";
        _logs.LogInfo(id, $"正在从 {host} 下载 {release.AssetName}...", "安装器");
        await DownloadFileAsync(release.AssetDownloadUrl, packagePath, release.AssetSizeBytes, progress, cancellationToken)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(release.Sha256))
        {
            progress?.Report(new InstallProgressReport("校验中", 70, Detail: "正在校验 SHA-256..."));
            var actual = await ComputeSha256Async(packagePath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actual, release.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(packagePath);
                throw new InvalidOperationException(
                    $"安装包 SHA-256 校验失败（期望 {release.Sha256}，实际 {actual}），已删除下载文件。");
            }
            _logs.LogInfo(id, "安装包 SHA-256 校验通过。", "安装器");
        }
        return FixPackageExtension(packagePath);
    }

    /// <summary>
    /// Renames a downloaded package whose extension does not match its content (MirrorChyan links carry no
    /// file name, so the catalog's packageExtension is a guess that goes stale when a project changes what
    /// it ships). Windows only runs an installer and msiexec only opens a package with the right extension.
    /// </summary>
    public static string FixPackageExtension(string packagePath)
    {
        var expected = PackageFormatDetector.ExtensionFor(PackageFormatDetector.Detect(packagePath));
        if (expected is null || string.Equals(Path.GetExtension(packagePath), expected, StringComparison.OrdinalIgnoreCase))
            return packagePath;

        var renamed = Path.ChangeExtension(packagePath, expected);
        File.Move(packagePath, renamed, overwrite: true);
        return renamed;
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        var hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task InstallLocalPackageAsync(
        ScriptManifest manifest,
        string packagePath,
        string installDir,
        IProgress<InstallProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var installerType = ResolveInstallerType(manifest.Source.InstallerType, packagePath);
        if (manifest.Source.InstallerType != InstallerType.Auto && installerType != manifest.Source.InstallerType)
        {
            _logs.LogWarning(
                manifest.Id,
                $"安装包「{Path.GetFileName(packagePath)}」的实际格式与配置（{manifest.Source.InstallerType}）不符，已按实际格式 {installerType} 安装。",
                "安装器");
        }
        _logs.LogInfo(manifest.Id, $"Installing '{Path.GetFileName(packagePath)}' using mode {installerType}...", "Installer");

        switch (installerType)
        {
            case InstallerType.Archive:
                await ExtractArchiveAsync(
                    packagePath,
                    installDir,
                    manifest.Source.StripTopLevelDirectory,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                // Some MirrorChyan archives wrap a standalone installer (e.g. BetterGI's Kachina
                // installer .exe) inside a .zip. When silentArgs is configured and the target
                // executable is not yet present, run the extracted installer and clean it up.
                if (!string.IsNullOrWhiteSpace(manifest.Source.SilentArgs) &&
                    !File.Exists(_paths.ResolveExecutablePath(manifest)))
                {
                    var candidateFileNames = manifest.GetExecutableCandidates()
                        .Select(Path.GetFileName)
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var wrappedInstaller = Directory.EnumerateFiles(installDir, "*.exe", SearchOption.TopDirectoryOnly)
                        .FirstOrDefault(f => !candidateFileNames.Contains(Path.GetFileName(f)));
                    if (wrappedInstaller is not null)
                    {
                        await RunHeadlessInstallerAsync(
                            manifest.Id,
                            wrappedInstaller,
                            BuildInstallerArgs(manifest.Source.SilentArgs, string.Empty, installDir, wrappedInstaller),
                            installDir,
                            progress,
                            cancellationToken).ConfigureAwait(false);
                        try { File.Delete(wrappedInstaller); } catch { }
                    }
                }
                break;

            case InstallerType.Msi:
                await RunHeadlessInstallerAsync(
                    manifest.Id,
                    "msiexec.exe",
                    BuildInstallerArgs(
                        manifest.Source.SilentArgs,
                        $"/i \"{packagePath}\" /qn /norestart TARGETDIR=\"{installDir}\"",
                        installDir,
                        packagePath),
                    installDir,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                break;

            case InstallerType.InnoSetup:
                await RunHeadlessInstallerAsync(
                    manifest.Id,
                    packagePath,
                    BuildInstallerArgs(
                        manifest.Source.SilentArgs,
                        "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=\"{installDir}\"",
                        installDir,
                        packagePath),
                    installDir,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                break;

            case InstallerType.Nsis:
                await RunHeadlessInstallerAsync(
                    manifest.Id,
                    packagePath,
                    BuildInstallerArgs(
                        manifest.Source.SilentArgs,
                        "/S /D={installDir}",
                        installDir,
                        packagePath),
                    installDir,
                    progress,
                    cancellationToken).ConfigureAwait(false);
                break;

            case InstallerType.PortableExecutable:
                Directory.CreateDirectory(installDir);
                File.Copy(packagePath, SafeCombine(Path.GetFullPath(installDir), manifest.Executable), overwrite: true);
                progress?.Report(new InstallProgressReport("Copied", 95));
                break;

            case InstallerType.Executable:
                if (string.IsNullOrWhiteSpace(manifest.Source.SilentArgs) &&
                    manifest.GetExecutableCandidates().Any(exe =>
                        string.Equals(Path.GetFileName(packagePath), Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase)))
                {
                    Directory.CreateDirectory(installDir);
                    File.Copy(packagePath, Path.Combine(installDir, Path.GetFileName(packagePath)), overwrite: true);
                    progress?.Report(new InstallProgressReport("Copied", 95, Detail: Path.GetFileName(packagePath)));
                }
                else
                {
                    await RunHeadlessInstallerAsync(
                        manifest.Id,
                        packagePath,
                        BuildInstallerArgs(
                            manifest.Source.SilentArgs,
                            "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /DIR=\"{installDir}\"",
                            installDir,
                            packagePath),
                        installDir,
                        progress,
                        cancellationToken).ConfigureAwait(false);
                }
                break;

            default:
                throw new NotSupportedException($"Unsupported installer type: {installerType}");
        }
    }

    /// <summary>
    /// How to install <paramref name="packagePath"/>. The file's content wins over the catalog when they
    /// disagree on the kind of package (an archive, an MSI, or an installer .exe), so a project that
    /// changes what it ships, such as an ok-script project moving between "setup.exe" and "full.zip",
    /// still installs and updates. Within the same kind the configured type is kept, since it may come
    /// with custom silent arguments.
    /// </summary>
    public static InstallerType ResolveInstallerType(InstallerType configured, string packagePath)
    {
        var detected = File.Exists(packagePath) ? PackageFormatDetector.Detect(packagePath) : PackageFormat.Unknown;
        return ResolveInstallerType(configured, packagePath, detected);
    }

    public static InstallerType ResolveInstallerType(InstallerType configured, string packagePath, PackageFormat detected)
    {
        // A portable download must never fall through to running an installer.
        if (configured == InstallerType.PortableExecutable)
            return detected == PackageFormat.Executable ? configured
                : throw new InvalidDataException("Expected a standalone executable.");

        if (PackageFormatDetector.InstallerTypeFor(detected) is { } fromContent)
        {
            if (configured == InstallerType.Auto || Family(configured) != Family(fromContent))
                return fromContent;
            return configured;
        }

        if (configured != InstallerType.Auto)
            return configured;

        var ext = Path.GetExtension(packagePath).ToLowerInvariant();
        return ext switch
        {
            ".zip" or ".7z" or ".tar" or ".gz" or ".rar" => InstallerType.Archive,
            ".msi" => InstallerType.Msi,
            ".exe" => InstallerType.Executable,
            _ => InstallerType.Archive
        };
    }

    private static int Family(InstallerType type) => type switch
    {
        InstallerType.Archive => 0,
        InstallerType.Msi => 1,
        _ => 2 // NSIS, Inno Setup and other executables
    };

    public static string BuildInstallerArgs(string? customTemplate, string defaultTemplate, string installDir, string packagePath)
    {
        var template = string.IsNullOrWhiteSpace(customTemplate) ? defaultTemplate : customTemplate;
        return template
            .Replace("{installDir}", installDir, StringComparison.OrdinalIgnoreCase)
            .Replace("{packagePath}", packagePath, StringComparison.OrdinalIgnoreCase);
    }

    private async Task DownloadFileAsync(
        string url,
        string destinationPath,
        long expectedSize,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        // Report before waiting for headers so even a stalled connection can be detected.
        progress?.Report(new InstallProgressReport("下载中", 0, TotalBytes: expectedSize, IsDownloading: true));
        using var response = await ReadNetworkAsync<HttpResponseMessage>(
            ct => new(_http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)), cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? expectedSize;
        if (totalBytes != expectedSize)
            progress?.Report(new InstallProgressReport("下载中", 0, TotalBytes: totalBytes, IsDownloading: true));
        var tempPath = destinationPath + ".part";

        try
        {
            await using (var sourceStream = await ReadNetworkAsync<Stream>(
                ct => new(response.Content.ReadAsStreamAsync(ct)), cancellationToken).ConfigureAwait(false))
            await using (var targetStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                int read;
                var lastReported = DateTimeOffset.MinValue;

                Func<CancellationToken, ValueTask<int>> readChunk = ct => sourceStream.ReadAsync(buffer, ct);
                while ((read = await ReadNetworkAsync(readChunk, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await targetStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    totalRead += read;

                    var now = DateTimeOffset.UtcNow;
                    if ((now - lastReported).TotalMilliseconds >= 120)
                    {
                        lastReported = now;
                        var pct = totalBytes > 0 ? Math.Clamp((double)totalRead / totalBytes * 70.0, 0, 70) : 35;
                        progress?.Report(new InstallProgressReport(
                            "下载中",
                            pct,
                            totalRead,
                            totalBytes,
                            FormatTransfer(totalRead, totalBytes),
                            IsDownloading: true));
                    }
                }
            }
        }
        catch
        {
            // Cancelled or failed: don't leave a partial download behind.
            try { File.Delete(tempPath); } catch { }
            throw;
        }

        File.Move(tempPath, destinationPath, overwrite: true);
        progress?.Report(new InstallProgressReport("下载完成", 70, expectedSize, expectedSize, Path.GetFileName(destinationPath)));
    }

    public static Task ExtractArchiveAsync(
        string archivePath,
        string destinationDirectory,
        bool stripTopLevelDirectory,
        IProgress<InstallProgressReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            Directory.CreateDirectory(destinationDirectory);
            // Go by the content, not the name: a catalog's packageExtension can be stale (a
            // MirrorChyan resource that moved from .7z to .zip is still saved as .7z), and
            // SharpCompress cannot stream a zip through ExtractAllEntries.
            if (IsZipFile(archivePath))
            {
                ExtractZip(archivePath, destinationDirectory, stripTopLevelDirectory, progress, cancellationToken);
            }
            else
            {
                ExtractWithSharpCompress(archivePath, destinationDirectory, stripTopLevelDirectory, progress, cancellationToken);
            }
        }, cancellationToken);
    }

    /// <summary>Whether <paramref name="path"/> starts with a zip signature ("PK\x03\x04", or "PK\x05\x06" when empty).</summary>
    public static bool IsZipFile(string path)
    {
        Span<byte> head = stackalloc byte[4];
        using var stream = File.OpenRead(path);
        if (stream.ReadAtLeast(head, 4, throwOnEndOfStream: false) < 4)
            return false;
        return head[0] == (byte)'P' && head[1] == (byte)'K'
            && ((head[2] == 3 && head[3] == 4) || (head[2] == 5 && head[3] == 6));
    }

    private static void ExtractZip(
        string archivePath,
        string destinationDirectory,
        bool stripTopLevelDirectory,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var fileEntries = zip.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .ToList();

        var commonPrefix = stripTopLevelDirectory
            ? DetectSingleRootPrefix(fileEntries.Select(e => e.FullName))
            : null;

        var destFull = Path.GetFullPath(destinationDirectory);
        for (var i = 0; i < fileEntries.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = fileEntries[i];
            var relativePath = StripPrefix(entry.FullName, commonPrefix);
            if (string.IsNullOrWhiteSpace(relativePath))
                continue;

            var targetPath = SafeCombine(destFull, relativePath);
            var targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetDir))
                Directory.CreateDirectory(targetDir);

            PrepareTargetFile(targetPath);
            entry.ExtractToFile(targetPath, overwrite: true);
            // Entries made on Windows keep their DOS attributes in the low byte.
            ApplyArchiveAttributes(targetPath, entry.ExternalAttributes & 0xFF);

            if (i % 10 == 0 || i == fileEntries.Count - 1)
            {
                var pct = 70.0 + (double)(i + 1) / Math.Max(1, fileEntries.Count) * 28.0;
                progress?.Report(new InstallProgressReport("解压中", pct, Detail: $"{i + 1}/{fileEntries.Count} 个文件"));
            }
        }
    }

    private static void ExtractWithSharpCompress(
        string archivePath,
        string destinationDirectory,
        bool stripTopLevelDirectory,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        var entries = archive.Entries
            .Where(e => !e.IsDirectory && !string.IsNullOrWhiteSpace(e.Key))
            .ToList();

        var commonPrefix = stripTopLevelDirectory
            ? DetectSingleRootPrefix(entries.Select(e => e.Key!))
            : null;

        var destFull = Path.GetFullPath(destinationDirectory);
        var total = entries.Count;
        var done = 0;

        // Read entries sequentially: opening each entry on its own in a solid 7z archive makes
        // SharpCompress re-decompress the block from its start every time (quadratic; OK-WW's
        // ~97k-file archive would take hours).
        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            if (entry.IsDirectory || string.IsNullOrWhiteSpace(entry.Key))
                continue;

            var relativePath = StripPrefix(entry.Key, commonPrefix);
            if (string.IsNullOrWhiteSpace(relativePath))
                continue;

            var targetPath = SafeCombine(destFull, relativePath);
            var targetDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(targetDir))
                Directory.CreateDirectory(targetDir);

            PrepareTargetFile(targetPath);
            using (var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                reader.WriteEntryTo(output);
            }
            ApplyArchiveAttributes(targetPath, entry.Attrib);

            done++;
            if (done % 200 == 0 || done == total)
            {
                var pct = 70.0 + (double)done / Math.Max(1, total) * 28.0;
                progress?.Report(new InstallProgressReport("解压中", pct, Detail: $"{done}/{total} 个文件"));
            }
        }
    }

    private async Task RunHeadlessInstallerAsync(
        string scriptId,
        string fileName,
        string arguments,
        string workingDirectory,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new InstallProgressReport("正在运行安装程序", 80, Detail: $"{Path.GetFileName(fileName)} {arguments}"));
        _logs.LogInfo(scriptId, $"执行静默安装程序: \"{fileName}\" {arguments}", "安装器");

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start installer '{fileName}'.");

        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Installer exited with code {process.ExitCode}.");
        }

        progress?.Report(new InstallProgressReport("安装程序完成", 95));
    }

    private static string? DetectSingleRootPrefix(IEnumerable<string> entryPaths)
    {
        string? root = null;
        foreach (var raw in entryPaths)
        {
            var normalized = raw.Replace('\\', '/').TrimStart('/');
            var slashIndex = normalized.IndexOf('/');
            if (slashIndex <= 0)
            {
                return null;
            }

            var candidate = normalized[..(slashIndex + 1)];
            if (root is null)
            {
                root = candidate;
            }
            else if (!string.Equals(root, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return root;
    }

    private static string StripPrefix(string entryPath, string? prefix)
    {
        var normalized = entryPath.Replace('\\', '/').TrimStart('/');
        if (!string.IsNullOrEmpty(prefix) && normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[prefix.Length..];
        }

        return normalized.Replace('/', Path.DirectorySeparatorChar);
    }

    public const string IncrementalChangesFileName = "changes.json";

    private sealed class IncrementalChanges
    {
        [System.Text.Json.Serialization.JsonPropertyName("added")] public List<string>? Added { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("modified")] public List<string>? Modified { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("deleted")] public List<string>? Deleted { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("added_dir")] public List<string>? AddedDir { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("deleted_dir")] public List<string>? DeletedDir { get; set; }
    }

    /// <summary>
    /// Applies a MirrorChyan incremental package (https://github.com/MirrorChyan/docs/blob/main/Incremental.md):
    /// extracts it to a temporary folder, checks every path in it and in its changes.json, deletes
    /// the files and then the empty folders that changes.json lists, and copies the added and
    /// modified files over <paramref name="installDirectory"/>. Folders that still hold files are
    /// kept, so user data is never deleted recursively. With <paramref name="stripTopLevelDirectory"/>
    /// (the source's setting, so the full archive's top folder was stripped on install) a top folder
    /// shared by every path of the package is stripped the same way.
    /// </summary>
    public static async Task ApplyIncrementalPackageAsync(
        string packagePath,
        string installDirectory,
        IProgress<InstallProgressReport>? progress = null,
        CancellationToken cancellationToken = default,
        bool stripTopLevelDirectory = false)
    {
        var stagingDir = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(packagePath))!,
            Path.GetFileNameWithoutExtension(packagePath) + ".incremental");
        if (Directory.Exists(stagingDir))
            Directory.Delete(stagingDir, recursive: true);

        try
        {
            await ExtractArchiveAsync(packagePath, stagingDir, stripTopLevelDirectory: false, progress, cancellationToken)
                .ConfigureAwait(false);

            await Task.Run(() => ApplyExtractedIncrementalPackage(stagingDir, installDirectory, stripTopLevelDirectory, progress, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            try { Directory.Delete(stagingDir, recursive: true); } catch { /* best effort */ }
        }
    }

    private static void ApplyExtractedIncrementalPackage(
        string stagingDir,
        string installDirectory,
        bool stripTopLevelDirectory,
        IProgress<InstallProgressReport>? progress,
        CancellationToken cancellationToken)
    {
        // changes.json sits at the package root; tolerate one wrapping folder.
        var packageRoot = stagingDir;
        if (!File.Exists(Path.Combine(packageRoot, IncrementalChangesFileName)))
        {
            var dirs = Directory.GetDirectories(stagingDir);
            if (Directory.GetFiles(stagingDir).Length == 0 && dirs.Length == 1
                && File.Exists(Path.Combine(dirs[0], IncrementalChangesFileName)))
                packageRoot = dirs[0];
            else
                throw new InvalidOperationException($"增量更新包中缺少 {IncrementalChangesFileName}。");
        }

        var changesPath = Path.Combine(packageRoot, IncrementalChangesFileName);
        var changes = System.Text.Json.JsonSerializer.Deserialize<IncrementalChanges>(File.ReadAllText(changesPath))
            ?? throw new InvalidOperationException($"无法解析增量更新包中的 {IncrementalChangesFileName}。");

        var installFull = Path.GetFullPath(installDirectory);
        Directory.CreateDirectory(installFull);

        var packageRelFiles = Directory.EnumerateFiles(packageRoot, "*", SearchOption.AllDirectories)
            .Where(f => !string.Equals(Path.GetFullPath(f), Path.GetFullPath(changesPath), StringComparison.OrdinalIgnoreCase))
            .Select(f => (Source: f, Relative: Path.GetRelativePath(packageRoot, f).Replace('\\', '/')))
            .ToList();
        var top = stripTopLevelDirectory
            ? DetectIncrementalTopFolder(packageRelFiles.Select(f => f.Relative), changes, installFull)
            : null;
        // A path relative to the install: without the top folder; null for the top folder itself.
        string? InInstall(string path)
        {
            if (top is null)
                return path;
            var normalized = path.Replace('\\', '/').Trim('/');
            return normalized.Length == top.Length ? null : normalized[(top.Length + 1)..];
        }
        List<string> Targets(List<string>? paths) => (paths ?? [])
            .Select(InInstall).OfType<string>().Select(p => SafeCombineChangePath(installFull, p)).ToList();

        // Check every path before touching the install directory.
        var deletedFiles = Targets(changes.Deleted);
        var deletedDirs = Targets(changes.DeletedDir);
        var addedDirs = Targets(changes.AddedDir);
        Targets(changes.Added);
        Targets(changes.Modified);

        var packageFiles = packageRelFiles
            .Select(f => (f.Source, Relative: InInstall(f.Relative)))
            .Where(f => f.Relative is not null)
            .Select(f => (f.Source, Target: SafeCombine(installFull, f.Relative!.Replace('/', Path.DirectorySeparatorChar))))
            .ToList();

        progress?.Report(new InstallProgressReport("应用增量更新", 90, Detail: $"删除 {deletedFiles.Count} 个文件"));
        foreach (var path in deletedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(path))
                continue; // listed as a file but is a folder: leave it, folders go through deleted_dir
            if (!File.Exists(path))
                continue;
            PrepareTargetFile(path);
            File.Delete(path);
        }

        foreach (var dir in deletedDirs.OrderByDescending(d => d.Length))
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }

        foreach (var dir in addedDirs)
            Directory.CreateDirectory(dir);

        for (var i = 0; i < packageFiles.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (source, target) = packageFiles[i];
            var targetDir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(targetDir))
                Directory.CreateDirectory(targetDir);
            PrepareTargetFile(target);
            File.Copy(source, target, overwrite: true);

            if (i % 200 == 0 || i == packageFiles.Count - 1)
            {
                var pct = 90.0 + (double)(i + 1) / Math.Max(1, packageFiles.Count) * 8.0;
                progress?.Report(new InstallProgressReport("应用增量更新", pct, Detail: $"{i + 1}/{packageFiles.Count} 个文件"));
            }
        }
    }

    /// <summary>
    /// The top folder of an incremental package made against an archive whose top folder was
    /// stripped on install (MirrorChyan lists paths from the archive root, e.g.
    /// "ok-script-app/data/apps/..."): the first segment shared by every package file and
    /// changes.json path, or null. When the install itself has a folder of that name, it is the
    /// top folder only if the listed modified and deleted files exist without it rather than with it.
    /// </summary>
    private static string? DetectIncrementalTopFolder(
        IEnumerable<string> packageFiles, IncrementalChanges changes, string installFull)
    {
        var listed = (changes.Added ?? []).Concat(changes.Modified ?? []).Concat(changes.Deleted ?? [])
            .Concat(changes.AddedDir ?? []).Concat(changes.DeletedDir ?? []);
        string? top = null;
        var nested = false;
        foreach (var raw in packageFiles.Concat(listed))
        {
            var path = raw.Replace('\\', '/').Trim('/');
            var slash = path.IndexOf('/');
            var first = slash < 0 ? path : path[..slash];
            if (first.Length == 0 || first is "." or "..")
                return null;
            if (top is null)
                top = first;
            else if (!string.Equals(top, first, StringComparison.OrdinalIgnoreCase))
                return null;
            nested |= slash > 0;
        }

        if (top is null || !nested)
            return null;
        if (!Directory.Exists(Path.Combine(installFull, top)))
            return top;

        var existing = (changes.Modified ?? []).Concat(changes.Deleted ?? [])
            .Select(p => p.Replace('\\', '/').Trim('/'))
            .Where(p => p.Length > top.Length)
            .ToList();
        var withoutTop = existing.Count(p => File.Exists(Path.Combine(installFull, p[(top.Length + 1)..])));
        var asListed = existing.Count(p => File.Exists(Path.Combine(installFull, p)));
        return withoutTop > asListed ? top : null;
    }

    /// <summary>A changes.json path ("/"-separated, relative to the install root) as a full path inside it.</summary>
    private static string SafeCombineChangePath(string installFull, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath)
            || relativePath.Contains(':') || relativePath.StartsWith("//") || relativePath.StartsWith(@"\\"))
            throw new InvalidOperationException($"增量更新包中的路径无效: '{relativePath}'。");
        return SafeCombine(installFull, relativePath.Replace('/', Path.DirectorySeparatorChar));
    }

    private const FileAttributes BlockingAttributes =
        FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;

    /// <summary>
    /// Makes an existing file at <paramref name="path"/> replaceable. Windows refuses to overwrite a
    /// read-only file, and a hidden or system file unless the new file has the same attributes, with
    /// "Access to the path is denied" (e.g. MSYS symlink files such as Git's <c>devd</c> in ALAS's
    /// toolkit). A symbolic link or junction is removed so the package's file replaces the link
    /// itself instead of being written through it.
    /// </summary>
    public static void PrepareTargetFile(string path)
    {
        FileSystemInfo existing;
        if (File.Exists(path))
            existing = new FileInfo(path);
        else if (Directory.Exists(path))
            existing = new DirectoryInfo(path);
        else
            return;

        if (existing.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            if ((existing.Attributes & BlockingAttributes) != 0)
                existing.Attributes &= ~BlockingAttributes;
            existing.Delete();
            return;
        }

        if (existing is DirectoryInfo)
            throw new IOException($"Cannot replace the folder '{path}' with a file from the package.");

        if ((existing.Attributes & BlockingAttributes) != 0)
            existing.Attributes &= ~BlockingAttributes;
    }

    /// <summary>
    /// Restores the hidden and system attributes stored in the archive. MSYS / Git for Windows only
    /// treats a file such as <c>devd</c> as a symbolic link when it has the system attribute.
    /// Read-only is not restored so later updates and uninstalls can replace or delete the file.
    /// </summary>
    public static void ApplyArchiveAttributes(string path, int? archiveAttributes)
    {
        if (archiveAttributes is not { } raw)
            return;

        var wanted = (FileAttributes)raw & (FileAttributes.Hidden | FileAttributes.System);
        if (wanted == 0)
            return;

        try
        {
            File.SetAttributes(path, File.GetAttributes(path) | wanted);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string SafeCombine(string destinationFull, string relativePath)
    {
        var combined = Path.GetFullPath(Path.Combine(destinationFull, relativePath));
        var rootWithSep = destinationFull.EndsWith(Path.DirectorySeparatorChar)
            ? destinationFull
            : destinationFull + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Blocked path traversal archive entry: '{relativePath}'.");
        }

        return combined;
    }

    private static string FormatTransfer(long current, long total)
    {
        static string FormatBytes(long b)
        {
            if (b >= 1024 * 1024) return $"{b / (1024.0 * 1024.0):F1} MB";
            if (b >= 1024) return $"{b / 1024.0:F1} KB";
            return $"{b} B";
        }

        return total > 0 ? $"{FormatBytes(current)} / {FormatBytes(total)}" : FormatBytes(current);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}

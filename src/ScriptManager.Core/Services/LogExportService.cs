using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Services.Notifications;

namespace ScriptManager.Core.Services;

public sealed record LogExportResult(
    string ArchivePath,
    long SizeBytes,
    DateOnly ExportedDate,
    int LogFileCount,
    int IncludedReportCount,
    int DroppedReportCount,
    bool UsedTempFallback);

/// <summary>
/// Exports the latest day's logs and run reports into a .zip archive (GitHub issues accept .zip, not .7z), keeping the resulting
/// archive within a configurable size budget (default 20 MB) by pruning reports first.
/// </summary>
public static class LogExportService
{
    public const long DefaultMaxArchiveSizeBytes = 20L * 1024 * 1024;

    private static readonly EnumerationOptions LocalEntries = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };

    public static (string DirectoryPath, bool UsedTempFallback) ResolveExportDirectory(string? downloadsDirectoryOverride = null)
    {
        var downloads = downloadsDirectoryOverride ?? TryGetUserDownloadsDirectory();
        if (!string.IsNullOrWhiteSpace(downloads) && Directory.Exists(downloads))
        {
            return (downloads, false);
        }

        var tempDir = Path.GetTempPath();
        Directory.CreateDirectory(tempDir);
        return (tempDir, true);
    }

    public static LogExportResult ExportLatestLogs(
        AppPaths paths,
        long maxArchiveSizeBytes = DefaultMaxArchiveSizeBytes,
        string? downloadsDirectoryOverride = null,
        DateTimeOffset? now = null)
    {
        if (maxArchiveSizeBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxArchiveSizeBytes));

        var logsDir = paths.LogsDirectory;
        if (!IsLocalDirectory(logsDir))
            throw new InvalidOperationException(Loc.Get("Logs_ExportNoFiles"));

        var logFiles = Directory.EnumerateFiles(logsDir, "*.log", LocalEntries)
            .Where(f => !IsLocalOnlyArtifact(Path.GetFileName(f)))
            .Select(f => (Path: f, Date: ParseLogFileDate(f)))
            .ToList();

        var reportsRoot = RunMonitor.ReportsRoot(paths);
        var hasReportsRoot = IsLocalDirectory(reportsRoot);
        var reportDirs = hasReportsRoot
            ? Directory.EnumerateDirectories(reportsRoot, "*", LocalEntries)
                .Where(d => !IsLocalOnlyArtifact(Path.GetFileName(d)))
                // A user-selected split output can also sit beside the reports under another name.
                .Where(d => !File.Exists(Path.Combine(d, "parts.json")) || File.Exists(Path.Combine(d, "report.html")))
                .Select(d => (Path: d, Timestamp: ParseReportTimestamp(d)))
                .Select(x => (x.Path, Date: DateOnly.FromDateTime(x.Timestamp), x.Timestamp))
                .ToList()
            : [];

        if (logFiles.Count == 0 && reportDirs.Count == 0)
            throw new InvalidOperationException(Loc.Get("Logs_ExportNoFiles"));

        var latestDate = logFiles.Select(x => x.Date)
            .Concat(reportDirs.Select(x => x.Date))
            .Max();

        var latestLogs = logFiles
            .Where(x => x.Date == latestDate)
            .Select(x => x.Path)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Sort oldest-first so trimming drops the oldest reports first and preserves the newest.
        var latestReports = reportDirs
            .Where(x => x.Date == latestDate)
            .OrderBy(x => x.Timestamp)
            .ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Path)
            .ToList();

        var historyPath = Path.Combine(reportsRoot, "history.json");
        var includeHistory = hasReportsRoot && File.Exists(historyPath)
            && !File.GetAttributes(historyPath).HasFlag(FileAttributes.ReparsePoint);

        var (outputDir, usedTempFallback) = ResolveExportDirectory(downloadsDirectoryOverride);
        var stamp = (now ?? DateTimeOffset.Now).ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        // Keep all size-trimming passes on a private path on the destination volume.
        var archivePath = Path.Combine(outputDir, $".ok-manager-logs-{Guid.NewGuid():N}.zip");

        var stagingRoot = Path.Combine(Path.GetTempPath(), $"ok-manager-log-export-{Guid.NewGuid():N}");
        var stagingLogsDir = Path.Combine(stagingRoot, "logs");
        var stagingReportsDir = Path.Combine(stagingLogsDir, "reports");

        try
        {
            Directory.CreateDirectory(stagingLogsDir);

            var stagedLogs = new List<string>();
            foreach (var logFile in latestLogs)
            {
                var dest = Path.Combine(stagingLogsDir, Path.GetFileName(logFile));
                if (Path.GetFileName(logFile).StartsWith(NotificationService.LogScriptId + "-", StringComparison.OrdinalIgnoreCase))
                    CopyNotificationLog(logFile, dest);
                else
                    CopyFileShared(logFile, dest);
                stagedLogs.Add(dest);
            }

            var stagedReports = new Queue<string>();
            if (latestReports.Count > 0 || includeHistory)
            {
                Directory.CreateDirectory(stagingReportsDir);
                if (includeHistory)
                {
                    CopyFileShared(historyPath, Path.Combine(stagingReportsDir, "history.json"));
                }

                foreach (var reportDir in latestReports)
                {
                    var destDir = Path.Combine(stagingReportsDir, Path.GetFileName(reportDir));
                    CopyDirectoryShared(reportDir, destDir);
                    stagedReports.Enqueue(destDir);
                }
            }

            var droppedReports = 0;
            CreateZipArchive(stagingRoot, archivePath);
            var archiveSize = new FileInfo(archivePath).Length;

            // If over the size limit, prioritize removing report folders (oldest first).
            while (archiveSize > maxArchiveSizeBytes && stagedReports.Count > 0)
            {
                var oldestReport = stagedReports.Dequeue();
                TryDeleteDirectory(oldestReport);
                droppedReports++;

                if (stagedReports.Count == 0 && !includeHistory)
                {
                    TryDeleteDirectory(stagingReportsDir);
                }

                CreateZipArchive(stagingRoot, archivePath);
                archiveSize = new FileInfo(archivePath).Length;
            }

            // If still over the limit after dropping all report folders, drop history.json as well.
            if (archiveSize > maxArchiveSizeBytes && Directory.Exists(stagingReportsDir))
            {
                TryDeleteDirectory(stagingReportsDir);
                CreateZipArchive(stagingRoot, archivePath);
                archiveSize = new FileInfo(archivePath).Length;
            }

            // Last-resort safeguard: if logs alone exceed the limit, drop the largest non-core logs first.
            while (archiveSize > maxArchiveSizeBytes && stagedLogs.Count > 1)
            {
                var victim = stagedLogs
                    .OrderBy(IsCoreLogFile)
                    .ThenByDescending(f => new FileInfo(f).Length)
                    .First();
                stagedLogs.Remove(victim);
                TryDeleteFile(victim);

                CreateZipArchive(stagingRoot, archivePath);
                archiveSize = new FileInfo(archivePath).Length;
            }

            return new LogExportResult(
                ArchivePath: PublishArchive(archivePath, outputDir, stamp),
                SizeBytes: archiveSize,
                ExportedDate: latestDate,
                LogFileCount: stagedLogs.Count,
                IncludedReportCount: stagedReports.Count,
                DroppedReportCount: droppedReports,
                UsedTempFallback: usedTempFallback);
        }
        catch
        {
            TryDeleteFile(archivePath);
            throw;
        }
        finally
        {
            TryDeleteDirectory(stagingRoot);
        }
    }

    // Publish only the finished archive. A failed export must never delete a previous one.
    private static string PublishArchive(string archivePath, string outputDir, string stamp)
    {
        for (var index = 0; ; index++)
        {
            var suffix = index == 0 ? "" : $"-{index}";
            var destination = Path.Combine(outputDir, $"ok-manager-logs-{stamp}{suffix}.zip");
            try
            {
                File.Move(archivePath, destination, overwrite: false);
                return destination;
            }
            catch (IOException) when (Path.Exists(destination))
            {
                // Another export already owns this name.
            }
        }
    }

    internal static DateOnly ParseLogFileDate(string filePath)
    {
        var stem = Path.GetFileNameWithoutExtension(filePath);
        if (stem.Length >= 9 &&
            stem[^9] == '-' &&
            DateOnly.TryParseExact(stem[^8..], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return parsed;
        }

        return DateOnly.FromDateTime(File.GetLastWriteTime(filePath));
    }

    internal static DateTime ParseReportTimestamp(string dirPath)
    {
        var name = Path.GetFileName(dirPath);
        return RunMonitor.TryParseReportName(name, out _, out var startedAt)
            ? startedAt.LocalDateTime
            : Directory.GetLastWriteTime(dirPath);
    }

    private static bool IsCoreLogFile(string filePath)
    {
        var name = Path.GetFileName(filePath);
        return name.StartsWith("system-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("child-session-", StringComparison.OrdinalIgnoreCase);
    }

    private static string? TryGetUserDownloadsDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
                if (key?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") is string raw &&
                    !string.IsNullOrWhiteSpace(raw))
                {
                    var expanded = Environment.ExpandEnvironmentVariables(raw).Trim();
                    if (!string.IsNullOrWhiteSpace(expanded))
                        return expanded;
                }
            }
            catch
            {
                // Fall back to %USERPROFILE%\Downloads.
            }
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(profile) ? null : Path.Combine(profile, "Downloads");
    }

    private static void CreateZipArchive(string stagingRoot, string outputArchivePath)
    {
        TryDeleteFile(outputArchivePath);

        var tarExe = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.SystemDirectory, "tar.exe")
            : "tar";
        if (OperatingSystem.IsWindows() && !File.Exists(tarExe))
            tarExe = "tar.exe";

        var psi = new ProcessStartInfo
        {
            FileName = tarExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-a");
        psi.ArgumentList.Add("-cf");
        psi.ArgumentList.Add(outputArchivePath);
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(stagingRoot);
        psi.ArgumentList.Add("logs");

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start tar.exe to create .zip archive.");

        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        if (proc.ExitCode != 0 || !File.Exists(outputArchivePath))
        {
            throw new InvalidOperationException(
                $"Creating .zip archive failed (exit {proc.ExitCode}): {stderr.Trim()}");
        }
    }

    private static void CopyNotificationLog(string sourcePath, string destinationPath)
    {
        // Earlier versions included the full OneBot recipient and sometimes echoed it in the provider error.
        using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(src);
        using var writer = new StreamWriter(destinationPath);
        while (reader.ReadLine() is { } line)
        {
            foreach (Match match in Regex.Matches(line, @"(?:user_id|group_id)=([^\s:;,]+)"))
                line = line.Replace(match.Groups[1].Value, "***", StringComparison.Ordinal);
            writer.WriteLine(line);
        }
    }

    private static void CopyFileShared(string sourcePath, string destinationPath)
    {
        using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None);
        src.CopyTo(dst);
    }

    private static bool IsLocalDirectory(string path) =>
        Directory.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    // Match one relative component at a time. Never descend into a live encoder's scratch
    // directory, which can disappear before the next enumeration or contain raw frames.
    private static bool IsLocalOnlyArtifact(string name) =>
        name.StartsWith(".video-", StringComparison.OrdinalIgnoreCase)
        || name.Equals("replay-parts", StringComparison.OrdinalIgnoreCase)
        || name.Equals("parts.json", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".pending", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);

    private static void CopyDirectoryShared(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var entry in new DirectoryInfo(sourceDir).EnumerateFileSystemInfos("*", LocalEntries))
        {
            if (IsLocalOnlyArtifact(entry.Name)) continue;
            var dest = Path.Combine(destinationDir, entry.Name);
            if (entry is DirectoryInfo)
                CopyDirectoryShared(entry.FullName, dest);
            else
                CopyFileShared(entry.FullName, dest);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}

using ScriptManager.Core.Services;
using SharpCompress.Archives;

namespace ScriptManager.Tests;

public class LogExportServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"okm-log-export-tests-{Guid.NewGuid():N}");

    public LogExportServiceTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void ExportLatestLogs_IncludesOnlyLatestDayLogsAndReports()
    {
        var paths = new AppPaths(Path.Combine(_tempRoot, "app"));
        paths.EnsureDirectoriesExist();
        var downloadsDir = Path.Combine(_tempRoot, "downloads");
        Directory.CreateDirectory(downloadsDir);

        File.WriteAllText(Path.Combine(paths.LogsDirectory, "system-20261204.log"), "old system log");
        File.WriteAllText(Path.Combine(paths.LogsDirectory, "system-20261205.log"), "latest system log");
        File.WriteAllText(Path.Combine(paths.LogsDirectory, "child-session-20261205.log"), "latest child log");

        var reportsRoot = RunMonitor.ReportsRoot(paths);
        Directory.CreateDirectory(reportsRoot);
        File.WriteAllText(Path.Combine(reportsRoot, "history.json"), "[]");

        var oldReport = Path.Combine(reportsRoot, "okww-20261204-100000");
        Directory.CreateDirectory(oldReport);
        File.WriteAllText(Path.Combine(oldReport, "report.html"), "<html>old</html>");

        var latestReport = Path.Combine(reportsRoot, "okww-20261205-120000");
        Directory.CreateDirectory(latestReport);
        File.WriteAllText(Path.Combine(latestReport, "report.html"), "<html>latest</html>");

        var result = LogExportService.ExportLatestLogs(
            paths,
            downloadsDirectoryOverride: downloadsDir,
            now: new DateTimeOffset(2026, 12, 5, 17, 30, 0, TimeSpan.FromHours(8)));

        Assert.False(result.UsedTempFallback);
        Assert.StartsWith(downloadsDir, result.ArchivePath, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".zip", result.ArchivePath, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(result.ArchivePath));
        Assert.Equal(new DateOnly(2026, 12, 5), result.ExportedDate);
        Assert.Equal(2, result.LogFileCount);
        Assert.Equal(1, result.IncludedReportCount);
        Assert.Equal(0, result.DroppedReportCount);

        var entries = ReadArchiveEntries(result.ArchivePath);
        Assert.Contains(entries, e => e.EndsWith("system-20261205.log", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => e.EndsWith("child-session-20261205.log", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => e.Contains("okww-20261205-120000", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries, e => e.Contains("20261204", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExportLatestLogs_PreservesBothArchivesWhenExportedInTheSameSecond()
    {
        var paths = new AppPaths(Path.Combine(_tempRoot, "app"));
        paths.EnsureDirectoriesExist();
        var log = Path.Combine(paths.LogsDirectory, "system-20261205.log");
        var now = DateTimeOffset.Now;
        File.WriteAllText(log, "first");
        var first = LogExportService.ExportLatestLogs(paths, downloadsDirectoryOverride: _tempRoot, now: now);
        var original = File.ReadAllBytes(first.ArchivePath);

        File.WriteAllText(log, "second");
        var second = LogExportService.ExportLatestLogs(paths, downloadsDirectoryOverride: _tempRoot, now: now);

        Assert.NotEqual(first.ArchivePath, second.ArchivePath);
        Assert.Equal(original, File.ReadAllBytes(first.ArchivePath));
        using var archive = System.IO.Compression.ZipFile.OpenRead(second.ArchivePath);
        using var reader = new StreamReader(Assert.Single(archive.Entries, e => e.Name == Path.GetFileName(log)).Open());
        Assert.Equal("second", reader.ReadToEnd());
    }

    [Fact]
    public void ExportLatestLogs_FailedRetryDoesNotDeletePreviousArchive()
    {
        var paths = new AppPaths(Path.Combine(_tempRoot, "app"));
        paths.EnsureDirectoriesExist();
        var log = Path.Combine(paths.LogsDirectory, "system-20261205.log");
        var now = DateTimeOffset.Now;
        File.WriteAllText(log, "first");
        var first = LogExportService.ExportLatestLogs(paths, downloadsDirectoryOverride: _tempRoot, now: now);
        var original = File.ReadAllBytes(first.ArchivePath);

        using var locked = File.Open(log, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.ThrowsAny<IOException>(() => LogExportService.ExportLatestLogs(paths, downloadsDirectoryOverride: _tempRoot, now: now));
        Assert.Equal(original, File.ReadAllBytes(first.ArchivePath));
    }

    [Fact]
    public void ExportLatestLogs_RedactsLegacyOneBotRecipientsOnlyInArchive()
    {
        var paths = new AppPaths(Path.Combine(_tempRoot, "app"));
        paths.EnsureDirectoriesExist();
        var source = Path.Combine(paths.LogsDirectory, "notification-20261205.log");
        const string original = "user_id=OpenIdABC: invalid URI; group_id=123456: group 123456 unavailable";
        File.WriteAllText(source, original);
        var result = LogExportService.ExportLatestLogs(paths, downloadsDirectoryOverride: _tempRoot);
        using var archive = System.IO.Compression.ZipFile.OpenRead(result.ArchivePath);
        var entry = Assert.Single(archive.Entries, e => e.Name == Path.GetFileName(source));
        using var reader = new StreamReader(entry.Open());
        Assert.Equal("user_id=***: invalid URI; group_id=***: group *** unavailable", reader.ReadLine());
        Assert.Equal(original, File.ReadAllText(source));
    }

    [Fact]
    public void ExportLatestLogs_FallsBackToTempDirectory_WhenDownloadsMissing()
    {
        var paths = new AppPaths(Path.Combine(_tempRoot, "app-temp"));
        paths.EnsureDirectoriesExist();
        File.WriteAllText(Path.Combine(paths.LogsDirectory, "system-20261205.log"), "hello");

        var missingDownloads = Path.Combine(_tempRoot, "non-existent-downloads");
        var result = LogExportService.ExportLatestLogs(
            paths,
            downloadsDirectoryOverride: missingDownloads);

        try
        {
            Assert.True(result.UsedTempFallback);
            Assert.StartsWith(Path.GetTempPath(), result.ArchivePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(result.ArchivePath));
        }
        finally
        {
            if (File.Exists(result.ArchivePath))
                File.Delete(result.ArchivePath);
        }
    }

    [Fact]
    public async Task ConcurrentExports_PublishDistinctCompleteArchivesWithoutTemporaryFiles()
    {
        var paths = new AppPaths(Path.Combine(_tempRoot, "app"));
        paths.EnsureDirectoriesExist();
        var log = Path.Combine(paths.LogsDirectory, "system-20261205.log");
        File.WriteAllText(log, "shared log");
        var now = DateTimeOffset.Now;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exports = Enumerable.Range(0, 4).Select(async _ =>
        {
            await start.Task.ConfigureAwait(false);
            return LogExportService.ExportLatestLogs(paths, downloadsDirectoryOverride: _tempRoot, now: now);
        }).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(exports);

        Assert.Equal(4, results.Select(r => r.ArchivePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(4, Directory.GetFiles(_tempRoot, "*.zip").Length);
        foreach (var result in results)
        {
            Assert.StartsWith("ok-manager-logs-", Path.GetFileName(result.ArchivePath));
            using var archive = System.IO.Compression.ZipFile.OpenRead(result.ArchivePath);
            using var reader = new StreamReader(Assert.Single(archive.Entries, e => e.Name == Path.GetFileName(log)).Open());
            Assert.Equal("shared log", reader.ReadToEnd());
        }
    }

    [Fact]
    public void ExportLatestLogs_DropsReportsFirst_WhenExceedingSizeBudget()
    {
        var paths = new AppPaths(Path.Combine(_tempRoot, "app-limit"));
        paths.EnsureDirectoriesExist();
        var downloadsDir = Path.Combine(_tempRoot, "downloads-limit");
        Directory.CreateDirectory(downloadsDir);

        File.WriteAllText(Path.Combine(paths.LogsDirectory, "system-20261205.log"), "tiny system log");

        var reportsRoot = RunMonitor.ReportsRoot(paths);
        var rng = new Random(42);

        // Two incompressible report blobs (~120 KB each) with a 150 KB budget:
        // oldest report should be dropped while keeping the newest report and the log file.
        var olderReport = Path.Combine(reportsRoot, "okww-20261205-090000");
        Directory.CreateDirectory(olderReport);
        var olderBytes = new byte[120 * 1024];
        rng.NextBytes(olderBytes);
        File.WriteAllBytes(Path.Combine(olderReport, "frame.bin"), olderBytes);

        var newerReport = Path.Combine(reportsRoot, "okww-20261205-150000");
        Directory.CreateDirectory(newerReport);
        var newerBytes = new byte[60 * 1024];
        rng.NextBytes(newerBytes);
        File.WriteAllBytes(Path.Combine(newerReport, "frame.bin"), newerBytes);

        const long budgetBytes = 100 * 1024;
        var result = LogExportService.ExportLatestLogs(
            paths,
            maxArchiveSizeBytes: budgetBytes,
            downloadsDirectoryOverride: downloadsDir);

        Assert.True(result.SizeBytes <= budgetBytes, $"Expected <= {budgetBytes}, got {result.SizeBytes}");
        Assert.Equal(1, result.LogFileCount);
        Assert.Equal(1, result.IncludedReportCount);
        Assert.Equal(1, result.DroppedReportCount);

        var entries = ReadArchiveEntries(result.ArchivePath);
        Assert.Contains(entries, e => e.EndsWith("system-20261205.log", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entries, e => e.Contains("okww-20261205-150000", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entries, e => e.Contains("okww-20261205-090000", StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> ReadArchiveEntries(string archivePath)
    {
        using var archive = ArchiveFactory.OpenArchive(archivePath);
        return archive.Entries
            .Where(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Key))
            .Select(e => e.Key!.Replace('\\', '/'))
            .ToList();
    }
}

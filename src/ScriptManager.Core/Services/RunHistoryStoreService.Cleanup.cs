using System.Globalization;
using System.Text.Json;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public enum ReportRange { All, ThreeDays, SevenDays, OneMonth }

public sealed partial class RunHistoryStoreService
{
    // The IO semaphore alone cannot cover the interval between starting a script and
    // writing its history. Runs may overlap each other, but never a cleanup.
    private readonly object _activityLock = new();
    private int _activeRuns;
    private TaskCompletionSource? _cleanup;

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    public async ValueTask<IDisposable> EnterRunAsync()
    {
        while (true)
        {
            Task pending;
            lock (_activityLock)
            {
                if (_cleanup is null)
                {
                    _activeRuns++;
                    return new Lease(() => { lock (_activityLock) _activeRuns--; });
                }
                pending = _cleanup.Task;
            }
            await pending.ConfigureAwait(false);
        }
    }

    public IDisposable? TryBeginCleanup()
    {
        lock (_activityLock)
        {
            if (_activeRuns != 0 || _cleanup is not null) return null;
            var done = _cleanup = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return new Lease(() =>
            {
                lock (_activityLock) _cleanup = null;
                done.SetResult();
            });
        }
    }

    // Never turn a transient read error into an empty progress snapshot before deleting history.
    public List<RunHistoryEntry> ReadCleanupHistory() => File.Exists(HistoryFilePath)
        ? JsonSerializer.Deserialize<List<RunHistoryEntry>>(File.ReadAllText(HistoryFilePath), JsonOptions)
            ?? throw new JsonException()
        : [];

    public async Task<(int Entries, int Folders, int Failed)> CleanAsync(ReportRange range, DateTimeOffset now)
    {
        var cutoff = range switch
        {
            ReportRange.All => DateTimeOffset.MaxValue,
            ReportRange.ThreeDays => now.AddDays(-3),
            ReportRange.SevenDays => now.AddDays(-7),
            ReportRange.OneMonth => now.AddMonths(-1),
            _ => throw new ArgumentOutOfRangeException(nameof(range))
        };

        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var root = RunMonitor.ReportsRoot(_paths);
            if (!Directory.Exists(root)) return default;
            // Never recurse into a redirected logs/reports directory.
            foreach (var path in new[] { _paths.LogsDirectory, root, HistoryFilePath, HistoryFilePath + ".tmp" })
                if ((Directory.Exists(path) || File.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException(path);

            // Fail closed on malformed history. Only delete folders discovered under the reports root.
            var entries = ReadCleanupHistory();
            var keep = entries.Where(e => range != ReportRange.All && IsRecent(e, cutoff)).ToList();
            var protectedPaths = keep.SelectMany(e => e.Items).Select(i => i.ReportPath)
                .Where(p => !string.IsNullOrEmpty(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var failedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deleted = 0;
            foreach (var dir in Directory.GetDirectories(root))
            {
                var name = Path.GetFileName(dir);
                var report = Path.Combine(dir, "report.html");
                if (name.Length <= 16 || name[^16] != '-' || protectedPaths.Contains(report)
                    || !DateTimeOffset.TryParseExact(name[^15..], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeLocal, out var start) || start >= cutoff) continue;
                try
                {
                    if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint) || !File.Exists(report)) continue;
                    Directory.Delete(dir, recursive: true);
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failedPaths.Add(report);
                }
            }
            keep.AddRange(entries.Where(e => (range == ReportRange.All || !IsRecent(e, cutoff)) &&
                e.Items.Any(i => i.ReportPath is { } p && failedPaths.Contains(p))));
            if (keep.Count != entries.Count) WriteStoredEntries(keep);
            QueueIndex(keep);
            return (entries.Count - keep.Count, deleted, failedPaths.Count);
        }
        finally { _ioLock.Release(); }
    }
}

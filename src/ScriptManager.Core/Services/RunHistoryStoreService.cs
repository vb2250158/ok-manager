using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Persists run history (queue runs and standalone runs) to <c>logs/reports/history.json</c>
/// with default retention matching <see cref="RunMonitor.MaxReportAge"/>, and discovers any legacy
/// standalone <c>report.html</c> folders within the retention period that are not yet in history.json.
/// </summary>
public sealed partial class RunHistoryStoreService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly AppPaths _paths;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    private readonly Func<int>? _retentionDays;
    public int RetentionDays => _retentionDays?.Invoke() ?? (int)RunMonitor.MaxReportAge.TotalDays;

    public RunHistoryStoreService(AppPaths paths, Func<int>? retentionDays = null)
    {
        _retentionDays = retentionDays;
        _paths = paths;
    }

    public string HistoryFilePath => Path.Combine(RunMonitor.ReportsRoot(_paths), "history.json");
    private string IndexFilePath => Path.Combine(RunMonitor.ReportsRoot(_paths), "index.html");

    /// <summary>Resolve the existing snapshot or let its single writer restore a missing page.</summary>
    public async Task<string?> GetAccountProgressPathAsync()
    {
        var path = IndexFilePath;
        var parts = new[] { _paths.LogsDirectory, RunMonitor.ReportsRoot(_paths), path };
        static bool Redirected(string part) =>
            (Directory.Exists(part) || File.Exists(part)) && File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint);
        if (parts.Any(Redirected) || Redirected(HistoryFilePath)) return null;

        var missing = new FileInfo(path) is not { Exists: true, Length: > 0 };
        var deadline = Environment.TickCount64 + 5000;
        var refreshLink = false;
        while (true)
        {
            Task writer;
            lock (_indexGate)
            {
                if (refreshLink || (_indexWriter == null && (missing || _indexNeedsRetry)))
                    QueueIndex();
                writer = _indexWriter ?? Task.CompletedTask;
            }

            var remaining = TimeSpan.FromMilliseconds(Math.Max(0, deadline - Environment.TickCount64));
            await writer.WaitAsync(remaining).ConfigureAwait(false);
            lock (_indexGate)
                if (_indexNeedsRetry || _indexWriter != null) return null;
            if (parts.Any(Redirected)) return null;
            using var page = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (page.Length == 0) return null;
            // Check the actual published header after any in-flight writer. Refresh at most once.
            if (refreshLink || !RunReportWriter.IndependentLinkChanged(_paths, page)) return path;
            refreshLink = true;
        }
    }

    /// <summary>
    /// Loads runs within <paramref name="maxAge"/> (default 7 days), newest first.
    /// Also includes unindexed <c>report.html</c> folders within the retention window.
    /// </summary>
    public IReadOnlyList<RunHistoryEntry> Load(DateTimeOffset? now = null, TimeSpan? maxAge = null)
    {
        var current = now ?? DateTimeOffset.Now;
        var cutoff = current - (maxAge ?? TimeSpan.FromDays(RetentionDays));

        var entries = ReadStoredEntries()
            .Where(e => IsRecent(e, cutoff))
            .ToList();

        var knownReportPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            foreach (var item in entry.Items)
            {
                if (!string.IsNullOrWhiteSpace(item.ReportPath))
                    knownReportPaths.Add(Path.GetFullPath(item.ReportPath));
            }
        }

        foreach (var legacy in DiscoverLegacyReports(cutoff, knownReportPaths)
                     .OrderByDescending(entry => RunMonitor.ReportOrdinal(entry.Id)))
        {
            entries.Add(legacy);
        }

        return entries
            .OrderByDescending(e => e.StartedAt)
            .ToList();
    }

    /// <summary>Freeze the rows before yielding to another target. A checkpoint must never send notifications.</summary>
    public async Task<bool> TrySaveCheckpointAsync(RunHistoryEntry live, DateTimeOffset? now = null)
    {
        if (live.Items.Count == 0) return false;
        var snapshot = live.Snapshot();
        snapshot.IsIncomplete = true;
        snapshot.EndedAt = snapshot.Items.Max(item => item.EndedAt);
        // Older versions do not know IsIncomplete. Never show a partially executed queue as a success.
        snapshot.Outcome = RunHistoryOutcome.Cancelled;
        snapshot.Summary = Loc.Format("Reports_CheckpointSummary", snapshot.Items.Count);
        try
        {
            await Task.Run(() => AddSnapshotAsync(snapshot, now, null)).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            // The next target and the final write both retry the entire snapshot.
            return false;
        }
    }

    /// <summary>
    /// Appends a new run entry, prunes entries outside the retention period, and saves atomically.
    /// </summary>
    public Task AddAsync(RunHistoryEntry entry, DateTimeOffset? now = null, TimeSpan? maxAge = null)
        => AddSnapshotAsync(entry.Snapshot(), now, maxAge);

    // Keep failed writes available to this process only. Never publish them as
    // durable history, resend a notification, or replace the original report.
    private readonly Dictionary<string, RunHistoryEntry> _unsaved = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<RunHistoryEntry> ForDispatch(IReadOnlyList<RunHistoryEntry> history, DateTimeOffset now)
    {
        lock (_unsaved)
        {
            if (_unsaved.Count == 0) return history;
            var cutoff = now.AddDays(-RetentionDays);
            var committed = history.Where(e => !e.IsIncomplete).SelectMany(e => e.Items)
                .Select(i => (i.AttemptId, i.ScriptId, i.TargetKey, i.AccountKey, i.EndedAt)).ToHashSet();
            var result = history.ToList();
            foreach (var entry in _unsaved.Values.ToArray())
            {
                if (!IsRecent(entry, cutoff) || entry.Items.Where(i => i.AttemptId != null)
                    .All(i => committed.Contains((i.AttemptId, i.ScriptId, i.TargetKey, i.AccountKey, i.EndedAt))))
                {
                    _unsaved.Remove(entry.Id);
                    continue;
                }
                // A durable checkpoint may still be older than the live final result.
                var previous = result.FindIndex(e => e.IsIncomplete && e.Id == entry.Id);
                if (previous < 0) result.Add(entry);
                else if (!entry.IsIncomplete || entry.Items.Count > result[previous].Items.Count)
                    result[previous] = entry;
            }
            return result;
        }
    }

    private async Task AddSnapshotAsync(RunHistoryEntry entry, DateTimeOffset? now, TimeSpan? maxAge)
    {
        var current = now ?? DateTimeOffset.Now;
        var cutoff = current - (maxAge ?? TimeSpan.FromDays(RetentionDays));

        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // A transient read/parse failure must never erase previous runs during an update.
            var entries = ReadCleanupHistory()
                .Where(e => IsRecent(e, cutoff))
                .ToList();

            if (entry.IsIncomplete && entries.Any(e =>
                    string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase) &&
                    (!e.IsIncomplete || e.Items.Count >= entry.Items.Count)))
                return; // A newer snapshot or the final result won the write race.

            // An older report has one owner. Never apply a later history row to its HTML.
            var usedReports = entries.SelectMany(e => e.Items).Select(i => i.ReportId).ToHashSet();
            entries.RemoveAll(e => string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            entries.Insert(0, entry);
            entries = entries.OrderByDescending(e => e.StartedAt).ToList();

            WriteStoredEntries(entries);

            foreach (var rows in entry.Items.Where(i => i.ReportId.HasValue).GroupBy(i => i.ReportId))
            {
                if (rows.Count() == 1 && !usedReports.Contains(rows.Key))
                    RunReportWriter.AttachOutcome(_paths, rows.First());
            }
            QueueIndex(entries);
        }
        catch
        {
            lock (_unsaved)
            {
                if (!string.IsNullOrWhiteSpace(entry.Id) && entry.Items.Any(i => i.AttemptId != null) &&
                    (!_unsaved.TryGetValue(entry.Id, out var previous) || !entry.IsIncomplete ||
                     previous.IsIncomplete && entry.Items.Count > previous.Items.Count))
                    _unsaved[entry.Id] = entry;
            }
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    /// <summary>
    /// Prunes entries older than <paramref name="maxAge"/> (default 7 days) from <c>history.json</c>.
    /// </summary>
    public void PruneExpired(DateTimeOffset? now = null, TimeSpan? maxAge = null) =>
        PruneAndSnapshot(now, maxAge);

    // Use the same durable rows as the startup index. Release the history lock before any encoding.
    public Task RestoreAfterStartupAsync(LogHubService logs, Func<bool> canResume) =>
        RunVideoExporter.Shared.ResumePendingAsync(_paths, PruneAndSnapshot(null, null), logs, canResume,
            () => DateTimeOffset.Now - TimeSpan.FromDays(RetentionDays));

    private List<RunHistoryEntry> PruneAndSnapshot(DateTimeOffset? now, TimeSpan? maxAge)
    {
        var current = now ?? DateTimeOffset.Now;
        var cutoff = current - (maxAge ?? TimeSpan.FromDays(RetentionDays));

        // A crash during the first target may have left only a timestamped progress page.
        if (!File.Exists(HistoryFilePath) && !File.Exists(IndexFilePath))
            return [];

        _ioLock.Wait();
        try
        {
            List<RunHistoryEntry> entries;
            try { entries = ReadCleanupHistory(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return []; // An unreadable history is not an empty history or an empty index.
            }
            if (entries.Any(e => e?.Items == null || e.Items.Any(i => i == null))) return [];
            var kept = entries.Where(e => IsRecent(e, cutoff)).OrderByDescending(e => e.StartedAt).ToList();
            if (kept.Count != entries.Count)
            {
                WriteStoredEntries(kept);
            }
            // Also rebuild on startup after a crash, a locked index or report retention cleanup.
            QueueIndex(kept);
            return kept;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    /// <summary>Computes outcome and human-readable summary for a run from its items.</summary>
    public static (RunHistoryOutcome Outcome, string Summary) Summarize(
        bool isQueueRun,
        bool wasCancelled,
        IReadOnlyList<RunHistoryItem> items)
    {
        var succeeded = items.Count(i => i.Status == RunHistoryItemStatus.Succeeded);
        var failed = items.Count(i => i.Status == RunHistoryItemStatus.Failed);
        var cancelled = items.Count(i => i.Status == RunHistoryItemStatus.Cancelled);
        var totalIssues = items.Sum(i => i.IssueCount);

        RunHistoryOutcome outcome;
        if (wasCancelled && failed == 0)
            outcome = RunHistoryOutcome.Cancelled;
        else if (failed > 0 && succeeded > 0)
            outcome = RunHistoryOutcome.PartialFailed;
        else if (failed > 0)
            outcome = RunHistoryOutcome.Failed;
        else if (cancelled > 0)
            outcome = RunHistoryOutcome.Cancelled;
        else
            outcome = RunHistoryOutcome.Succeeded;

        if (!isQueueRun && items.Count == 1)
        {
            var item = items[0];
            var baseText = item.Status switch
            {
                RunHistoryItemStatus.Succeeded => totalIssues > 0 ? $"已完成，发现 {totalIssues} 个问题" : "已完成，未发现问题",
                RunHistoryItemStatus.Cancelled => "执行已取消",
                _ => string.IsNullOrWhiteSpace(item.ErrorMessage) ? $"执行失败（退出码 {item.ExitCode}）" : item.ErrorMessage
            };
            return (outcome, baseText);
        }

        var parts = new List<string> { $"共 {items.Count} 项" };
        if (succeeded > 0) parts.Add($"{succeeded} 成功");
        if (failed > 0) parts.Add($"{failed} 失败");
        if (cancelled > 0) parts.Add($"{cancelled} 已取消");
        if (totalIssues > 0) parts.Add($"发现 {totalIssues} 个问题");
        return (outcome, string.Join(" · ", parts));
    }

    // Keep a queue together when its projects straddle the retention boundary.
    private static bool IsRecent(RunHistoryEntry entry, DateTimeOffset cutoff) =>
        entry.StartedAt >= cutoff || entry.Items.Any(item => item.StartedAt >= cutoff);

    // A fresh installation may have no file. Cleanup writes [] and never removes it.
    private volatile bool _observedHistory;

    private List<RunHistoryEntry> ReadStoredEntries()
    {
        try
        {
            using var file = File.Open(HistoryFilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            _observedHistory = true;
            var entries = JsonSerializer.Deserialize<List<RunHistoryEntry>>(file, JsonOptions);
            if (entries is null || entries.Any(e => e?.Items == null || e.Items.Any(i => i == null)))
                throw new JsonException();
            return entries;
        }
        catch (IOException ex) when (!_observedHistory && ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    /// <summary>Null means the snapshot could not be read. Never infer an empty queue from it.</summary>
    public async Task<IReadOnlyList<RunHistoryEntry>?> TryLoadAsync()
    {
        for (var retry = false; ; retry = true)
        {
            try { return await Task.Run(() => Load()).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                if (retry) return null;
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
    }

    private void WriteStoredEntries(List<RunHistoryEntry> entries)
    {
        var dir = Path.GetDirectoryName(HistoryFilePath)!;
        Directory.CreateDirectory(dir);
        var temp = HistoryFilePath + ".tmp";
        var json = JsonSerializer.Serialize(entries, JsonOptions);
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        File.Move(temp, HistoryFilePath, overwrite: true);
        _observedHistory = true;
    }

    // Called in durable write order. Only one background writer runs, and a burst of
    // checkpoints leaves just the latest pending snapshot. No index I/O holds _ioLock.
    private readonly object _indexGate = new();
    private sealed record IndexUpdate(List<RunHistoryEntry>? Entries, TargetSnapshot[] Targets, ScheduleSnapshot? Schedule);
    private IndexUpdate? _pendingIndex;
    private RunReportWriter.HistoryPage? _historyPage;
    private Task? _indexWriter;
    private bool _indexNeedsRetry;
    internal Task IndexReady { get { lock (_indexGate) return _indexWriter ?? Task.CompletedTask; } }

    private void QueueIndex(List<RunHistoryEntry>? entries = null)
    {
        lock (_indexGate)
        {
            _pendingIndex = new(entries ?? _pendingIndex?.Entries, [.. _targets.Values], _schedule);
            _indexWriter ??= Task.Run(WritePendingIndex);
        }
    }

    private void WritePendingIndex()
    {
        var retry = false;
        while (true)
        {
            IndexUpdate snapshot;
            lock (_indexGate)
            {
                if (_pendingIndex == null)
                {
                    _indexNeedsRetry = retry;
                    _indexWriter = null;
                    return;
                }
                snapshot = _pendingIndex;
                _pendingIndex = null;
            }
            try
            {
                // A phase change never rescans the report folders. Rebuild the history only on
                // a durable write/cleanup or first use, and never reuse pre-cleanup HTML on failure.
                if (snapshot.Entries != null || _historyPage == null)
                {
                    _historyPage = null;
                    _historyPage = RunReportWriter.BuildHistoryPage(_paths, snapshot.Entries ?? ReadCleanupHistory(),
                        () => Volatile.Read(ref _pendingIndex)?.Entries != null);
                }
                if (_historyPage != null)
                    RunReportWriter.WriteIndex(_paths, _historyPage, snapshot.Targets, snapshot.Schedule,
                        () => Volatile.Read(ref _pendingIndex) != null);
                retry = _historyPage == null;
            }
            catch (Exception ex)
            {
                retry = true;
                System.Diagnostics.Trace.TraceWarning("Report index not refreshed ({0}).", ex.GetType().Name);
            }
        }
    }

    private IEnumerable<RunHistoryEntry> DiscoverLegacyReports(DateTimeOffset cutoff, HashSet<string> knownReportPaths)
    {
        var root = RunMonitor.ReportsRoot(_paths);
        if (!Directory.Exists(root))
            yield break;

        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var reportPath = Path.Combine(dir, "report.html");
            if (!File.Exists(reportPath))
                continue;

            var fullReportPath = Path.GetFullPath(reportPath);
            if (knownReportPaths.Contains(fullReportPath))
                continue;

            var entry = TryParseLegacyReport(dir, fullReportPath, cutoff);
            if (entry is not null && IsRecent(entry, cutoff))
                yield return entry;
        }
    }

    private static RunHistoryEntry? TryParseLegacyReport(string dir, string reportPath, DateTimeOffset cutoff)
    {
        var folderName = Path.GetFileName(dir);
        if (!RunMonitor.TryParseReportName(folderName, out var scriptId, out var startedAt)) return null;
        var hasManifestId = folderName.Length == scriptId.Length + 49;
        if (startedAt < cutoff && (!hasManifestId || cutoff - startedAt > RunMonitor.ReportClockWindow))
            return null;

        var scriptName = scriptId;
        var endedAt = startedAt;
        var targetName = "主桌面";
        var exitCode = -1;
        var status = RunHistoryItemStatus.Failed;
        Guid? reportId = null;
        var issueCount = 0;

        try
        {
            var info = new FileInfo(reportPath);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0 ||
                info.Length is 0 or > 32 * 1024 * 1024) return BuildEntry();
            endedAt = new DateTimeOffset(info.LastWriteTime);
            if (endedAt < startedAt) endedAt = startedAt;
            var html = File.ReadAllText(reportPath, Encoding.UTF8);
            if (!html.TrimEnd().EndsWith("</html>", StringComparison.OrdinalIgnoreCase)) return BuildEntry();

            var h1 = H1Regex().Match(html);
            if (h1.Success)
                scriptName = WebUtility.HtmlDecode(h1.Groups[1].Value.Trim());

            var endMatch = MetaFieldRegex("结束").Match(html);
            if (endMatch.Success && DateTimeOffset.TryParseExact(
                    endMatch.Groups[1].Value.Trim(),
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal,
                    out var parsedEnd))
            {
                endedAt = parsedEnd;
            }

            var modeMatch = MetaFieldRegex("运行位置").Match(html);
            if (modeMatch.Success)
                targetName = WebUtility.HtmlDecode(modeMatch.Groups[1].Value.Trim());

            var code = MetaFieldRegex("退出码").Match(html).Groups[1].Value.Trim();
            var hasCode = int.TryParse(code, out var parsedCode);
            if (hasCode) exitCode = parsedCode;

            // Commands and logs can quote earlier runs. Only result markup describes this process.
            var stopped = code is "—（已停止）" or "—（已取消）" || StoppedResultRegex().IsMatch(html);
            var failed = FailedResultRegex().IsMatch(html);
            issueCount = IssueArticleRegex().Matches(html).Count;

            if (hasManifestId)
            {
                // A detached v2 report needs a matching process result, never a default zero.
                var record = RunMonitor.ReadDetachedManifest(dir, scriptId);
                if (record == null || !html.Contains(RunReportWriter.ReportMeta(record.ReportId), StringComparison.Ordinal) ||
                    (!record.WasCancelled && (!hasCode || exitCode != record.ExitCode)) ||
                    (record.ProcessSucceeded && (record.WasCancelled || record.TimedOut || record.ExitCode != 0 || failed || stopped)))
                    return BuildEntry();
                reportId = record.ReportId;
                startedAt = record.StartedAt;
                endedAt = record.EndedAt;
                exitCode = record.ExitCode;
                status = record.ProcessSucceeded ? RunHistoryItemStatus.Succeeded
                    : record.WasCancelled && !record.TimedOut ? RunHistoryItemStatus.Cancelled : RunHistoryItemStatus.Failed;
            }
            else if (ReportIdMetaRegex().IsMatch(html))
                return BuildEntry();
            else if (stopped)
                status = RunHistoryItemStatus.Cancelled;
            else if (!hasCode)
                return BuildEntry();
            else if (exitCode == 0 && !failed)
                status = RunHistoryItemStatus.Succeeded;
            return BuildEntry(incomplete: false);
        }
        catch
        {
            // Keep folder-derived fallback metadata without inventing a successful process.
            return BuildEntry();
        }

        RunHistoryEntry BuildEntry(bool incomplete = true)
        {
            var item = new RunHistoryItem
            {
                ScriptId = scriptId,
                ScriptName = scriptName,
                TargetName = targetName,
                StartedAt = startedAt,
                EndedAt = endedAt,
                Status = status,
                ExitCode = exitCode,
                ErrorMessage = incomplete ? Loc.Get("Reports_Unavailable") : null,
                ReportId = reportId,
                IssueCount = issueCount,
                ReportPath = reportPath
            };

            var (outcome, summary) = Summarize(isQueueRun: false, wasCancelled: status == RunHistoryItemStatus.Cancelled, new[] { item });
            return new RunHistoryEntry
            {
                Id = "legacy-" + folderName,
                IsIncomplete = incomplete,
                IsQueueRun = false,
                StartedAt = startedAt,
                EndedAt = endedAt,
                Outcome = outcome,
                Summary = summary,
                Items = new List<RunHistoryItem> { item }
            };
        }
    }

    [GeneratedRegex("""<div class=["']verdict bad["']>|<span class=["']badge bad["']>运行失败</span>""", RegexOptions.CultureInvariant)]
    private static partial Regex FailedResultRegex();

    [GeneratedRegex("""<div class=["']verdict warn["']>(?:已手动停止|执行已取消)</div>""", RegexOptions.CultureInvariant)]
    private static partial Regex StoppedResultRegex();

    [GeneratedRegex(@"<meta\b[^<>]*\bok-manager-report-id\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ReportIdMetaRegex();

    private static Regex MetaFieldRegex(string label) =>
        new($@"<dt>{Regex.Escape(label)}</dt><dd>([^<]*)</dd>", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"<h1>([^<]+)</h1>", RegexOptions.CultureInvariant)]
    private static partial Regex H1Regex();

    [GeneratedRegex(@"<article class=""issue"">", RegexOptions.CultureInvariant)]
    private static partial Regex IssueArticleRegex();
}

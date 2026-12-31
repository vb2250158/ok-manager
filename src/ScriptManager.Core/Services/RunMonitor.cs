using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public enum RunIssueKind
{
    /// <summary>The screen did not change for a long time.</summary>
    StillScreen,

    /// <summary>A program expected to produce output has been silent for a long time.</summary>
    SilentLog,

    /// <summary>An error was logged.</summary>
    Error,

    /// <summary>The run ended with a non-zero exit code or failed to start.</summary>
    Failed
}

public sealed class RunIssue
{
    public RunIssueKind Kind { get; init; }
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset End { get; set; }
    public string Message { get; set; } = string.Empty;

    /// <summary>Errors logged within a few seconds are merged; this counts them.</summary>
    public int Count { get; set; } = 1;
    public bool IsOpen { get; set; }
}

/// <summary>
/// Watches one run: collects its log lines and screenshots, flags a stuck screen, a silent program and
/// logged errors while it runs (each also written to the log), and writes report.html when it ends.
/// </summary>
public sealed partial class RunMonitor : IDisposable
{
    public const string LogSource = "运行监控";

    /// <summary>Frames whose picture changed less than this share count as "no change".</summary>
    public const double StillThreshold = 0.01;

    private static readonly TimeSpan ErrorMergeWindow = TimeSpan.FromSeconds(5);
    private const int MaxIssues = 200;
    private const int MaxLogLines = 20000;

    private readonly object _gate = new();
    private readonly LogHubService _logs;
    private readonly RunMonitorOptions _options;
    private readonly List<RunFrame> _frames = new();
    private readonly List<LogEntry> _logLines = new();
    private readonly List<RunIssue> _issues = new();
    private readonly Timer _timer;
    private readonly MaaTaskProgress? _maaProgress;
    private DateTimeOffset? _lastOutputAt;
    private DateTimeOffset? _lastScreenActivityAt;
    private int _lastCapture;
    private bool _finished;
    private Func<OfficialLauncher.CommitSample?>? _readCommit;
    private double? _startMiB, _minMiB;
    private string? _firstLow;
    internal LogEntry? CommitSummary { get; private set; }

    public RunMonitor(
        ScriptManifest manifest,
        ExecutionSessionMode mode,
        string command,
        string reportDirectory,
        RunMonitorOptions options,
        LogHubService logs,
        string? installDirectory = null)
    {
        Manifest = manifest;
        Mode = mode;
        Command = command;
        ReportDirectory = reportDirectory;
        var reportFolder = Path.GetFileName(Path.TrimEndingDirectorySeparator(reportDirectory));
        if (reportFolder.Length > 49 && reportFolder[^16] == '-' && reportFolder[^49] == '~' &&
            Guid.TryParseExact(reportFolder.AsSpan().Slice(reportFolder.Length - 48, 32), "N", out var reportId))
            ReportId = reportId;
        _options = options;
        _logs = logs;
        StartedAt = DateTimeOffset.Now;
        if (manifest.AppAdapter == ScriptAppAdapter.Maa &&
            (installDirectory ?? manifest.InstallDirectory) is { Length: > 0 } folder && Path.IsPathFullyQualified(folder))
            _maaProgress = new MaaTaskProgress(folder, StartedAt);

        Capture = new RunCapture
        {
            FramesDirectory = Path.Combine(reportDirectory, "frames"),
            Interval = options.Interval,
            GameWindow = manifest.GameWindow,
            OnStarted = mode == ExecutionSessionMode.ChildSession && MaaEndStartup.AppliesTo(manifest.Id, manifest.Arguments ?? "")
                ? StartSilenceTimer : null,
            OnFrame = AddFrame
        };

        _logs.EntryLogged += OnEntryLogged;
        var tick = TimeSpan.FromSeconds(Math.Clamp(options.Interval.TotalSeconds, 5, 60));
        _timer = new Timer(_ => CheckSilence(DateTimeOffset.Now), null, tick, tick);
    }

    public ScriptManifest Manifest { get; }
    public ExecutionSessionMode Mode { get; }
    public string Command { get; }
    public string ReportDirectory { get; }
    public Guid ReportId { get; } = Guid.NewGuid();
    public DateTimeOffset StartedAt { get; }
    public RunCapture Capture { get; }

    public IReadOnlyList<RunIssue> Issues
    {
        get { lock (_gate) return _issues.ToList(); }
    }

    public IReadOnlyList<RunFrame> Frames
    {
        get { lock (_gate) return _frames.ToList(); }
    }

    // ---- input ----

    private void OnEntryLogged(LogEntry entry)
    {
        if (!string.Equals(entry.ScriptId, Manifest.Id, StringComparison.OrdinalIgnoreCase)) return;
        if (entry.Source == LogSource) return;
        AddLog(entry);
    }

    public void AddLog(LogEntry entry)
    {
        var captureNow = false;
        lock (_gate)
        {
            if (_finished) return;
            if (_logLines.Count < MaxLogLines) _logLines.Add(entry);

            var time = entry.Timestamp.ToLocalTime();
            if (entry.Level is LogLevelKind.StdOut or LogLevelKind.StdErr)
            {
                _lastOutputAt = time;
                CloseOpen(RunIssueKind.SilentLog, time);
            }

            if (IsErrorLine(entry))
            {
                var last = _issues.LastOrDefault(i => i.Kind == RunIssueKind.Error);
                if (last is not null && time - last.End <= ErrorMergeWindow)
                {
                    last.End = time;
                    last.Count++;
                }
                else if (_issues.Count < MaxIssues)
                {
                    _issues.Add(new RunIssue { Kind = RunIssueKind.Error, Start = time, End = time, Message = entry.Message });
                    captureNow = true;
                }
            }
        }

        if (captureNow) Capture.CaptureNow?.Invoke();
    }

    /// <summary>
    /// Error lines: the runner's own errors, and program output with an ERROR/CRITICAL/FATAL level,
    /// a Python traceback or an "...Error:" / "...Exception:" message.
    /// </summary>
    public static bool IsErrorLine(LogEntry entry) => entry.Level switch
    {
        LogLevelKind.Error => true,
        LogLevelKind.StdOut or LogLevelKind.StdErr => ErrorPattern().IsMatch(entry.Message),
        _ => false
    };

    [GeneratedRegex(@"\b(ERROR|CRITICAL|FATAL)\b|\[(?:[^\]\r\n]*\s)?(ERR|FTL)\]|Traceback \(most recent call last\)|\b(?:\w+\.|\w+)(Error|Exception):")]
    private static partial Regex ErrorPattern();

    public void AddFrame(RunFrame frame)
    {
        string? warning = null;
        lock (_gate)
        {
            if (_finished) return;
            _lastCapture = Math.Max(_lastCapture, frame.Sequence);
            if (frame.Kind == RunFrameKinds.Gap) return;
            _frames.Add(frame);

            // Judge "stuck" on the game when it is captured, else on the project's own window.
            var kind = _frames.Any(f => f.Kind == RunFrameKinds.Game) ? RunFrameKinds.Game : RunFrameKinds.App;
            if (frame.Kind != kind) return;

            if (frame.Change >= StillThreshold || frame.Change < 0)
            {
                _lastScreenActivityAt = frame.Time;
                CloseOpen(RunIssueKind.StillScreen, frame.Time);
                CloseOpen(RunIssueKind.SilentLog, frame.Time);
                return;
            }

            var stillSince = StillSince(kind);
            if (stillSince is null || frame.Time - stillSince.Value < _options.StuckAfter) return;

            var open = _issues.LastOrDefault(i => i.Kind == RunIssueKind.StillScreen && i.IsOpen);
            var what = kind == RunFrameKinds.Game ? "游戏画面" : "程序窗口";
            var minutes = (frame.Time - stillSince.Value).TotalMinutes;
            if (open is null)
            {
                if (_issues.Count >= MaxIssues) return;
                _issues.Add(new RunIssue
                {
                    Kind = RunIssueKind.StillScreen,
                    Start = stillSince.Value,
                    End = frame.Time,
                    IsOpen = true,
                    Message = $"{what} {minutes:0.#} 分钟没有变化，可能卡住"
                });
                warning = $"{what} {minutes:0.#} 分钟没有变化，可能卡住。";
            }
            else
            {
                open.End = frame.Time;
                open.Message = $"{what} {minutes:0.#} 分钟没有变化，可能卡住";
            }
        }

        if (warning is not null) _logs.LogWarning(Manifest.Id, warning, LogSource);
    }

    /// <summary>Start of the current run of unchanged frames of <paramref name="kind"/> (the frame before it).</summary>
    private DateTimeOffset? StillSince(string kind)
    {
        DateTimeOffset? since = null;
        for (var i = _frames.Count - 1; i >= 0; i--)
        {
            var f = _frames[i];
            if (f.Kind != kind) continue;
            since = f.Time;
            if (f.Change < 0 || f.Change >= StillThreshold) break;
        }
        return since;
    }

    private void StartSilenceTimer()
    {
        // Logon and agent startup can take minutes. Only count silence after the PID is confirmed.
        lock (_gate) _lastOutputAt ??= DateTimeOffset.Now;
    }

    // Use the existing monitor cadence, including runs with no frames or stdout.
    internal void TrackCommit(Func<OfficialLauncher.CommitSample?> read)
    {
        lock (_gate)
        {
            _readCommit = read;
            _startMiB = SampleCommit(StartedAt)?.FreeMiB;
        }
    }

    private OfficialLauncher.CommitSample? SampleCommit(DateTimeOffset at)
    {
        OfficialLauncher.CommitSample? sample;
        try { sample = _readCommit?.Invoke(); }
        catch (Exception) { return null; }
        if (sample is not { } value) return null;
        _minMiB = Math.Min(_minMiB ?? value.FreeMiB, value.FreeMiB);
        if (value.Low) _firstLow ??= $"首次偏低 {at:HH:mm:ss}（剩余 {value.FreeMiB:F0}，上限 {value.LimitMiB:F0}）";
        return value;
    }

    private void CheckCommit(DateTimeOffset at)
    {
        string? warning;
        lock (_gate)
        {
            if (_finished || _readCommit == null) return;
            // Dispatch already warns if the game starts below the threshold.
            var alreadyLow = _firstLow != null;
            var sample = SampleCommit(at);
            warning = alreadyLow ? null : sample?.Warning;
        }
        if (warning != null) _logs.LogWarning(Manifest.Id, warning, LogSource);
    }

    /// <summary>Flags prolonged silence without recent screen activity.</summary>
    public void CheckSilence(DateTimeOffset now)
    {
        CheckCommit(now);
        // Read outside the monitor lock so the file system cannot block log and frame delivery.
        var progress = _maaProgress?.ReadLatest(now);
        string? warning = null;
        lock (_gate)
        {
            if (_finished || _lastOutputAt is not { } last) return;
            if (progress is { } at && at > last)
            {
                _lastOutputAt = last = at;
                CloseOpen(RunIssueKind.SilentLog, at);
            }
            // GUI apps (e.g. MAA) may only emit one-time native warnings on stderr while actively running;
            // if the window is still changing, the app is not stuck.
            if (_lastScreenActivityAt is { } screenAt && now - screenAt < _options.StuckAfter) return;
            var silent = now - last;
            var open = _issues.LastOrDefault(i => i.Kind == RunIssueKind.SilentLog && i.IsOpen);
            if (silent < _options.StuckAfter) return;

            var message = $"程序 {silent.TotalMinutes:0.#} 分钟没有输出日志，可能卡住";
            if (open is null)
            {
                if (_issues.Count >= MaxIssues) return;
                _issues.Add(new RunIssue { Kind = RunIssueKind.SilentLog, Start = last, End = now, IsOpen = true, Message = message });
                warning = message + "。";
            }
            else
            {
                open.End = now;
                open.Message = message;
            }
        }

        if (warning is not null) _logs.LogWarning(Manifest.Id, warning, LogSource);
    }

    private void CloseOpen(RunIssueKind kind, DateTimeOffset time)
    {
        foreach (var issue in _issues.Where(i => i.Kind == kind && i.IsOpen))
        {
            issue.IsOpen = false;
            issue.End = time;
        }
    }

    // ---- end of run ----

    /// <summary>Stops watching, keeps the frames worth showing and writes report.html; returns its path.</summary>
    public string Finish(ScriptRunResult result)
    {
        var endedAt = DateTimeOffset.Now;
        List<RunFrame> frames;
        List<RunIssue> issues;
        List<LogEntry> lines;
        lock (_gate)
        {
            if (_finished) throw new InvalidOperationException("The run report was already written.");
            _finished = true;
            foreach (var issue in _issues.Where(i => i.IsOpen))
            {
                issue.IsOpen = false;
                issue.End = endedAt;
            }

            if (result.GetHistoryStatus() == RunHistoryItemStatus.Failed)
            {
                _issues.Add(new RunIssue
                {
                    Kind = RunIssueKind.Failed,
                    Start = endedAt,
                    End = endedAt,
                    Message = result.ErrorMessage ?? (result.TimedOut ? "运行超时" : $"退出码 {result.ExitCode}")
                });
            }

            frames = _frames.ToList();
            issues = _issues.ToList();
            lines = _logLines.ToList();
            var endMiB = SampleCommit(endedAt)?.FreeMiB;
            if (_minMiB is { } min)
            {
                static string MiB(double? value) => value?.ToString("F0") ?? "未采到";
                var message = $"系统可用提交量（MiB） 起始 {MiB(_startMiB)}，采样最低 {min:F0}，结束 {MiB(endMiB)}" +
                    (_firstLow == null ? "" : $"，{_firstLow}");
                CommitSummary = new(endedAt, Manifest.Id, _firstLow == null ? LogLevelKind.Info : LogLevelKind.Warning,
                    LogSource, message);
            }
        }

        Dispose();

        var kept = _options.KeepAllFrames
            ? frames.Select(f => f.Sequence).ToHashSet()
            : SelectFramesToKeep(frames, issues, StartedAt, endedAt, result.WasCancelled, _options.Interval);
        // Retain the update panel and the first sample of its successor even in a thinned report.
        if (Capture.BeforeRestart > 0)
        {
            kept.Add(Capture.BeforeRestart);
            if (frames.FirstOrDefault(f => f.Sequence > Capture.BeforeRestart) is { } next) kept.Add(next.Sequence);
        }
        // Discard only the recorder's own numbered files. A bad pipe message must not delete a file
        // outside this attempt, even when the caller explicitly opted into thinning.
        if (!_options.KeepAllFrames)
            DeleteUnkeptFrames(frames, kept);

        var report = new RunReport(
            Manifest, Mode, Command, StartedAt, endedAt, result,
            frames.Where(f => kept.Contains(f.Sequence)).ToList(), issues, lines)
        {
            ReportId = ReportId,
            CommitSummary = CommitSummary,
            CaptureCount = _lastCapture,
            OmittedFrameCount = frames.Select(f => f.Sequence).Distinct().Count() - kept.Count
        };
        return RunEvidenceWriter.WriteReport(report, ReportDirectory, _options.SaveReplay);
    }

    /// <summary>
    /// Capture ticks to keep: the start and end, every tick inside a still-screen or silent stretch (thinned
    /// to a few), the ticks around each error, the last ticks of a failed or stopped run, and a regular
    /// sample in between so the timeline stays readable.
    /// </summary>
    public static HashSet<int> SelectFramesToKeep(
        IReadOnlyList<RunFrame> frames,
        IReadOnlyList<RunIssue> issues,
        DateTimeOffset startedAt,
        DateTimeOffset endedAt,
        bool wasCancelled,
        TimeSpan interval)
    {
        var keep = new HashSet<int>();
        var ticks = frames.GroupBy(f => f.Sequence)
            .Select(g => (Sequence: g.Key, Time: g.Min(f => f.Time)))
            .OrderBy(t => t.Sequence)
            .ToList();
        if (ticks.Count == 0) return keep;

        keep.Add(ticks[0].Sequence);
        keep.Add(ticks[^1].Sequence);

        foreach (var issue in issues)
        {
            switch (issue.Kind)
            {
                case RunIssueKind.StillScreen:
                case RunIssueKind.SilentLog:
                    var inside = ticks.Where(t => t.Time >= issue.Start && t.Time <= issue.End).ToList();
                    foreach (var t in Thin(inside, 6)) keep.Add(t.Sequence);
                    break;
                case RunIssueKind.Error:
                    var before = ticks.LastOrDefault(t => t.Time <= issue.Start);
                    var after = ticks.FirstOrDefault(t => t.Time > issue.Start);
                    if (before.Sequence != 0) keep.Add(before.Sequence);
                    if (after.Sequence != 0) keep.Add(after.Sequence);
                    break;
            }
        }

        var failed = issues.Any(i => i.Kind == RunIssueKind.Failed);
        if (failed || wasCancelled)
        {
            foreach (var t in ticks.TakeLast(4)) keep.Add(t.Sequence);
        }

        // Regular sample: about 30 pictures over the run, never closer than one interval.
        var spacing = TimeSpan.FromTicks(Math.Max(interval.Ticks, (endedAt - startedAt).Ticks / 30));
        var lastKept = DateTimeOffset.MinValue;
        foreach (var t in ticks)
        {
            if (keep.Contains(t.Sequence) || t.Time - lastKept >= spacing)
            {
                keep.Add(t.Sequence);
                lastKept = t.Time;
            }
        }

        return keep;
    }

    private static IEnumerable<T> Thin<T>(IReadOnlyList<T> items, int max)
    {
        if (items.Count <= max)
        {
            foreach (var item in items) yield return item;
            yield break;
        }
        for (var i = 0; i < max; i++)
            yield return items[(int)Math.Round(i * (items.Count - 1) / (double)(max - 1))];
    }

    private void DeleteUnkeptFrames(IEnumerable<RunFrame> frames, HashSet<int> keep)
    {
        foreach (var frame in frames.Where(f => !keep.Contains(f.Sequence)))
        {
            if (RunEvidenceWriter.TryFramePath(ReportDirectory, frame, out var path))
                try { File.Delete(path); } catch { }
        }
    }

    /// <summary>Keep the legacy timestamp suffix for history, export and retention. Same-second retries are distinct.</summary>
    public static string NewReportDirectory(AppPaths paths, string scriptId, DateTimeOffset startedAt)
    {
        if (string.IsNullOrWhiteSpace(scriptId) || scriptId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Invalid script ID.", nameof(scriptId));
        return Path.Combine(ReportsRoot(paths), $"{scriptId}~{Guid.NewGuid():N}-{startedAt.ToLocalTime():yyyyMMdd-HHmmss}");
    }

    internal static DateTimeOffset? ReportFolderStart(string name) =>
        name.Length > 16 && name[^16] == '-' &&
        DateTimeOffset.TryParseExact(name.AsSpan(^15), "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal, out var start) ? start : null;

    internal static string ReportScriptId(string folderName)
    {
        var owner = folderName[..^16];
        return owner.Length > 33 && owner[^33] == '~' && Guid.TryParseExact(owner.AsSpan()[^32..], "N", out _)
            ? owner[..^33] : owner;
    }

    // Upstream retries append -runNNNN to a legacy name. A v2 ID must keep its
    // original form: never turn a suffixed v2 folder into a legacy report.
    internal static int ReportOrdinal(string name) =>
        name.Length >= 8 && name.AsSpan(^8).StartsWith("-run", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(name.AsSpan(^4), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    internal static bool TryParseReportName(string name, out string scriptId, out DateTimeOffset startedAt)
    {
        var numbered = ReportOrdinal(name) > 0;
        if (numbered) name = name[..^8];
        scriptId = "";
        startedAt = default;
        if (ReportFolderStart(name) is not { } start) return false;
        var owner = ReportScriptId(name);
        if (numbered && owner.Length != name.Length - 16) return false;
        scriptId = owner;
        startedAt = start;
        return true;
    }

    // A folder stores local time to seconds. Two DateTimeOffset values may be 28 hours apart
    // on the wall clock (UTC-14 to UTC+14). The monitor samples its own start after naming.
    internal static readonly TimeSpan ReportClockWindow = TimeSpan.FromHours(28) + TimeSpan.FromSeconds(2);

    internal static RunEvidenceManifest? ReadDetachedManifest(string directory, string scriptId)
    {
        try
        {
            var folder = new DirectoryInfo(directory);
            var file = new FileInfo(Path.Combine(directory, "evidence.json"));
            if (folder.Name.Length != scriptId.Length + 49 || !file.Exists || file.Length is 0 or > 32 * 1024 * 1024 ||
                ((folder.Attributes | file.Attributes) & FileAttributes.ReparsePoint) != 0) return null;
            using var input = file.OpenRead();
            var record = JsonSerializer.Deserialize<RunEvidenceManifest>(input);
            return record is { SchemaVersion: 2 } && record.ScriptId == scriptId && record.ReportId != Guid.Empty &&
                folder.Name.StartsWith($"{scriptId}~{record.ReportId:N}-", StringComparison.OrdinalIgnoreCase) &&
                record.StartedAt != default && record.EndedAt >= record.StartedAt ? record : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static DateTimeOffset? BoundaryStart(string path, string scriptId, DateTime second)
    {
        // Allow the recorder to start in the following second. A moved report can retain
        // its original offset, or its timestamp may have been normalized to UTC.
        bool Matches(DateTime time) => (time - second).TotalSeconds is >= 0 and < 2;
        var start = ReadDetachedManifest(path, scriptId)?.StartedAt;
        return start is { } at && (Matches(at.DateTime) || Matches(at.LocalDateTime)) ? at : null;
    }

    public static string ReportsRoot(AppPaths paths) => Path.Combine(paths.LogsDirectory, "reports");

    private static bool IsDirectDirectory(string path) =>
        Directory.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private static IEnumerable<string> CleanupDirectories(AppPaths paths)
    {
        var root = ReportsRoot(paths);
        if (!IsDirectDirectory(paths.LogsDirectory) || !IsDirectDirectory(root)) return [];
        return Directory.EnumerateDirectories(root, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint });
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    // Recursive deletion can remove report.html before encountering a busy clip. Reserve
    // delete access for one report first. Readers sharing deletion (index, logs) can coexist.
    internal static bool TryDeleteReport(AppPaths paths, string dir)
    {
        const uint delete = 0x10000, readAttributes = 0x80;
        const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        var held = new List<(FileSystemInfo Entry, SafeFileHandle Handle)>();
        try
        {
            var root = ReportsRoot(paths);
            var report = new DirectoryInfo(dir);
            if (!IsDirectDirectory(paths.LogsDirectory) || !IsDirectDirectory(root) ||
                !string.Equals(report.Parent?.FullName, root, StringComparison.OrdinalIgnoreCase)) return false;

            var pending = new Queue<FileSystemInfo>();
            pending.Enqueue(report);
            while (pending.TryDequeue(out var entry))
            {
                // Pin directory names until their children are gone. Never follow a junction.
                var share = entry is DirectoryInfo ? FileShare.Read : FileShare.Read | FileShare.Delete;
                var handle = CreateFile(entry.FullName, delete | readAttributes, share, 0, FileMode.Open,
                    backupSemantics | openReparsePoint, 0);
                held.Add((entry, handle));
                if (handle.IsInvalid)
                {
                    System.Diagnostics.Trace.TraceWarning("Report cleanup deferred (Win32 {0}).", Marshal.GetLastPInvokeError());
                    return false;
                }
                var attributes = File.GetAttributes(handle);
                if (attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    attributes.HasFlag(FileAttributes.Directory) != (entry is DirectoryInfo) ||
                    (entry is FileInfo && attributes.HasFlag(FileAttributes.ReadOnly))) return false;
                if (entry is not DirectoryInfo folder) continue;
                var children = folder.EnumerateFileSystemInfos();
                if (folder == report)
                    children = children.OrderByDescending(c => c.Name.Equals("report.html", StringComparison.OrdinalIgnoreCase));
                foreach (var child in children) pending.Enqueue(child);
            }

            // Delete only inspected entries, descendants first and the report marker last.
            for (var i = held.Count - 1; i >= 0; i--)
            {
                var (entry, handle) = held[i];
                if (entry is DirectoryInfo) handle.Dispose();
                entry.Delete();
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Report cleanup failed ({0}).", ex.GetType().Name);
            return false;
        }
        finally
        {
            foreach (var (_, handle) in held) handle.Dispose();
        }
    }

    /// <summary>How long run reports are kept.</summary>
    public static readonly TimeSpan MaxReportAge = TimeSpan.FromDays(7);

    /// <summary>
    /// Expire old reports using the folder timestamp or its last write time for unrecognized names.
    /// A matching v2 manifest resolves fractional seconds and offsets near the age limit.
    /// </summary>
    public static void DeleteExpiredReports(AppPaths paths, DateTime? now = null, TimeSpan? maxAge = null)
    {
        var cutoff = new DateTimeOffset(now ?? DateTime.Now) - (maxAge ?? MaxReportAge);
        foreach (var dir in CleanupDirectories(paths))
        {
            var name = Path.GetFileName(dir);
            if (TryParseReportName(name, out var id, out var start)
                ? IsExpiredReport(dir, id, start, cutoff)
                : new DateTimeOffset(Directory.GetLastWriteTimeUtc(dir)) < cutoff)
                TryDeleteReport(paths, dir);
        }
    }

    // Both manual age filters and automatic expiry must account for the capture
    // offset and sub-second start. Keep an ambiguous v2 recording near the cutoff.
    internal static bool IsExpiredReport(string dir, string id, DateTimeOffset start, DateTimeOffset cutoff)
    {
        if (Path.GetFileName(dir).Length == id.Length + 49 && (start - cutoff).Duration() <= ReportClockWindow)
            return BoundaryStart(dir, id, start.DateTime) is { } exact && exact < cutoff;
        return start < cutoff;
    }

    /// <summary>Keep the newest reports for this script, including ties at the cutoff.</summary>
    public static void PruneOldReports(AppPaths paths, string scriptId, int keep)
    {
        var folders = new List<(string Path, DateTimeOffset Start, string Owner)>();
        foreach (var dir in CleanupDirectories(paths))
        {
            var name = Path.GetFileName(dir);
            if (TryParseReportName(name, out var owner, out var start) && owner.Equals(scriptId, StringComparison.OrdinalIgnoreCase))
                folders.Add((dir, start, owner));
        }
        keep = Math.Max(1, keep);
        if (folders.Count <= keep) return;

        // A late outcome or video changes the directory write time. Only inspect manifests
        // close enough to change the cutoff. Without a reliable order, keep the second tied.
        var boundary = folders.Select(f => f.Start).OrderDescending().ElementAt(keep - 1);
        var ranked = new List<(string Path, long Local, long Earliest, long Latest, bool Uncertain)>(folders.Count);
        var migrated = false;
        foreach (var group in folders.GroupBy(f => f.Start))
        {
            if ((group.Key - boundary).Duration() > ReportClockWindow)
            {
                ranked.AddRange(group.Select(f => (f.Path, f.Start.UtcTicks, f.Start.UtcTicks, f.Start.UtcTicks, false)));
                continue;
            }

            var times = group.Select(f => (f.Path, Start: BoundaryStart(f.Path, f.Owner, group.Key.DateTime))).ToArray();
            var tied = times.Any(t => !t.Start.HasValue);
            // A broken or mismatched manifest puts only its own group in doubt. Disabled
            // replays have no manifest and still follow the local clock on an unmoved install.
            var uncertain = times.Any(t => !t.Start.HasValue && File.Exists(Path.Combine(t.Path, "evidence.json")));
            // An unknown offset means a range of possible instants, not this PC's offset.
            var first = group.Key.Ticks - 14 * TimeSpan.TicksPerHour;
            var last = first + ReportClockWindow.Ticks;
            foreach (var t in times)
            {
                var local = group.Key.UtcTicks;
                var ticks = t.Start?.UtcTicks;
                migrated |= ticks.HasValue && Math.Abs(ticks.Value - local) >= 2 * TimeSpan.TicksPerSecond;
                ranked.Add((t.Path, tied ? local : ticks!.Value, ticks ?? first, tied ? last : ticks!.Value, uncertain));
            }
        }
        // Drop a report only when at least keep others are definitely newer.
        long Earliest((string Path, long Local, long Earliest, long Latest, bool Uncertain) f) =>
            migrated || f.Uncertain ? f.Earliest : f.Local;
        var cutoff = ranked.Select(Earliest).OrderDescending().ElementAt(keep - 1);

        // Ordinals order retries only within a purely legacy second. GUIDs, file
        // timestamps and incomplete evidence cannot disambiguate a mixed group.
        var ordinal = 0;
        if (!migrated)
        {
            var sameSecond = ranked.Where(f => f.Local == cutoff).ToArray();
            if (sameSecond.Length > 1 && sameSecond.All(f => !f.Uncertain &&
                    Path.GetFileName(f.Path).Length != scriptId.Length + 49))
            {
                var remaining = keep - ranked.Count(f => Earliest(f) > cutoff);
                ordinal = sameSecond.Select(f => ReportOrdinal(Path.GetFileName(f.Path)))
                    .OrderDescending().ElementAtOrDefault(remaining - 1);
            }
        }
        foreach (var report in ranked)
        {
            var latest = migrated || report.Uncertain ? report.Latest : report.Local;
            if (latest < cutoff || (latest == cutoff && !report.Uncertain &&
                ReportOrdinal(Path.GetFileName(report.Path)) < ordinal))
                TryDeleteReport(paths, report.Path);
        }
    }

    public void Dispose()
    {
        _logs.EntryLogged -= OnEntryLogged;
        _timer.Dispose();
        lock (_gate) _finished = true;
    }
}

public sealed record RunReport(
    ScriptManifest Manifest,
    ExecutionSessionMode Mode,
    string Command,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    ScriptRunResult Result,
    IReadOnlyList<RunFrame> Frames,
    IReadOnlyList<RunIssue> Issues,
    IReadOnlyList<LogEntry> LogLines)
{
    public Guid ReportId { get; init; } = Guid.NewGuid();
    public int CaptureCount { get; init; }
    public int OmittedFrameCount { get; init; }
    internal LogEntry? CommitSummary { get; init; }
}

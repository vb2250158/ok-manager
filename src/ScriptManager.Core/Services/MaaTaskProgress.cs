using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ScriptManager.Core.Services;

/// <summary>Reads only recent task events from this MAA installation. Never copies arbitrary GUI log text into reports.</summary>
internal sealed partial class MaaTaskProgress
{
    private const int MaxBytesPerRead = 64 * 1024;
    private const int MaxScanBytes = 2 * 1024 * 1024;
    private static readonly char[] TaskListSeparators = [',', '，', '、'];
    private readonly string _path;
    private readonly DateTimeOffset _started;
    private readonly List<string> _failedTasks = new();
    private readonly HashSet<string> _failedTaskSet = new(StringComparer.Ordinal);
    private int _reading;
    private long _offset;
    private DateTime _created;
    private bool _sawErrorSummary;
    private bool _expectSummaryTaskList;

    public MaaTaskProgress(string installDirectory, DateTimeOffset started)
    {
        _path = Path.Combine(installDirectory, "debug", "gui.log");
        _started = new DateTimeOffset(started.Ticks - (started.Ticks % TimeSpan.TicksPerMillisecond), started.Offset);
        try
        {
            var file = new FileInfo(_path);
            if (!file.Exists) return;
            _created = file.CreationTimeUtc;
            _offset = file.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [GeneratedRegex(@"^\[(?<time>[\d :.-]{23})\]\[INF\]\[TaskQueueViewModel\]\s*(?:<\d+>\s*)?(?:开始行动|开始任务|完成任务|任务已全部完成)")]
    private static partial Regex ProgressLine();

    [GeneratedRegex(@"^\[(?<time>[\d :.-]{23})\]\[ERR\]\[TaskQueueViewModel\]\s*(?:<\d+>\s*)?(?:任务出错|任務出錯|Task\s*Error|タスクエラー|작업\s*오류)\s*[:：]\s*(?<task>.+?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TaskErrorLine();

    [GeneratedRegex(@"^\[(?<time>[\d :.-]{23})\]\[ERR\]\[TaskQueueViewModel\]\s*(?:<\d+>\s*)?(?:任务已结束，以下任务出现错误|任務已結束，以下任務出現錯誤|(?:The\s+)?tasks?\s+(?:have\s+|has\s+)?(?:ended|completed|finished)[^:：\r\n]*errors?[^:：\r\n]*)\s*[:：]\s*(?<tasks>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex TaskErrorSummaryLine();

    [GeneratedRegex(@"^\[[\d :.-]{23}\]\[[A-Z]{3}\]")]
    private static partial Regex LogHeaderLine();

    public DateTimeOffset? ReadLatest(DateTimeOffset now)
        => Scan(now, includeTrailingPartialLine: false, maxBytes: MaxBytesPerRead);

    /// <summary>
    /// Scans any remaining lines written during this run and returns a concise summary when MAA logged
    /// task errors in <c>debug/gui.log</c>, or null when no task errors were recorded.
    /// </summary>
    public string? ReadFailureSummary(DateTimeOffset now)
    {
        Scan(now, includeTrailingPartialLine: true, maxBytes: MaxScanBytes);
        if (_failedTasks.Count > 0)
            return $"MAA 任务出错：{string.Join("、", _failedTasks)}";
        if (_sawErrorSummary)
            return "MAA 任务出错（详见 MAA debug/gui.log）";
        return null;
    }

    private DateTimeOffset? Scan(DateTimeOffset now, bool includeTrailingPartialLine, int maxBytes)
    {
        // Timer callbacks can overlap when the installation is on a slow drive.
        if (Interlocked.Exchange(ref _reading, 1) != 0) return null;
        try
        {
            using var file = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var created = File.GetCreationTimeUtc(file.SafeFileHandle);
            var length = file.Length;
            if (_created != created || length < _offset)
            {
                _offset = 0;
                _expectSummaryTaskList = false;
            }
            _created = created;
            if (length == _offset) return null;

            file.Position = Math.Max(_offset, length - maxBytes);
            var bytes = new byte[length - file.Position];
            file.ReadExactly(bytes);
            // Leave a partially written line for the next check while still running.
            var count = includeTrailingPartialLine ? bytes.Length : Array.LastIndexOf(bytes, (byte)'\n') + 1;
            _offset = file.Position - bytes.Length + count;
            if (count <= 0) return null;

            DateTimeOffset? latest = null;
            foreach (var raw in Encoding.UTF8.GetString(bytes, 0, count).Split('\n'))
            {
                var line = raw.TrimStart('\uFEFF').TrimEnd('\r');
                if (_expectSummaryTaskList)
                {
                    if (!string.IsNullOrWhiteSpace(line) && !LogHeaderLine().IsMatch(line))
                    {
                        AddTaskList(line);
                        _expectSummaryTaskList = false;
                        continue;
                    }
                    if (LogHeaderLine().IsMatch(line))
                        _expectSummaryTaskList = false;
                }

                var progress = ProgressLine().Match(line);
                if (progress.Success)
                {
                    if (TryParseInRunWindow(progress.Groups["time"].Value, now, out var at) &&
                        (latest is null || at > latest))
                        latest = at;
                    continue;
                }

                var taskError = TaskErrorLine().Match(line);
                if (taskError.Success)
                {
                    if (TryParseInRunWindow(taskError.Groups["time"].Value, now, out _))
                        AddFailedTask(taskError.Groups["task"].Value);
                    continue;
                }

                var summary = TaskErrorSummaryLine().Match(line);
                if (summary.Success && TryParseInRunWindow(summary.Groups["time"].Value, now, out _))
                {
                    _sawErrorSummary = true;
                    var inlineTasks = summary.Groups["tasks"].Value.Trim();
                    if (inlineTasks.Length > 0)
                        AddTaskList(inlineTasks);
                    else
                        _expectSummaryTaskList = true;
                }
            }
            return latest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Absent, locked or rotating logs provide no evidence of activity.
            return null;
        }
        finally
        {
            Volatile.Write(ref _reading, 0);
        }
    }

    private bool TryParseInRunWindow(string text, DateTimeOffset now, out DateTimeOffset timestamp)
        => DateTimeOffset.TryParseExact(text, "yyyy-MM-dd HH:mm:ss.fff",
               CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out timestamp) &&
           timestamp >= _started && timestamp <= now;

    private void AddTaskList(string raw)
    {
        foreach (var part in raw.Split(TaskListSeparators, StringSplitOptions.RemoveEmptyEntries))
            AddFailedTask(part);
    }

    private void AddFailedTask(string task)
    {
        var name = task.Trim();
        if (name.Length > 0 && _failedTaskSet.Add(name))
            _failedTasks.Add(name);
    }
}

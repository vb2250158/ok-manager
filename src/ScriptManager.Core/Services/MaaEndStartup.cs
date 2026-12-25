using System.Text;

namespace ScriptManager.Core.Services;

/// <summary>Tracks only the interval between starting a child-session MaaEnd task and MXU startup.</summary>
public sealed class MaaEndStartup
{
    public static readonly TimeSpan Deadline = TimeSpan.FromMinutes(3);
    private readonly string _logPath;
    private readonly long _offset;
    private volatile bool _hasOutput;
    private volatile bool _hasProgress;

    public static bool AppliesTo(string scriptId, string arguments) =>
        scriptId.Equals("maaend", StringComparison.OrdinalIgnoreCase) &&
        arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("--autostart");

    public MaaEndStartup(string directory)
    {
        _logPath = Path.Combine(directory, "debug", "mxu-tauri.log");
        try { _offset = new FileInfo(_logPath).Length; }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _offset = -1; }
    }

    public void Observe(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        _hasOutput = true;
        if (line.Contains("预任务") || line.Contains("窗口连接成功") || line.Contains("任务开始"))
            _hasProgress = true;
    }

    /// <summary>Only strong evidence of an unfinished WebView justifies ending the process early.</summary>
    public (bool Failed, string? Message) CheckDeadline(int pid, bool hasWindow)
    {
        if (_hasProgress || hasWindow) return default;

        var text = ReadNewLog();
        // Another MXU launch can append to the same file. Require the most recent PID
        // marker to be ours, and ignore progress from before that launch.
        var process = text.LastIndexOf("(pid=", StringComparison.Ordinal);
        var latest = text.AsSpan(Math.Max(process, 0));
        if (latest.Contains("主 WebView 已创建", StringComparison.Ordinal) ||
            latest.Contains("run_pretask", StringComparison.Ordinal)) return default;
        if (process >= 0 && latest.StartsWith($"(pid={pid})", StringComparison.Ordinal) &&
            latest.Contains("开始创建主 WebView", StringComparison.Ordinal) && !_hasProgress)
            return (true, "MaaEnd 启动超时：3 分钟后仍停在创建主 WebView，未检测到主窗口。请查看 debug/mxu-tauri.log，待子会话桌面就绪后重试。");

        return _hasOutput ? default :
            (false, "MaaEnd 启动 3 分钟后仍无窗口和脚本输出，无法确认启动阶段。请检查 debug/mxu-tauri.log。继续等待项目超时。");
    }

    private string ReadNewLog()
    {
        if (_offset < 0) return "";
        try
        {
            using var stream = new FileStream(_logPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            // Never replay a previous launch after truncation, rotation or an unusually busy run.
            var count = stream.Length - _offset;
            if (count is <= 0 or > 65536) return "";
            stream.Position = _offset;
            var bytes = new byte[(int)count];
            stream.ReadExactly(bytes);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }
}

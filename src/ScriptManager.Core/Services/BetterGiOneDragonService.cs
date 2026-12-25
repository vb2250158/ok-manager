using System.Text.Json;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Saved One-Dragon (一条龙) profiles of BetterGI. Profiles are stored as JSON files under
/// <c>User/OneDragon/*.json</c> with a top-level <c>Name</c> field; passing
/// <c>startOneDragon "&lt;Name&gt;"</c> runs that profile instead of BetterGI's active default.
/// </summary>
public static class BetterGiOneDragonService
{
    public const string StartOneDragonArgument = "startOneDragon";

    // Keep attempt errors until the same task retries or reports explicit recovery.
    internal sealed class AttemptFailures
    {
        private readonly Dictionary<string, string> _pending = new(StringComparer.Ordinal);
        private string? _commissionMapError;
        private string? _unrecoveredMapError;

        public string? First
        {
            get { lock (_pending) return _unrecoveredMapError ?? _commissionMapError ?? _pending.Values.FirstOrDefault(); }
        }

        public bool Observe(string line, bool failed)
        {
            var marker = failed ? " ERR]" : " INF]";
            var index = line.IndexOf(marker, StringComparison.Ordinal);
            if (index < 0) return false;
            var message = line.AsSpan(index + marker.Length).Trim();
            if (!failed)
            {
                lock (_pending)
                {
                    if (message.StartsWith("重试", StringComparison.Ordinal))
                        _pending.Remove(message[2..].Trim().ToString());
                    // #124: map tracking can recover from a failed coordinate lookup.
                    // Only accept explicit completion in the same configuration group.
                    if (message.SequenceEqual("委托追踪全部执行完成，共执行 4/4 个委托"))
                        _commissionMapError = null;
                    else if (message.StartsWith("配置组 ", StringComparison.Ordinal) &&
                             message.EndsWith(" 执行结束", StringComparison.Ordinal))
                    {
                        _unrecoveredMapError ??= _commissionMapError;
                        _commissionMapError = null;
                    }
                }
                return false;
            }

            if (message.SequenceEqual("findCommissionTarget第2步失败: 无法从大地图中识别位置"))
            {
                lock (_pending) _commissionMapError ??= line.Trim();
                return true;
            }

            var end = message.IndexOf("执行异常", StringComparison.Ordinal);
            if (end <= 0) return false;
            lock (_pending) _pending[message[..end].Trim().ToString()] = line.Trim();
            return true;
        }
    }

    /// <summary>Only stop a lingering One-Dragon run when we know its profile leaves BetterGI open.
    /// Configured exit actions (and ambiguous profiles) keep their native cleanup and queue timeout.</summary>
    public static void PrepareQueueExit(ScriptManifest run, string installDirectory, string? profileName, LogHubService logs)
    {
        if (run.Id != "bettergi" || run.CompletionLogPattern is null) return;
        if (LeavesAppOpen(installDirectory, profileName))
        {
            logs.LogWarning(run.Id,
                $"一条龙未设置退出软件。流程结束 {run.QueueCompletionGraceSeconds} 秒后仍未退出时，管家将结束本次进程树（可能包括游戏）。建议将「完成后操作」设为「关闭游戏和软件」。", "队列");
        }
        else
        {
            run.CompletionLogPattern = null;
        }
    }

    private static bool LeavesAppOpen(string installDirectory, string? profileName)
    {
        var user = Path.Combine(installDirectory, "User");
        try
        {
            if (string.IsNullOrWhiteSpace(profileName) && File.Exists(Path.Combine(user, "config.json")))
            {
                using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(user, "config.json")));
                if (config.RootElement.TryGetProperty("SelectedOneDragonFlowConfigName", out var selected))
                    profileName = selected.GetString();
            }

            var files = Directory.GetFiles(Path.Combine(user, "OneDragon"), "*.json");
            if (string.IsNullOrWhiteSpace(profileName) && files.Length != 1) return false;
            bool? found = null;
            foreach (var file in files)
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var root = doc.RootElement;
                if (!string.IsNullOrWhiteSpace(profileName) &&
                    (!root.TryGetProperty("Name", out var name) || name.GetString() != profileName))
                    continue;
                if (found.HasValue) return false;
                found = !root.TryGetProperty("CompletionAction", out var action) ||
                    action.GetString()?.Trim() is null or "" or "无" or "关闭游戏";
            }
            return found == true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>True when the queue starts the project with <c>startOneDragon</c>.</summary>
    public static bool SupportsProfiles(ScriptManifest manifest) =>
        manifest.QueueArguments?
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() is { } first &&
        string.Equals(first, StartOneDragonArgument, StringComparison.OrdinalIgnoreCase);

    /// <summary>One-Dragon profile names saved under <c>User/OneDragon/*.json</c>.</summary>
    public static IReadOnlyList<string> LoadProfileNames(string installDirectory)
    {
        var names = new List<string>();
        if (string.IsNullOrWhiteSpace(installDirectory)) return names;
        var oneDragonDir = Path.Combine(installDirectory, "User", "OneDragon");
        if (!Directory.Exists(oneDragonDir)) return names;

        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(oneDragonDir, "*.json", SearchOption.TopDirectoryOnly)
                         .OrderBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase))
            {
                var name = ReadProfileName(file);
                if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                    names.Add(name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreadable User/OneDragon directory: list nothing; BetterGI runs its own default.
        }

        return names;
    }

    /// <summary>Appends the quoted profile name to <c>startOneDragon</c>.</summary>
    public static string AppendProfileArgument(string? arguments, string profileName)
    {
        var quoted = "\"" + profileName.Replace("\"", "\\\"") + "\"";
        return string.IsNullOrWhiteSpace(arguments)
            ? $"{StartOneDragonArgument} {quoted}"
            : $"{arguments.TrimEnd()} {quoted}";
    }

    private static string? ReadProfileName(string jsonFile)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonFile));
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("Name", out var nameEl) &&
                nameEl.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(nameEl.GetString()))
            {
                return nameEl.GetString()!.Trim();
            }
        }
        catch
        {
            // Fall back to filename if JSON is malformed or unreadable.
        }
        return Path.GetFileNameWithoutExtension(jsonFile)?.Trim();
    }
}

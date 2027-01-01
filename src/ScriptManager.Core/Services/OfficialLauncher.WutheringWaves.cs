using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // The launcher remains the sole owner of restarts. No helper, recorder or close request
    // exists until the probe has finished and the manager has independently checked the window.
    internal sealed record StartupOrigin(Window Host, long Requested);
    internal sealed record StartupRelay(int Pid, long Created, string Image);

    // Keep the initial watchdog active even if the probe stalls before it can read the screen.
    // Its linked parent retains the original user cancellation and total timeout throughout.
    internal sealed class StartupWait : IDisposable
    {
        private readonly CancellationTokenSource _wait;
        private readonly Func<ulong> _clock;
        private readonly ulong _total;
        private int _read;
        private volatile bool _updating;
        internal CancellationToken Token { get; }
        internal ulong Deadline { get; }
        internal string Tag { get; } = Guid.NewGuid().ToString("N");

        internal static StartupWait? For(OfficialLauncherProfile profile, CancellationToken total) =>
            profile.StartupUpdateProbeSha256 == null ? null : new(profile.TimeoutSeconds, total, GetTickCount64);

        internal StartupWait(int seconds, CancellationToken total, Func<ulong> clock)
        {
            _clock = clock;
            var start = clock();
            var initial = Math.Min(180, seconds);
            Deadline = start + (ulong)initial * 1000;
            _total = start + (ulong)seconds * 1000;
            _wait = CancellationTokenSource.CreateLinkedTokenSource(total);
            Token = _wait.Token;
            _wait.CancelAfter(TimeSpan.FromSeconds(initial));
        }

        internal void Check()
        {
            Token.ThrowIfCancellationRequested();
            if (_clock() >= (_updating ? _total : Deadline)) throw new OperationCanceledException();
            CheckGameDay();
        }

        internal bool Consume(string line, Window original)
        {
            // Only the first line from this particular probe can acknowledge a verified update.
            if (Interlocked.Exchange(ref _read, 1) != 0 ||
                line != FormattableString.Invariant($"OK_MANAGER_UPDATE_OBSERVED {Tag} {original.Pid} {original.Created}") ||
                Token.IsCancellationRequested || _clock() >= Deadline) return false;
            try
            {
                _wait.CancelAfter(Timeout.Infinite);
                if (_clock() >= Deadline)
                {
                    _ = _wait.CancelAsync();
                    return false;
                }
            }
            catch (ObjectDisposedException) { return false; }
            if (Token.IsCancellationRequested) return false;
            _updating = true;
            return true;
        }

        public void Dispose() => _wait.Dispose();
    }

    internal static Dictionary<string, string> ClientEnvironment(string id, Window window) => new()
    {
        ["OK_MANAGER_SCRIPT_ID"] = id,
        ["OK_MANAGER_CLIENT_PID"] = window.Pid.ToString(CultureInfo.InvariantCulture),
        ["OK_MANAGER_CLIENT_HWND"] = window.Handle.ToInt64().ToString(CultureInfo.InvariantCulture),
        ["OK_MANAGER_CLIENT_CREATED"] = window.Created.ToString(CultureInfo.InvariantCulture),
        ["OK_MANAGER_CLIENT_IMAGE"] = window.Image
    };

    internal static string StartupProbePath(ProcessStartInfo helper)
    {
        const string prefix = "-I -B -X utf8 -u \"";
        if (Path.IsPathFullyQualified(helper.FileName) &&
            Path.GetFileName(helper.FileName).Equals("python.exe", StringComparison.OrdinalIgnoreCase) &&
            helper.Arguments.StartsWith(prefix, StringComparison.Ordinal) &&
            helper.Arguments.IndexOf('"', prefix.Length) is var end && end > prefix.Length)
        {
            var file = helper.Arguments[prefix.Length..end];
            if (Path.IsPathFullyQualified(file) && Path.GetFullPath(file).EndsWith(
                @"\custom\attach-only\okww.py", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, "ww_patch.py");
        }
        throw new InvalidOperationException("鸣潮启动更新检查需要已绑定的只连接入口。");
    }

    private static StartupRelay ReadRelay(OfficialLauncherProfile profile, StartupOrigin origin, Window client, int? exited = null)
    {
        var parents = ProcessAncestry.SnapshotParentIds();
        if (!parents.TryGetValue(client.Pid, out var pid) || parents.GetValueOrDefault(pid) != origin.Host.Pid ||
            (exited is { } old && parents.ContainsKey(old)))
            throw new InvalidOperationException("鸣潮官方启动链不符或旧客户端尚未退出。");

        using var host = Process.GetProcessById(origin.Host.Pid);
        using var relay = Process.GetProcessById(pid);
        using var self = Process.GetCurrentProcess();
        var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(profile.LauncherPath))!,
            "Wuthering Waves Game", "Wuthering Waves.exe");
        var created = relay.StartTime.ToFileTimeUtc();
        if (host.StartTime.ToFileTimeUtc() != origin.Host.Created || host.SessionId != self.SessionId ||
            relay.SessionId != self.SessionId || created < origin.Requested || created > client.Created ||
            !string.Equals(GameGpuPreferenceService.QueryImagePath(host.Id), origin.Host.Image, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(GameGpuPreferenceService.QueryImagePath(pid), path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("鸣潮启动器或游戏父进程与本次启动不符。");
        return new(pid, created, path);
    }

    private static async Task<Window> InspectStartupAsync(OfficialLauncherProfile profile, ProcessStartInfo helper,
        StartupOrigin? origin, Window original, StartupWait startup)
    {
        var token = startup.Token;
        if (origin == null || !MatchesLauncherDigest(origin.Host.Image, profile.UiLauncherSha256))
            throw new InvalidOperationException("鸣潮启动器指纹不符，请核对官方安装版本。");
        var probe = StartupProbePath(helper);
        if (!File.Exists(probe)) throw new InvalidOperationException("缺少鸣潮启动更新检查脚本。");
        using var source = File.OpenRead(probe);
        if (!Convert.ToHexString(await SHA256.HashDataAsync(source, token).ConfigureAwait(false))
                .Equals(profile.StartupUpdateProbeSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("鸣潮启动更新检查脚本已变化，请核对版本。");

        var relay = ReadRelay(profile, origin, original);
        var environment = ClientEnvironment("okww", original);
        environment["OK_MANAGER_LAUNCHER_PID"] = origin.Host.Pid.ToString(CultureInfo.InvariantCulture);
        environment["OK_MANAGER_LAUNCHER_CREATED"] = origin.Host.Created.ToString(CultureInfo.InvariantCulture);
        environment["OK_MANAGER_LAUNCHER_IMAGE"] = origin.Host.Image;
        environment["OK_MANAGER_RELAY_PID"] = relay.Pid.ToString(CultureInfo.InvariantCulture);
        environment["OK_MANAGER_RELAY_CREATED"] = relay.Created.ToString(CultureInfo.InvariantCulture);
        environment["OK_MANAGER_RELAY_IMAGE"] = relay.Image;
        environment["OK_MANAGER_PROBE_OWNER"] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        environment["OK_MANAGER_STARTUP_DEADLINE_MS"] = startup.Deadline.ToString(CultureInfo.InvariantCulture);
        environment["OK_MANAGER_STARTUP_UPDATE_TAG"] = startup.Tag;
        startup.Check();
        var result = await ProcessRunner.RunFilteredAsync(helper.FileName, ["-I", "-B", "-X", "utf8", "-u", probe],
            helper.WorkingDirectory, line => startup.Consume(line, original), environment: environment,
            cancellationToken: token, beforeStart: CheckGameDay).ConfigureAwait(false);
        startup.Check();
        return await VerifyStartupAsync(original, relay, result, DateTime.UtcNow.ToFileTimeUtc(),
            () => FindWindow(profile.ClientPath, profile.ClientTitle, out _),
            (window, exited) => ReadRelay(profile, origin, window, exited),
            ct => Task.Delay(500, ct), token).ConfigureAwait(false);
    }

    internal static async Task<Window> VerifyStartupAsync(Window original, StartupRelay relay, ProcessResult result,
        long now, Func<Window?> inspect, Func<Window, int?, StartupRelay> parent,
        Func<CancellationToken, Task> delay, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (result.ExitCode == 27) throw new OperationCanceledException();
        if (result.ExitCode != 0)
            throw new InvalidOperationException(result.ExitCode switch
            {
                21 => "鸣潮更新提示模板与已核版本不符。",
                22 => "鸣潮当前画面并非唯一的更新重启提示，未点击。",
                23 => "鸣潮重启后仍有待处理的提示，未再次确认。",
                24 => "当前桌面有其他输入，未确认鸣潮更新。",
                25 => "缺少鸣潮当前角色的有效绑定，未确认更新。",
                26 => "鸣潮更新检查与本机启动器绑定不符。",
                _ => "鸣潮登录前更新检查未通过，已保留现场。"
            });

        var expected = original;
        int? exited = null;
        if (result.StdOut != "OK_MANAGER_READY")
        {
            if (result.StdOut.Split(' ') is not ["OK_MANAGER_RESTART", var sent, var process, var birth, var handle] ||
                !long.TryParse(sent, NumberStyles.None, CultureInfo.InvariantCulture, out var clicked) ||
                !int.TryParse(process, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
                !long.TryParse(birth, NumberStyles.None, CultureInfo.InvariantCulture, out var created) ||
                !nint.TryParse(handle, NumberStyles.None, CultureInfo.InvariantCulture, out var hwnd) ||
                clicked <= original.Created || created <= clicked || created > now ||
                pid <= 0 || pid == original.Pid || hwnd <= 0 || hwnd == original.Handle)
                throw new InvalidOperationException("无法确认鸣潮更新后替换的客户端。");
            expected = new(pid, hwnd, created, original.Image);
            exited = original.Pid;
        }
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (inspect() != expected || parent(expected, exited) != relay)
                throw new InvalidOperationException("鸣潮游戏窗口或启动链已变化，未启动助手。");
        }
        Check();
        if (exited != null)
        {
            await delay(token).ConfigureAwait(false);
            Check();
        }
        return expected;
    }
}

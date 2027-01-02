using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Rect = System.Windows.Rect;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    internal const string KuroPrompt = "检查到游戏版本存在更新，请点击【更新】获取最新版本，以获得最新的游戏内容和体验";
    internal const string KuroMain = "launcher-button launcher-button-normal main-action-button";
    internal const string KuroModal = "launcher-button launcher-button-normal";
    internal sealed record KuroAnchor(Window Host, int Pid, long Created, Rect Main);
    internal sealed record KuroControl(int Pid, string Id, string Name, string Class, Rect Box, bool Button, bool Enabled);
    internal enum KuroPhase { Waiting, Prompt, Download, Enter, Stop }
    internal sealed record KuroFrame(KuroPhase Phase, KuroControl? Target = null, KuroControl? Main = null,
        KuroControl? Title = null, KuroControl? Body = null);
    internal sealed record KuroSample(KuroFrame Frame, Action? Invoke = null, uint Input = 0, Window? Client = null);

    internal static bool CanRecoverKuroUpdate(string id, OfficialLauncherProfile profile) =>
        id == "okww" && profile.Arguments is ["--game", "Aki"] && profile.StartButton == "进入游戏" &&
        profile.UpdateButton == "更新" && IsDigest(profile.UiLauncherSha256) && profile.UiLauncherPath is { } ui &&
        Path.GetFileName(ui).Equals("launcher_main.exe", StringComparison.OrdinalIgnoreCase) && Validate(id, profile) == null;

    private static KuroAnchor? CaptureKuro(OfficialLauncherProfile profile, Window host, AutomationElement start)
    {
        if (!CanRecoverKuroUpdate("okww", profile)) return null;
        var b = start.Current;
        if (b.ClassName != KuroMain || b.BoundingRectangle.IsEmpty) return null;
        try
        {
            using var browser = Process.GetProcessById(b.ProcessId);
            return new(host, b.ProcessId, browser.StartTime.ToFileTimeUtc(), b.BoundingRectangle);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }

    // The first Enter did not start the client. Keep the generic start latch closed, even on cancellation.
    // Only a verified modal, observed progress, and the restored action in that order can authorize another Enter.
    internal sealed class KuroUpdate
    {
        internal KuroAnchor? Anchor { get; private set; }
        private KuroFrame? _previous;
        private uint _input;
        private bool _updated, _progress;
        private Window? _updatingHost;
        private bool _busy;
        internal Func<KuroPresence>? Probe { get; init; }
        internal Func<Window, bool>? CanRestore { get; init; }

        // One poller. A timeout snapshots these fixed codes without waiting for UIA.
        private volatile string _stage = "no-call";
        private volatile string _client = "unknown";
        internal string Snapshot => $"[WW stage={_stage} client={_client}]";

        internal void Seen(Window? client, bool running)
        {
            if (client != null) _client = "window";
            else if (running && _client != "window") _client = "process";
            else if (_client == "unknown") _client = "unseen";
        }

        internal Observation Observe(Observation state, bool started)
        {
            Seen(state.Client, state.ClientRunning);
            if (started) return state;
            // Generic "checking" or download text bars a second root, not a real first Update.
            if (state.Step == Step.Wait && state.SilverWait == SilverStage.Update)
            {
                _busy = true;
                _updatingHost ??= state.LauncherOwner;
            }
            if (state.Invoke != null)
            {
                if (_client is "process" or "window") return new(Step.Wait, Reason: "等待鸣潮游戏窗口出现");
                if ((_busy && state.Step is Step.Launch or Step.Select) || (_updated && state.Step == Step.Update))
                    return new(Step.Wait, Reason: "等待鸣潮官方更新完成");
                // Recheck after the UIA read. Do not consume an attempt for an unverified process.
                if (Probe?.Invoke() is { } seen && seen != KuroPresence.Absent)
                {
                    Anchor = null;
                    _client = seen == KuroPresence.Bound ? "process" : "unknown";
                    return new(Step.Wait, Reason: "复核鸣潮游戏进程") { ClientRunning = seen == KuroPresence.Bound };
                }
                if (state.Step == Step.Restore && (state.LauncherOwner is not { } owner ||
                    _busy && _updatingHost != owner || CanRestore?.Invoke(owner) == false))
                    return new(Step.Wait, Reason: "复核鸣潮启动器窗口");
                if (state.Step == Step.Update)
                {
                    _busy = true;
                    _updatingHost = state.LauncherOwner;
                }
            }
            if (state.Step == Step.Update && state.Invoke == null) return state;
            Track(state);
            if (state.Step is not (Step.Start or Step.Update) || state.Invoke is not { } send) return state;
            return state with { Invoke = () => Invoke(state.Step == Step.Start ? "entry" : "update", send) };
        }

        private void Invoke(string step, Action send)
        {
            _stage = step + "-pending";
            try { send(); }
            catch { _stage = step + "-threw"; throw; }
            _stage = step + "-returned";
        }

        internal void PointMiss(KuroPhase phase, bool root) =>
            _stage = (phase == KuroPhase.Enter ? "reentry" : "modal") + (root ? "-root-miss" : "-uia-miss");

        internal void Track(Observation state)
        {
            if (state.Step == Step.Update) _updated = true;
            Anchor = !_updated && state.Step == Step.Start && state.LauncherOwner == state.Kuro?.Host ? state.Kuro : null;
        }

        internal Observation Poll(Func<bool, KuroSample> read, Action check, Action restarting)
        {
            check();
            var sample = read(false);
            check();
            var frame = sample.Frame;
            Observation Stop(KuroSample s)
            {
                Anchor = null;
                return s.Client == null ? new(Step.Wait, Reason: "等待鸣潮游戏窗口出现") :
                    new(Step.Ready, Client: s.Client, Reason: "复核鸣潮游戏窗口");
            }
            if (Anchor == null || frame.Phase == KuroPhase.Stop || sample.Client != null) return Stop(sample);
            if (_updated && frame.Phase == KuroPhase.Prompt && _progress) return Stop(sample);
            if (_updated && frame.Phase == KuroPhase.Download) _progress = true;
            var update = !_updated && frame.Phase == KuroPhase.Prompt && frame.Target != null;
            var enter = _progress && frame.Phase == KuroPhase.Enter && frame.Target != null;
            var stable = frame == _previous && sample.Input == _input;
            _previous = update || enter ? frame : null;
            _input = sample.Input;
            if (!stable || _previous == null)
                return new(Step.Wait, Reason: _updated ? "等待鸣潮官方更新完成" : "等待鸣潮游戏窗口或版本提示");

            var fresh = read(true);
            check();
            _previous = null;
            if (fresh.Frame.Phase == KuroPhase.Stop || fresh.Client != null) return Stop(fresh);
            if (fresh.Frame != frame || fresh.Input != _input || fresh.Invoke == null)
                return new(Step.Wait, Reason: "复核鸣潮官方启动器");
            if (update) _updated = true;
            else
            {
                Anchor = null;
                restarting();
            }
            check();
            CheckGameDay();
            Invoke(update ? "modal" : "reentry", fresh.Invoke);
            return new(Step.Wait, Reason: update ? "等待鸣潮官方更新完成" : "等待鸣潮游戏窗口出现");
        }
    }

    internal static KuroFrame MatchKuro(KuroAnchor anchor, Rect window, IEnumerable<KuroControl> controls)
    {
        KuroControl? selected = null, title = null, body = null, main = null, modal = null;
        var download = false;
        var incomplete = false;
        foreach (var c in controls)
        {
            var tokens = c.Class.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (c.Button && tokens.Contains("launcher-sidebar-game-item") && tokens.Contains("is-selected"))
            {
                if (selected != null || c.Name != "鸣潮" || c.Pid != anchor.Pid) return new(KuroPhase.Stop);
                selected = c;
                continue;
            }
            if (c.Name is "提示" or KuroPrompt or "更新" or "进入游戏" or "下载中")
            {
                if (c.Pid != anchor.Pid || c.Id.Length == 0 || c.Box.IsEmpty || c.Box.Width <= 0 ||
                    c.Box.Height <= 0 || !window.Contains(c.Box)) return new(KuroPhase.Stop);
                switch (c.Name)
                {
                    case "下载中" when !download && anchor.Main.Contains(c.Box): download = true; break;
                    case "提示" when !c.Button && c.Enabled && title == null: title = c; break;
                    case KuroPrompt when !c.Button && c.Enabled && body == null: body = c; break;
                    case "更新" when c.Button && c.Enabled && c.Class == KuroModal && modal == null: modal = c; break;
                    case "更新" or "进入游戏" when c.Button && c.Enabled && c.Class == KuroMain &&
                        main == null && c.Box == anchor.Main: main = c; break;
                    default: incomplete = true; break; // A later payment or failure still disarms the run.
                }
            }
            else if (c.Name is "确认" or "确定" or "取消" or "同意" or "支付" or "确认支付" or "购买" or
                "立即登录" or "重新登录" or "密码登录" or "扫码登录" or "手机号登录" or "登录" or "验证码" or
                "重试" or "重新下载" or "暂停" or "暂停下载" or "暂停更新" or "继续下载" or "继续更新" or
                "恢复下载" or "下载已取消" or "更新已取消" || c.Name.Contains("失败") ||
                c.Name.Contains("已暂停") || c.Name.Contains("维护中") || c.Name.Contains("游戏版本存在更新"))
                return new(KuroPhase.Stop);
        }
        if (incomplete || selected == null) return new(KuroPhase.Waiting);
        if (title == null && body == null && modal == null)
        {
            if (download && main == null) return new(KuroPhase.Download);
            if (!download && main?.Name == "进入游戏") return new(KuroPhase.Enter, main);
        }
        if (download || main?.Name != "更新" || title == null || body == null || modal == null ||
            title.Box.Bottom >= body.Box.Top || body.Box.Bottom >= modal.Box.Top ||
            modal.Box.Bottom >= main.Box.Top || !body.Box.Contains(window.Left + window.Width / 2,
                window.Top + window.Height / 2) || modal.Box.Left <= body.Box.Left || modal.Box.Left >= body.Box.Right ||
            modal.Id == main.Id) return new(KuroPhase.Waiting);
        return new(KuroPhase.Prompt, modal, main, title, body);
    }

    internal enum KuroPresence { Uncertain, Absent, Bound }

    // Only the bound client in this session is a lasting observation. A helper, an
    // unreadable image or a different installation blocks this poll and is checked again.
    internal static KuroPresence ClassifyKuroClient(string expected, Func<IEnumerable<string?>> images)
    {
        var result = KuroPresence.Absent;
        try
        {
            foreach (var path in images())
            {
                if (string.Equals(path, expected, StringComparison.OrdinalIgnoreCase)) return KuroPresence.Bound;
                result = KuroPresence.Uncertain;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or
            ArgumentException or UnauthorizedAccessException) { return KuroPresence.Uncertain; }
        return result;
    }

    private static KuroPresence ProbeKuroClient(OfficialLauncherProfile profile)
    {
        IEnumerable<string?> Images()
        {
            using var self = Process.GetCurrentProcess();
            foreach (var image in new[] { profile.ClientPath, "Wuthering Waves.exe" })
            {
                var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(image));
                try
                {
                    foreach (var p in processes)
                        if (p.SessionId == self.SessionId) yield return GameGpuPreferenceService.QueryImagePath(p.Id);
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
        }
        return ClassifyKuroClient(Path.GetFullPath(profile.ClientPath), Images);
    }

    private static bool KuroClientAbsent(OfficialLauncherProfile profile) => ProbeKuroClient(profile) == KuroPresence.Absent;

    internal static bool SameKuroWindow(KuroAnchor anchor, Window? host, nint foreground, long created,
        string? renderer, bool noClient) =>
        noClient && anchor.Host == host && foreground == anchor.Host.Handle && created == anchor.Created &&
        string.Equals(renderer, Path.Combine(Path.GetDirectoryName(anchor.Host.Image)!, "KRWebViewRuntime",
            "msedgewebview2.exe"), StringComparison.OrdinalIgnoreCase);

    private static KuroSample ReadKuro(OfficialLauncherProfile profile, KuroAnchor anchor, bool final, KuroUpdate progress)
    {
        var host = anchor.Host;
        var hwnd = host.Handle;
        var stop = new KuroSample(new(KuroPhase.Stop));
        var wait = new KuroSample(new(KuroPhase.Waiting));
        bool Active() => GetForegroundWindow() == hwnd && IsWindowVisible(hwnd) && IsWindowEnabled(hwnd) &&
            !IsIconic(hwnd) && !IsHungAppWindow(hwnd) && GetLastActivePopup(hwnd) == hwnd && IsOriginalOwner(host);
        try
        {
            var client = FindBoundClient(profile, out var running);
            progress.Seen(client, running);
            if (client != null || running) return stop with { Client = client };
            if (!Active()) return stop;
            using var browser = Process.GetProcessById(anchor.Pid);
            if (!SameKuroWindow(anchor, FindWindow(host.Image, null, out _), GetForegroundWindow(),
                    browser.StartTime.ToFileTimeUtc(), GameGpuPreferenceService.QueryImagePath(anchor.Pid),
                    KuroClientAbsent(profile)) ||
                (final && !MatchesLauncherDigest(host.Image, profile.UiLauncherSha256))) return stop;
            using var pixels = new PhysicalPixels();
            if (!pixels.Ready) return stop;
            var input = InputTick();
            var at = Environment.TickCount64;
            var root = AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, host.Pid),
                new PropertyCondition(AutomationElement.NativeWindowHandleProperty, (int)hwnd)));
            if (root == null || root.Current.IsOffscreen || !root.Current.IsEnabled) return wait;
            var nodes = new List<KuroControl>();
            var targets = new Dictionary<string, AutomationElement>();
            foreach (AutomationElement element in SilverReleaseFrame(root))
            {
                var c = element.Cached;
                if (c.IsOffscreen) continue;
                if (c.IsPassword || c.ControlType == ControlType.Edit) return stop;
                var button = c.ControlType == ControlType.Button;
                if (!button && c.ControlType != ControlType.Text) continue;
                var name = c.Name.Trim();
                var id = name is "更新" or "进入游戏" or "提示" or KuroPrompt or "下载中"
                    ? string.Join('.', element.GetRuntimeId()) : "";
                nodes.Add(new(c.ProcessId, id, name, c.ClassName, c.BoundingRectangle, button, c.IsEnabled));
                if (button && (name is "更新" or "进入游戏") && !targets.TryAdd(id, element)) return stop;
            }
            var frame = MatchKuro(anchor, root.Current.BoundingRectangle, nodes);
            if (!Active() || InputTick() != input || browser.HasExited) return stop;
            if (!final || frame.Target is not { } target) return new(frame, Input: input);
            var box = target.Box;
            var x = (int)(box.Left + box.Width / 2);
            var y = (int)(box.Top + box.Height / 2);
            if (!targets.TryGetValue(target.Id, out var buttonElement) ||
                !buttonElement.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke)) return stop;
            if (!Automation.Compare(buttonElement, AutomationElement.FromPoint(new(x, y))))
            {
                progress.PointMiss(frame.Phase, root: false);
                return stop;
            }
            if (GetAncestor(WindowFromPoint(new(x, y)), 2) != hwnd)
            {
                progress.PointMiss(frame.Phase, root: true);
                return stop;
            }
            var current = buttonElement.Current;
            if (!current.IsEnabled || current.IsOffscreen || current.ProcessId != anchor.Pid ||
                current.Name.Trim() != target.Name || current.ClassName != target.Class ||
                current.BoundingRectangle != box || !KuroClientAbsent(profile) || !Active() ||
                InputTick() != input || browser.HasExited || !VisualKeysReleased(GetAsyncKeyState, true)) return stop;
            if (Environment.TickCount64 - at > 2000 || !DesktopIdleForClick((uint)Environment.TickCount, input)) return wait;
            return new(frame, ((InvokePattern)invoke).Invoke, input);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException) { return wait; }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or IOException) { return stop; }
    }
}

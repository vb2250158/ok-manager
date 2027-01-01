using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // The deadline can fire while UIA is blocked, or between mouse down and mouse up.
    // Never log window text.
    internal enum SilverStage { Inspecting, Button, Waiting, Closing, Dialog, Update, Existing, Verifying, Idle, Pressing, Client }

    // Remember only our own successful WM_CLOSE. A later normal tray launch must not be
    // locked out by a launcher that chose to keep its process alive instead of exiting.
    private static SilverExit? _silverExit;
    internal sealed record SilverExit(Window Host, long Requested)
    {
        internal Window? ForRun(OfficialLauncherProfile profile, long now) =>
            now - Requested is >= 0 and < 90_000 &&
            Host.Image.Equals(profile.UiLauncherPath, StringComparison.OrdinalIgnoreCase) ? Host : null;
    }

    internal static Observation SilverWaiting(Window host) =>
        new(Step.Wait, Reason: "等待白银之城启动器就绪", LauncherOwner: host) { SilverWait = SilverStage.Waiting };

    internal static Observation WaitForSilverClient(Window? client) =>
        new(client == null ? Step.Wait : Step.Ready, Client: client, Reason: Loc.Get("SP_Client"));

    internal sealed class SilverProgress
    {
        internal volatile nint Launcher;
        internal volatile SilverStage Stage;
        internal Process? Root { get; init; }
        internal SilverRecovery? Recovery { get; init; }
        internal Func<long> Clock { get; init; } = () => Environment.TickCount64;
        internal Window? Closing { private get; init; }
        private Window? _waiting;

        internal void Inspecting()
        {
            Launcher = 0;
            Stage = SilverStage.Inspecting;
        }

        internal void Observed(Observation current)
        {
            Stage = current.Step switch
            {
                Step.Ready => SilverStage.Existing,
                Step.Update => SilverStage.Update,
                Step.Start => SilverStage.Verifying,
                _ => current.SilverWait
            };
            if (Stage == SilverStage.Waiting) _waiting = current.LauncherOwner;
        }

        // WM_CLOSE can leave a live Qt process behind for a while. Hiding is not an exit.
        internal Observation? AwaitExit(bool running, Func<Window, bool> exited) =>
            _waiting is { } host && (running || !exited(host)) ? SilverWaiting(host) : null;

        internal Observation? AwaitClose(Func<Window, bool> exited) =>
            Closing is { } host && !exited(host)
                ? new(Step.Wait, Reason: "等待上次启动器退出") { SilverWait = SilverStage.Closing } : null;

        internal string Timeout(nint foreground, AppLanguage language)
        {
            var stage = Stage;
            var launcher = Launcher;
            var different = stage is not (SilverStage.Client or SilverStage.Pressing) && launcher != 0 &&
                foreground != 0 && foreground != launcher;
            return string.Format(Loc.Get("SP_TimeoutFmt", language), Loc.Get($"SP_{stage}", language),
                different ? Loc.Get("SP_OtherWindow", language) : "");
        }
    }

    // Use a separate property cache for each frame. One COM round trip per property
    // across the entire Qt tree can consume the release budget before the second check.
    private static AutomationElementCollection SilverReleaseFrame(AutomationElement root)
    {
        var cache = new CacheRequest();
        foreach (var property in new[] { AutomationElement.NameProperty, AutomationElement.ControlTypeProperty,
            AutomationElement.ClassNameProperty, AutomationElement.ProcessIdProperty, AutomationElement.IsEnabledProperty,
            AutomationElement.IsOffscreenProperty, AutomationElement.IsPasswordProperty, AutomationElement.BoundingRectangleProperty })
            cache.Add(property);
        using (cache.Activate()) return root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
    }

    internal static bool SilverBusy(string name, bool progress) => progress || name is
        "更新" or "立即更新" or "开始更新" or "更新游戏" or "预下载" or "下载" or "暂停下载" or "继续下载" or
        "恢复下载" or "正在下载" or "正在更新" or "暂停更新" or "继续更新" or "等待下载" or "检查更新中" or
        "下载中" or "更新中" or "等待更新" or "正在校验" or "正在安装" or "正在解压" or "正在检查资源完整性";

    // Release only the launcher's own session. A reused window has no root handle here.
    internal sealed record SilverSession(OfficialLauncherProfile Profile, Window Host)
    {
        internal static bool Enabled(string id, OfficialLauncherProfile profile, bool mainDesktop) =>
            mainDesktop && id.Equals("ok-spa", StringComparison.OrdinalIgnoreCase) && profile.CloseStartedClient &&
            profile.CloseOwnedLauncher;

        internal static bool IsChild(int root, long created, long exited, int parent, long host) =>
            root > 0 && parent == root && created > 0 && created <= host && host <= exited;

        internal static SilverSession? Capture(Process? root, OfficialLauncherProfile profile, Window host)
        {
            if (root == null || root.StartInfo.FileName != profile.LauncherPath)
                return null;
            try
            {
                // The bootstrapper usually exits before the game opens. Its original handle
                // still gives us the lifetime against which to check a potentially reused PID.
                var parent = ProcessAncestry.SnapshotParentIds().GetValueOrDefault(host.Pid);
                return IsChild(root.Id, root.StartTime.ToFileTimeUtc(),
                    root.HasExited ? root.ExitTime.ToFileTimeUtc() : long.MaxValue, parent, host.Created)
                    ? new(profile, host) : null;
            }
            catch (Exception) { return null; }
        }

        internal uint? Begin(Window client)
        {
            if (GetForegroundWindow() != client.Handle || IsIconic(client.Handle) ||
                !VisualKeysReleased(GetAsyncKeyState, true)) return null;
            try { return InputTick(); }
            catch (InvalidOperationException) { return null; }
        }

        private bool Quiet(uint input)
        {
            var foreground = GetForegroundWindow();
            return (foreground == Host.Handle || GetWindowThreadProcessId(foreground, out var pid) != 0 &&
                pid == Environment.ProcessId) && IsOriginalOwner(Host) && IsWindowVisible(Host.Handle) &&
                !IsIconic(Host.Handle) && IsWindowEnabled(Host.Handle) && GetLastActivePopup(Host.Handle) == Host.Handle &&
                !IsHungAppWindow(Host.Handle) && VisualKeysReleased(GetAsyncKeyState, true) && InputTick() == input;
        }

        internal static bool ConflictingProcess(string image, bool child) =>
            child && !image.Equals("SilverPalaceMonitorCN.exe", StringComparison.OrdinalIgnoreCase) ||
            image.Equals("SilverPalaceLauncherCN.exe", StringComparison.OrdinalIgnoreCase) ||
            image.Equals("SilverPalaceClient.exe", StringComparison.OrdinalIgnoreCase) ||
            image.Equals("Wuthering Waves.exe", StringComparison.OrdinalIgnoreCase) ||
            Games.Values.Any(game => image.Equals(game.Client, StringComparison.OrdinalIgnoreCase));

        internal bool OtherActivity(bool exited = false)
        {
            using var self = Process.GetCurrentProcess();
            var parents = ProcessAncestry.SnapshotParentIds();
            if (parents.ContainsKey(Host.Pid) == exited) return true;
            var processes = Process.GetProcesses();
            try
            {
                foreach (var process in processes)
                {
                    if (process.Id == Host.Pid) continue;
                    var image = process.ProcessName + ".exe";
                    var root = image.Equals("Launcher.exe", StringComparison.OrdinalIgnoreCase);
                    if (!root && !ConflictingProcess(image, parents.GetValueOrDefault(process.Id) == Host.Pid)) continue;
                    if (process.SessionId != self.SessionId) continue;
                    if (!root || GameGpuPreferenceService.QueryImagePath(process.Id) is not { } path ||
                        path.Equals(Profile.LauncherPath, StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        internal async Task<string> FinishAsync(uint input, CancellationToken token)
        {
            // A late UIA read can only produce an observation, never a delayed close.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(1000);
            var sent = await TryReleaseAsync(() => Quiet(input) && !OtherActivity()
                    ? InspectControls(Profile, Host, releaseOnly: true) : new(Step.Wait),
                ct => Task.Delay(180, ct),
                () => MatchesLauncherDigest(Host.Image, Profile.UiLauncherSha256) && !OtherActivity(),
                () => Quiet(input) && !limit.IsCancellationRequested &&
                    PostMessageW(Host.Handle, 0x0010 /* WM_CLOSE */, 0, 0), limit.Token).ConfigureAwait(false);
            if (sent) Volatile.Write(ref _silverExit, new(Host, Environment.TickCount64));
            return Loc.Get(sent ? "SP_CloseRequested" : "SP_Kept");
        }

        internal async Task<bool> TryReleaseAsync(Func<Observation> inspect, Func<CancellationToken, Task> delay,
            Func<bool> quiet, Func<bool> request, CancellationToken token)
        {
            try
            {
                var first = await Task.Run(inspect, token).WaitAsync(token).ConfigureAwait(false);
                if (first.Silver is not { } button || button.Window != Host || button.Profile != Profile) return false;
                await delay(token).ConfigureAwait(false);
                var ready = await Task.Run(() => inspect().Silver == button && !token.IsCancellationRequested && quiet(),
                    token).WaitAsync(token).ConfigureAwait(false);
                return ready && !token.IsCancellationRequested && request();
            }
            catch (Exception) { return false; }
        }
    }

    // Keep the original UIA rectangle, process creation time and window across every observation.
    internal sealed record SilverButton(OfficialLauncherProfile Profile, Window Window, int X, int Y, int Width, int Height)
    {
        public (int X, int Y) Center => (X + Width / 2, Y + Height / 2);

        public bool OwnsAll(Func<int, int, bool> owns)
        {
            if (Width <= 10 || Height <= 10) return false;
            foreach (var x in new[] { X + 3, Center.X, X + Width - 5 })
            foreach (var y in new[] { Y + 3, Center.Y, Y + Height - 3 })
                if (!owns(x, y)) return false;
            return true;
        }
    }

    internal static bool IsSilverLabel(OfficialLauncherProfile profile, Window window, string rootClass, string framework,
        string label, string controlClass) =>
        rootClass == "SilverPlaceLauncher" && framework == "Qt" &&
        label == "开始游戏" && controlClass == "qctrl_components::QctrlLabel" &&
        profile.UiLauncherPath is { } ui && Path.GetFileName(ui).Equals("SilverPalaceLauncherCN.exe", StringComparison.OrdinalIgnoreCase) &&
        Path.GetFullPath(ui).Equals(window.Image, StringComparison.OrdinalIgnoreCase) && Validate("ok-spa", profile) == null;

    // Last-input ticks wrap at 32 bits. Only a change within the synchronous cursor move
    // can replace the idle baseline. The full hover interval must then remain quiet.
    internal static bool IsMoveTick(uint previous, uint current, uint before, uint after) =>
        current == previous || unchecked(current - before) <= unchecked(after - before);

    // The launcher can hide immediately after the press. Restore its original topmost flag
    // even when hidden, but never modify a recycled handle or process.
    private static bool IsOriginalOwner(Window window)
    {
        try
        {
            using var process = Process.GetProcessById(window.Pid);
            return process.StartTime.ToFileTimeUtc() == window.Created &&
                GetWindowThreadProcessId(window.Handle, out var pid) != 0 && pid == window.Pid;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static bool TryClickSilver(SilverButton button, CancellationToken token, Action? starting = null)
    {
        var window = button.Window;
        var hwnd = window.Handle;
        var lastInput = InputTick();
        var repositioned = false;
        if (!DesktopIdleForClick((uint)Environment.TickCount, lastInput)) return false;
        if (!MatchesLauncherDigest(window.Image, button.Profile.UiLauncherSha256))
            throw new InvalidOperationException("白银之城启动器指纹缺失或已更改，请核对官方安装版本。");

        bool Quiet() => IsWindowEnabled(hwnd) && GetLastActivePopup(hwnd) == hwnd &&
            InputTick() == lastInput && GetAsyncKeyState(1) >= 0 && GetAsyncKeyState(2) >= 0 && GetAsyncKeyState(4) >= 0;

        bool Foreground() => GetForegroundWindow() == hwnd;
        bool OwnsButton() => Foreground() &&
            button.OwnsAll((x, y) => GetAncestor(WindowFromPoint(new(x, y)), 2 /* GA_ROOT */) == hwnd);

        void CheckUnchanged()
        {
            // A ready or pending client, different UI, popup, changed process, or new input invalidates the click.
            var current = Inspect(button.Profile);
            if (current.Silver is not { } next)
                throw new InvalidOperationException($"白银之城启动器未点击，{current.Reason}。");
            if (!IsOriginalOwner(window) || next.Window != window || next.Profile != button.Profile)
                throw new InvalidOperationException("白银之城启动器进程或窗口已更换，未点击。");
            if (!Quiet() || IsIconic(hwnd))
                throw new InvalidOperationException("白银之城启动器出现弹窗或桌面输入发生变化，未点击。");
            // Restoring the same Qt window can reflow its unique label once before the cursor moves.
            if (next == button) return;
            if (repositioned) throw new InvalidOperationException("白银之城开始按钮位置不稳定，未点击。");
            repositioned = true;
            button = next;
        }

        SilverButton ReadVisible()
        {
            CheckUnchanged();
            if (!Foreground())
                throw new InvalidOperationException("白银之城启动器未获得前台，未点击。");
            if (!OwnsButton())
                throw new InvalidOperationException("白银之城开始按钮被其他窗口遮挡，未点击。");
            return button;
        }

        void Pause(int milliseconds)
        {
            if (token.WaitHandle.WaitOne(milliseconds)) token.ThrowIfCancellationRequested();
        }

        if (!IsOriginalOwner(window) || !IsWindowVisible(hwnd) || !Quiet() || IsIconic(hwnd))
            throw new InvalidOperationException("白银之城启动器窗口已变更或有其他操作，未点击。");

        // UIA reports physical screen coordinates. Scope DPI awareness and z-order to this one click.
        var dpi = SetThreadDpiAwarenessContext(-4 /* PER_MONITOR_AWARE_V2 */);
        if (dpi == 0) throw new InvalidOperationException("无法核实启动器屏幕坐标，未点击。");
        var restoreZOrder = 0;
        void Restore()
        {
            if (Interlocked.Exchange(ref restoreZOrder, 0) == 1 && IsOriginalOwner(window))
            {
                const uint flags = 19 | 0x4000; // no move, size or activation; dispatch asynchronously
                if (!SetWindowPos(hwnd, -2 /* HWND_NOTOPMOST */, 0, 0, 0, 0, flags) && IsOriginalOwner(window))
                    SetWindowPos(hwnd, -2, 0, 0, 0, 0, flags);
            }
        }

        void RestoreMinimized()
        {
            // Balance even a canceled asynchronous minimize without activating on input or a popup.
            var activate = false;
            try { activate = !token.IsCancellationRequested && IsOriginalOwner(window) && IsIconic(hwnd) && Quiet(); }
            finally
            {
                if (IsOriginalOwner(window) && !ShowWindowAsync(hwnd, activate && MayActivate ? 9 /* SW_RESTORE */ : 4 /* SW_SHOWNOACTIVATE */)
                    && IsOriginalOwner(window) && !ShowWindowAsync(hwnd, 4))
                {
                    token.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("白银之城启动器未能还原，未点击。");
                }
            }
        }

        using var cleanup = token.Register(Restore);
        try
        {
            token.ThrowIfCancellationRequested();
            RecoverSilverForeground(Foreground, CheckUnchanged, () => SetForegroundWindow(hwnd),
                () => ShowWindowAsync(hwnd, 6 /* SW_MINIMIZE */), RestoreMinimized,
                () => BringWindowToTop(hwnd), Pause, token);
            if (!OwnsButton())
            {
                CheckUnchanged();
                token.ThrowIfCancellationRequested();
                var alreadyTopmost = (GetWindowLongW(hwnd, -20 /* GWL_EXSTYLE */) & 8) != 0;
                CheckGameDay();
                if (!SetWindowPos(hwnd, -1 /* HWND_TOPMOST */, 0, 0, 0, 0, 3))
                    throw new InvalidOperationException("无法显示白银之城启动器，未点击。");
                if (!alreadyTopmost) Interlocked.Exchange(ref restoreZOrder, 1);
                Pause(420);
            }
            ClickVerifiedSilver(button, ReadVisible, Pause, (x, y) =>
            {
                if (InputTick() != lastInput) throw new InvalidOperationException("桌面输入已变化，未移动光标。");
                var before = (uint)Environment.TickCount;
                CheckGameDay();
                if (!SetCursorPos(x, y)) throw new InvalidOperationException("无法定位白银之城开始按钮。");
                var after = (uint)Environment.TickCount;
                var updated = InputTick();
                if (!IsMoveTick(lastInput, updated, before, after) || !GetCursorPos(out var p) || (p.X, p.Y) != (x, y))
                    throw new InvalidOperationException("桌面输入已变化，未点击。");
                lastInput = updated;
            }, () => GetCursorPos(out var p) ? (p.X, p.Y) : throw new InvalidOperationException("无法读取光标位置。"),
                () => { starting?.Invoke(); CheckGameDay(); mouse_event(2, 0, 0, 0, 0); },
                () => mouse_event(4, 0, 0, 0, 0), token);
            return true;
        }
        finally
        {
            SetThreadDpiAwarenessContext(dpi);
            Restore();
        }
    }

    // The Qt launcher can remain behind a different launcher even after SetForegroundWindow.
    // Only cycle the verified target once. Check the actual foreground, not an API return value.
    internal static void RecoverSilverForeground(Func<bool> foreground, Action checkUnchanged,
        Action activate, Func<bool> minimize, Action restore, Action raise, Action<int> pause, CancellationToken token,
        string? failure = null)
    {
        bool NeedsFocus()
        {
            token.ThrowIfCancellationRequested();
            if (foreground()) return false;
            checkUnchanged();
            token.ThrowIfCancellationRequested();
            return !foreground();
        }

        if (!NeedsFocus()) return;
        CheckGameDay();
        activate();
        pause(400);
        if (!NeedsFocus()) return;
        CheckGameDay();
        if (!minimize()) throw new InvalidOperationException(failure ?? "白银之城启动器未能最小化，未点击。");
        try { pause(500); }
        finally { restore(); }
        token.ThrowIfCancellationRequested();
        pause(500);
        if (!NeedsFocus()) return;
        CheckGameDay();
        raise();
        pause(300);
    }

    internal static void ClickVerifiedSilver(SilverButton expected, Func<SilverButton?> inspectVisible,
        Action<int> pause, Action<int, int> move, Func<(int X, int Y)> cursor,
        Action down, Action up, CancellationToken token, string? failure = null)
    {
        SilverButton Check()
        {
            token.ThrowIfCancellationRequested();
            var found = inspectVisible();
            token.ThrowIfCancellationRequested();
            if (found == null || found.Window != expected.Window || found.Profile != expected.Profile)
                throw new InvalidOperationException(failure ?? "白银之城按钮或窗口发生变化，未点击。");
            return found;
        }

        var first = Check();
        pause(530);
        var stable = Check();
        if (stable != first)
        {
            if (first != expected) throw new InvalidOperationException(failure ?? "白银之城开始按钮位置不稳定，未点击。");
            pause(530);
            if (Check() != stable) throw new InvalidOperationException(failure ?? "白银之城开始按钮位置不稳定，未点击。");
        }
        CheckGameDay();
        move(stable.Center.X, stable.Center.Y);
        pause(180);
        if (Check() != stable) throw new InvalidOperationException(failure ?? "白银之城开始按钮已移动，未点击。");
        if (cursor() != stable.Center) throw new InvalidOperationException(failure ?? "光标位置发生变化，未点击。");
        token.ThrowIfCancellationRequested();
        CheckGameDay();
        down();
        try { pause(90); }
        finally { up(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputInfo { public uint Size, Tick; }

    private static uint InputTick()
    {
        var input = new InputInfo { Size = (uint)Marshal.SizeOf<InputInfo>() };
        return GetLastInputInfo(ref input) ? input.Tick : throw new InvalidOperationException("无法核对当前桌面输入。");
    }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref InputInfo input);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extra);
}

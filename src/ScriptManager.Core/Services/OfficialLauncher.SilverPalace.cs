using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // The deadline can fire while UIA is blocked, or between mouse down and mouse up.
    // Keep only the launcher's handle and the stage. Never log window text.
    internal enum SilverStage { Inspecting, Button, Dialog, Update, Existing, Verifying, Idle, Pressing, Client }

    internal sealed class SilverProgress
    {
        internal volatile nint Launcher;
        internal volatile SilverStage Stage;

        internal void Inspecting()
        {
            Launcher = 0;
            Stage = SilverStage.Inspecting;
        }

        internal void Observed(Observation current) => Stage = current.Step switch
        {
            Step.Ready => SilverStage.Existing,
            Step.Update => SilverStage.Update,
            Step.Start => SilverStage.Verifying,
            _ => current.SilverWait
        };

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
                if (IsOriginalOwner(window) && !ShowWindowAsync(hwnd, activate ? 9 /* SW_RESTORE */ : 4 /* SW_SHOWNOACTIVATE */)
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
                if (!SetWindowPos(hwnd, -1 /* HWND_TOPMOST */, 0, 0, 0, 0, 3))
                    throw new InvalidOperationException("无法显示白银之城启动器，未点击。");
                if (!alreadyTopmost) Interlocked.Exchange(ref restoreZOrder, 1);
                Pause(420);
            }
            ClickVerifiedSilver(button, ReadVisible, Pause, (x, y) =>
            {
                if (InputTick() != lastInput) throw new InvalidOperationException("桌面输入已变化，未移动光标。");
                var before = (uint)Environment.TickCount;
                if (!SetCursorPos(x, y)) throw new InvalidOperationException("无法定位白银之城开始按钮。");
                var after = (uint)Environment.TickCount;
                var updated = InputTick();
                if (!IsMoveTick(lastInput, updated, before, after) || !GetCursorPos(out var p) || (p.X, p.Y) != (x, y))
                    throw new InvalidOperationException("桌面输入已变化，未点击。");
                lastInput = updated;
            }, () => GetCursorPos(out var p) ? (p.X, p.Y) : throw new InvalidOperationException("无法读取光标位置。"),
                () => { starting?.Invoke(); mouse_event(2, 0, 0, 0, 0); },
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
        activate();
        pause(400);
        if (!NeedsFocus()) return;
        if (!minimize()) throw new InvalidOperationException(failure ?? "白银之城启动器未能最小化，未点击。");
        try { pause(500); }
        finally { restore(); }
        token.ThrowIfCancellationRequested();
        pause(500);
        if (!NeedsFocus()) return;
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
        move(stable.Center.X, stable.Center.Y);
        pause(180);
        if (Check() != stable) throw new InvalidOperationException(failure ?? "白银之城开始按钮已移动，未点击。");
        if (cursor() != stable.Center) throw new InvalidOperationException(failure ?? "光标位置发生变化，未点击。");
        token.ThrowIfCancellationRequested();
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

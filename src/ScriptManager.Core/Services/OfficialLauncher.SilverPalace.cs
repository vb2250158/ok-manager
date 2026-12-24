using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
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
        if (unchecked((uint)Environment.TickCount - lastInput) < 4200) return false;
        if (!MatchesLauncherDigest(window.Image, button.Profile.UiLauncherSha256))
            throw new InvalidOperationException("白银之城启动器指纹缺失或已更改，请核对官方安装版本。");

        bool Unobstructed() => IsWindowEnabled(hwnd) && GetLastActivePopup(hwnd) == hwnd && !IsIconic(hwnd) &&
            InputTick() == lastInput && GetAsyncKeyState(1) >= 0 && GetAsyncKeyState(2) >= 0 && GetAsyncKeyState(4) >= 0;

        bool OwnsButton() => GetForegroundWindow() == hwnd &&
            button.OwnsAll((x, y) => GetAncestor(WindowFromPoint(new(x, y)), 2 /* GA_ROOT */) == hwnd);

        SilverButton? ReadVisible()
        {
            // A ready or pending client, different UI, popup, changed process, or new input invalidates the click.
            var current = Inspect(button.Profile);
            if (current.Silver is not { } next)
                throw new InvalidOperationException($"白银之城启动器未点击，{current.Reason}。");
            if (!IsOriginalOwner(window) || next.Window != window)
                throw new InvalidOperationException("白银之城启动器进程或窗口已更换，未点击。");
            if (next != button)
                throw new InvalidOperationException("白银之城开始按钮已移动，未点击。");
            if (!Unobstructed())
                throw new InvalidOperationException("白银之城启动器出现弹窗或桌面输入发生变化，未点击。");
            if (GetForegroundWindow() != hwnd)
                throw new InvalidOperationException("白银之城启动器未获得前台，未点击。");
            if (!OwnsButton())
                throw new InvalidOperationException("白银之城开始按钮被其他窗口遮挡，未点击。");
            return next;
        }

        void Pause(int milliseconds)
        {
            if (token.WaitHandle.WaitOne(milliseconds)) token.ThrowIfCancellationRequested();
        }

        if (!IsOriginalOwner(window) || !IsWindowVisible(hwnd) || !Unobstructed())
            throw new InvalidOperationException("白银之城启动器窗口已变更或有其他操作，未点击。");

        // UIA reports physical screen coordinates. Scope DPI awareness and z-order to this one click.
        var dpi = SetThreadDpiAwarenessContext(-4 /* PER_MONITOR_AWARE_V2 */);
        if (dpi == 0) throw new InvalidOperationException("无法核实启动器屏幕坐标，未点击。");
        var restoreZOrder = 0;
        void Restore()
        {
            if (Interlocked.Exchange(ref restoreZOrder, 0) == 1 && IsOriginalOwner(window))
                SetWindowPos(hwnd, -2 /* HWND_NOTOPMOST */, 0, 0, 0, 0, 19 | 0x4000 /* ASYNCWINDOWPOS */);
        }

        using var cleanup = token.Register(Restore);
        try
        {
            token.ThrowIfCancellationRequested();
            if (!OwnsButton())
            {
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

    internal static void ClickVerifiedSilver(SilverButton expected, Func<SilverButton?> inspectVisible,
        Action<int> pause, Action<int, int> move, Func<(int X, int Y)> cursor,
        Action down, Action up, CancellationToken token)
    {
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (inspectVisible() != expected) throw new InvalidOperationException("白银之城按钮或窗口发生变化，未点击。");
            token.ThrowIfCancellationRequested();
        }

        Check();
        pause(530);
        Check();
        move(expected.Center.X, expected.Center.Y);
        pause(180);
        Check();
        if (cursor() != expected.Center) throw new InvalidOperationException("光标位置发生变化，未点击。");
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
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, nuint extra);
}

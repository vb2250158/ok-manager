using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using ScriptManager.Core.Models;

namespace ScriptManager.Win32;

/// <summary>
/// Per-game policy evaluated by <see cref="GameWindowFitter"/>.
/// <see cref="FitToScreen"/> = false explicitly opts a matching window out of both known-game and
/// strict oversized-window fitting.
/// </summary>
public sealed record GameWindowFitRule(GameWindowSpec Spec, bool FitToScreen = true, string? ScriptId = null);

/// <summary>
/// Child Session helper: a windowed game whose client area is as large as the session desktop
/// (e.g. 1920x1080 in a 1920x1080 session) cannot fit with its title bar and borders, so the game
/// either shrinks its client area or leaves part of it off-screen, and screen capture fails.
/// Watches top-level windows in the Child Session and removes the frame + moves to the monitor
/// origin (borderless windowed) when:
/// - a known game window's frame overflows or is clamped/maximized to the work area, or
/// - any unmaximized window (e.g. a manually opened game) has a client area at least as large as
///   the monitor so its frame overflows the screen.
/// </summary>
public sealed class GameWindowFitter
{
    /// <summary>Limit repeated frame removal and consecutive failed adjustments per window.</summary>
    public const int MaxAttemptsPerWindow = 5;

    // Skip one normal two-second poll if a game immediately undoes a borderless resize.
    private const int RecoveryIntervalMs = 4000;
    private const int MinGameWindowSide = 400;

    // Slack used to decide that a shrunk client area was meant to fill the screen:
    // caption (~30-40 px) + borders + taskbar (~40-50 px) at up to 150% scale.
    private const int FullWidthSlack = 64;
    private const int FullHeightSlack = 128;

    private readonly Func<IReadOnlyList<GameWindowFitRule>> _rulesProvider;
    private readonly bool _fitUnknownOversizedWindows;
    private readonly Action<string?, string> _log;
    private readonly Dictionary<IntPtr, FitState> _attempts = new();

    public Func<string>? PrepareFullscreen { get; init; }

    private readonly record struct FitState(
        Rectangle? LastTarget, int FrameAttempts, int ConsecutiveFailures, long NextRecoveryMs,
        Size? PendingOuterSize)
    {
        public FitState AfterAttempt(WindowCandidate window, Rectangle target, Size? measured, long nowMs)
        {
            bool hadFrame = window.HasFrame;
            bool fitted = measured == target.Size;
            // #141: frame removal can leave the old outer size as the new client size.
            var pending = hadFrame ? (measured == window.WindowRect.Size ? measured : null) : PendingOuterSize;
            // Frame removal starts a new recovery cycle. A successful recovery
            // ends it even if the game later undoes the resize.
            long nextRecovery = 0;
            if (!hadFrame) nextRecovery = fitted ? long.MaxValue : nowMs + RecoveryIntervalMs;
            return new FitState(
                fitted || (hadFrame && measured.HasValue) ? target : LastTarget,
                FrameAttempts + (hadFrame ? 1 : 0),
                fitted ? 0 : ConsecutiveFailures + 1,
                nextRecovery, fitted ? null : pending);
        }
    }

    public GameWindowFitter(GameWindowSpec spec, Action<string> log)
        : this(
            () => spec.IsEmpty ? Array.Empty<GameWindowFitRule>() : new[] { new GameWindowFitRule(spec, spec.FitToScreen != false) },
            (_, message) => log(message),
            fitUnknownOversizedWindows: false)
    {
    }

    public GameWindowFitter(
        Func<IReadOnlyList<GameWindowFitRule>> rulesProvider,
        Action<string?, string> log,
        bool fitUnknownOversizedWindows = true)
    {
        _rulesProvider = rulesProvider;
        _log = log;
        _fitUnknownOversizedWindows = fitUnknownOversizedWindows;
    }

    /// <summary>Polls top-level windows until cancelled and fits any oversized game window.</summary>
    public async Task RunAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                TryFitOnce();
            }
            catch (Exception ex)
            {
                _log(null, $"调整游戏窗口失败：{ex.Message}");
            }

            try
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Scans top-level windows once. Returns true when at least one window was changed.</summary>
    public bool TryFitOnce()
    {
        var rules = _rulesProvider();
        if (!_fitUnknownOversizedWindows && rules.Count == 0) return false;

        var previous = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            PruneClosedHandles();
            var candidates = EnumerateCandidateWindows();
            var fittedAny = false;

            foreach (var candidate in candidates)
            {
                if (TryFitWindow(candidate, rules, Environment.TickCount64, ApplyBorderless))
                    fittedAny = true;
            }

            return fittedAny;
        }
        finally
        {
            if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
        }
    }

    internal bool TryFitWindow(WindowCandidate candidate, IReadOnlyList<GameWindowFitRule> rules,
        long nowMs, Func<WindowCandidate, Rectangle, string?, Size?> apply)
    {
        _attempts.TryGetValue(candidate.Handle, out var state);
        if (state.ConsecutiveFailures >= MaxAttemptsPerWindow ||
            (candidate.HasFrame ? state.FrameAttempts >= MaxAttemptsPerWindow : nowMs < state.NextRecoveryMs))
            return false;

        var decision = EvaluateWindow(candidate.ProcessName, candidate.Title, candidate.WindowRect,
            candidate.ClientSize, candidate.MonitorRect, candidate.WorkArea, candidate.HasFrame,
            candidate.IsMaximized, rules, _fitUnknownOversizedWindows, state.LastTarget, state.PendingOuterSize);
        if (decision.Target is not { } target) return false;

        // A successful SetWindowPos can still leave the client clamped to the work area.
        // Remember frame removal even when clamped. Keep the prior target on a failed
        // borderless recovery so the next poll can retry within the existing limits.
        var actual = apply(candidate, target, decision.ScriptId);
        var fitted = actual == target.Size;
        var next = state.AfterAttempt(candidate, target, actual, nowMs);
        _attempts[candidate.Handle] = next;
        if (next.ConsecutiveFailures == MaxAttemptsPerWindow)
            _log(decision.ScriptId, $"窗口「{candidate.ProcessName}」连续调整失败 {MaxAttemptsPerWindow} 次，停止调整此窗口。");
        else if (candidate.HasFrame && next.FrameAttempts == MaxAttemptsPerWindow)
            _log(decision.ScriptId, $"窗口「{candidate.ProcessName}」已尝试去除边框 {MaxAttemptsPerWindow} 次，不再重复去除边框。");
        return fitted;
    }

    /// <summary>
    /// Decides whether a window should be made borderless, respecting explicit opt-out rules first,
    /// then known game rules (relaxed fit), then unknown oversized windows (strict fit).
    /// </summary>
    public static (Rectangle? Target, string? ScriptId) EvaluateWindow(
        string? processName,
        string? windowTitle,
        Rectangle windowRect,
        Size clientSize,
        Rectangle monitor,
        Rectangle workArea,
        bool hasFrame,
        bool isMaximized,
        IReadOnlyList<GameWindowFitRule> rules,
        bool fitUnknownOversizedWindows,
        Rectangle? lastTarget = null,
        Size? pendingOuterSize = null)
    {
        // Only recover a taskbar clamp (#90) or the exact failed measurement for this handle.
        bool retryOuterSize = pendingOuterSize == clientSize &&
            clientSize.Width > monitor.Width && clientSize.Height >= monitor.Height;
        bool clamped = clientSize.Width == monitor.Width &&
            monitor.Height - clientSize.Height is > 0 and <= FullHeightSlack;
        if (!hasFrame && (lastTarget != monitor || windowRect.Location != monitor.Location ||
            windowRect.Size != clientSize || !(clamped || retryOuterSize)))
            return (null, null);

        var matchedKnown = false;
        string? matchedScriptId = null;

        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            if (rule.Spec.IsEmpty || !rule.Spec.Matches(processName, windowTitle))
                continue;

            if (!rule.FitToScreen)
                return (null, null);

            matchedKnown = true;
            if (matchedScriptId is null && !string.IsNullOrWhiteSpace(rule.ScriptId))
                matchedScriptId = rule.ScriptId;
        }

        if (matchedKnown)
        {
            if (!hasFrame)
            {
                if (retryOuterSize)
                    return (monitor, matchedScriptId);

                // A measured fullscreen fit was undone between polls. Honor the
                // observed clamp even if Explorer now reports the whole desktop.
                var available = Rectangle.Intersect(windowRect, workArea);
                var fallback = monitor.Width * 9 == monitor.Height * 16 ? Fit16By9(available) : null;
                return (fallback ?? monitor, matchedScriptId);
            }
            return (ComputeFitTarget(windowRect, clientSize, monitor, workArea, hasFrame, isMaximized), matchedScriptId);
        }

        if (!fitUnknownOversizedWindows)
            return (null, null);

        return (ComputeStrictOversizedTarget(windowRect, clientSize, monitor, hasFrame, isMaximized), null);
    }

    // MaaEnd's Win32 checker requires at least 1280x720 and exactly 1280x720 after scaling.
    private static Rectangle? Fit16By9(Rectangle available)
    {
        var scale = Math.Min(available.Width / 16, available.Height / 9);
        if (scale < 80) return null;
        var width = scale * 16;
        var height = scale * 9;
        return new Rectangle(available.Left + (available.Width - width) / 2,
            available.Top + (available.Height - height) / 2, width, height);
    }

    /// <summary>
    /// Returns where a known game's borderless client area should go, or null when the window
    /// already fits (or has no frame to remove).
    /// </summary>
    public static Rectangle? ComputeFitTarget(
        Rectangle windowRect, Size clientSize, Rectangle monitor, Rectangle workArea, bool hasFrame, bool isMaximized)
    {
        if (!hasFrame) return null;
        if (clientSize.Width < MinGameWindowSide || clientSize.Height < MinGameWindowSide) return null;
        if (monitor.Width <= 0 || monitor.Height <= 0) return null;

        var fits = !isMaximized &&
                   workArea.Contains(windowRect) &&
                   windowRect.Width < workArea.Width &&
                   windowRect.Height < workArea.Height;
        if (fits) return null;

        // Only full-screen sized games are touched: a smaller window that merely sits off-screen
        // is left for the game / user (its frame would fit).
        var nearFullWidth = clientSize.Width >= monitor.Width - FullWidthSlack;
        var nearFullHeight = clientSize.Height >= monitor.Height - FullHeightSlack;
        if (!isMaximized && !nearFullWidth && !nearFullHeight) return null;

        // The game either kept its full client size (frame off-screen) or shrank it to fit the
        // work area; either way it was meant to fill the screen in that dimension.
        var width = nearFullWidth || isMaximized ? monitor.Width : Math.Min(clientSize.Width, monitor.Width);
        var height = nearFullHeight || isMaximized ? monitor.Height : Math.Min(clientSize.Height, monitor.Height);
        var x = monitor.Left + (monitor.Width - width) / 2;
        var y = monitor.Top + (monitor.Height - height) / 2;
        return new Rectangle(x, y, width, height);
    }

    /// <summary>
    /// Strict check for unknown (e.g. manually opened) windows: only matches an unmaximized framed
    /// window whose client area is at least as large as the monitor, so normal desktop apps
    /// (Explorer, browsers, editors) maximized to the work area are never touched.
    /// </summary>
    public static Rectangle? ComputeStrictOversizedTarget(
        Rectangle windowRect, Size clientSize, Rectangle monitor, bool hasFrame, bool isMaximized)
    {
        if (!hasFrame || isMaximized) return null;
        if (clientSize.Width < MinGameWindowSide || clientSize.Height < MinGameWindowSide) return null;
        if (monitor.Width <= 0 || monitor.Height <= 0) return null;

        if (clientSize.Width < monitor.Width || clientSize.Height < monitor.Height) return null;
        if (windowRect.Width <= monitor.Width && windowRect.Height <= monitor.Height) return null;

        return monitor;
    }

    private Size? ApplyBorderless(WindowCandidate candidate, Rectangle target, string? scriptId)
    {
        var label = candidate.ProcessName ?? "游戏";
        if (candidate.IsMaximized) ShowWindow(candidate.Handle, SW_RESTORE);
        if (candidate.HasFrame && target == candidate.MonitorRect && target.Location == Point.Empty &&
            PrepareFullscreen is { } prepare)
            _log(scriptId, "调整窗口前：" + prepare());

        SetLastError(0);
        var newStyle = candidate.Style & ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
        if (SetWindowLongPtrW(candidate.Handle, GWL_STYLE, (IntPtr)newStyle) == IntPtr.Zero && Marshal.GetLastWin32Error() != 0)
        {
            _log(scriptId, $"无法去除窗口「{label}」边框（错误 {Marshal.GetLastWin32Error()}），程序可能以更高权限运行。");
            return null;
        }

        var exStyle = (long)GetWindowLongPtrW(candidate.Handle, GWL_EXSTYLE);
        var newExStyle = exStyle & ~(WS_EX_DLGMODALFRAME | WS_EX_WINDOWEDGE | WS_EX_CLIENTEDGE | WS_EX_STATICEDGE);
        if (newExStyle != exStyle) SetWindowLongPtrW(candidate.Handle, GWL_EXSTYLE, (IntPtr)newExStyle);

        if (!SetWindowPos(candidate.Handle, IntPtr.Zero, target.X, target.Y, target.Width, target.Height,
                SWP_FRAMECHANGED | SWP_NOZORDER | SWP_NOOWNERZORDER | SWP_NOACTIVATE))
        {
            _log(scriptId, $"无法移动窗口「{label}」（错误 {Marshal.GetLastWin32Error()}）。");
            return null;
        }

        if (!GetClientRect(candidate.Handle, out var after))
        {
            _log(scriptId, $"无法确认窗口「{label}」调整后的客户区大小。");
            return Size.Empty;
        }
        var actual = new Size(after.Right - after.Left, after.Bottom - after.Top);
        if (actual != target.Size)
        {
            _log(scriptId, $"窗口「{label}」调整后客户区为 {actual.Width}x{actual.Height}，未达到目标 {target.Width}x{target.Height}。");
            return actual;
        }
        var reason = candidate.HasFrame ? "边框超出子会话屏幕" : "无边框客户区再次缩小";
        _log(scriptId, $"窗口「{label}」{reason}（句柄 0x{candidate.Handle:X}，窗口 {candidate.WindowRect.Width}x{candidate.WindowRect.Height}，" +
                       $"客户区 {candidate.ClientSize.Width}x{candidate.ClientSize.Height}，屏幕 {candidate.MonitorRect.Width}x{candidate.MonitorRect.Height}，" +
                       $"工作区 {candidate.WorkArea.Width}x{candidate.WorkArea.Height} @ ({candidate.WorkArea.X},{candidate.WorkArea.Y})），" +
                       $"已调整为无边框：客户区 {actual.Width}x{actual.Height} @ ({target.X},{target.Y})。");
        return actual;
    }

    internal sealed record WindowCandidate(
        IntPtr Handle,
        string? ProcessName,
        string Title,
        long Style,
        bool HasFrame,
        bool IsMaximized,
        Rectangle WindowRect,
        Size ClientSize,
        Rectangle MonitorRect,
        Rectangle WorkArea);

    private List<WindowCandidate> EnumerateCandidateWindows()
    {
        var results = new List<WindowCandidate>();
        var names = new Dictionary<uint, string?>();

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return true;

            var style = (long)GetWindowLongPtrW(hwnd, GWL_STYLE);
            var hasFrame = (style & (WS_CAPTION | WS_THICKFRAME)) != 0;
            if (!hasFrame && !_attempts.ContainsKey(hwnd)) return true;

            if (!GetWindowRect(hwnd, out var wr) || !GetClientRect(hwnd, out var cr)) return true;
            var clientSize = new Size(cr.Right - cr.Left, cr.Bottom - cr.Top);
            if (clientSize.Width < MinGameWindowSide || clientSize.Height < MinGameWindowSide) return true;

            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (monitor == IntPtr.Zero || !GetMonitorInfoW(monitor, ref mi)) return true;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (!names.TryGetValue(pid, out var name))
                names[pid] = name = GetProcessName((int)pid);

            results.Add(new WindowCandidate(
                hwnd,
                name,
                GetTitle(hwnd),
                style,
                hasFrame,
                IsZoomed(hwnd),
                Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom),
                clientSize,
                Rectangle.FromLTRB(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom),
                Rectangle.FromLTRB(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom)));
            return true;
        }, IntPtr.Zero);

        return results;
    }

    private void PruneClosedHandles()
    {
        if (_attempts.Count == 0) return;
        List<IntPtr>? stale = null;
        foreach (var hwnd in _attempts.Keys)
        {
            if (!IsWindow(hwnd))
                (stale ??= new List<IntPtr>()).Add(hwnd);
        }
        if (stale is not null)
        {
            foreach (var hwnd in stale) _attempts.Remove(hwnd);
        }
    }

    private static string GetTitle(IntPtr hwnd)
    {
        var length = GetWindowTextLengthW(hwnd);
        if (length <= 0) return string.Empty;
        var sb = new StringBuilder(length + 1);
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string? GetProcessName(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName + ".exe";
        }
        catch
        {
            return null;
        }
    }

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const long WS_CAPTION = 0x00C00000;
    private const long WS_THICKFRAME = 0x00040000;
    private const long WS_SYSMENU = 0x00080000;
    private const long WS_MINIMIZEBOX = 0x00020000;
    private const long WS_MAXIMIZEBOX = 0x00010000;
    private const long WS_EX_DLGMODALFRAME = 0x00000001;
    private const long WS_EX_WINDOWEDGE = 0x00000100;
    private const long WS_EX_CLIENTEDGE = 0x00000200;
    private const long WS_EX_STATICEDGE = 0x00020000;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const int SW_RESTORE = 9;
    private const uint GW_OWNER = 4;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private static readonly IntPtr DpiAwarenessPerMonitorV2 = new(-4);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hwnd, int cmd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("kernel32.dll")]
    private static extern void SetLastError(uint code);
}

using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // System hard errors belong to CSRSS, not to the game. Never infer a relationship
    // from an HWND owner, a filename or the presence of an error code alone.
    internal sealed class NteCrashDialog(StartupOrigin origin, Window client, long generation)
    {
        internal sealed record Snapshot(Window Game, Window Child, int Parent, int Session,
            int ChildSession, int DialogSession, int SystemPid, nint Dialog, nint Body, nint Button,
            string Title, string Message, string Label, int ButtonId, uint Input);

        internal static bool Matches(Window client, Snapshot p) => Rejection(client, p) == null;

        internal static string? Rejection(Window client, Snapshot p)
        {
            if (client.Handle == 0 || client.Pid <= 0 || client.Created <= 0 || p.Game != client ||
                !Path.GetFileName(client.Image).Equals("HTGame.exe", StringComparison.OrdinalIgnoreCase))
                return "原游戏窗口或进程已变化";
            if (p.Parent != client.Pid || p.Child.Pid <= 0 || p.Child.Pid == p.Parent ||
                p.Child.Created <= client.Created || p.Child.Handle != 0)
                return "子进程的父进程、创建时间或窗口不符";
            if (p.Session <= 0 || p.Session != p.ChildSession || p.Session != p.DialogSession ||
                p.SystemPid <= 0 || p.SystemPid == p.Child.Pid || p.SystemPid == p.Parent)
                return "进程会话或错误框归属不符";
            if (p.Dialog == p.Button || p.Dialog == p.Body || p.Button == p.Body ||
                p.Dialog == 0 || p.Body == 0 || p.Button == 0 || p.ButtonId != 2 || p.Label != "确定")
                return "未核实唯一的确定按钮";

            var root = Path.GetDirectoryName(client.Image);
            if (root == null || !Path.IsPathFullyQualified(root) || Path.GetDirectoryName(root) == null ||
                !Path.IsPathFullyQualified(p.Child.Image) ||
                !Path.GetFileName(p.Child.Image).Equals("CrashCapture.exe", StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFullPath(p.Child.Image).StartsWith(Path.TrimEndingDirectorySeparator(root) +
                    Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return "无法核实子程序路径属于本次游戏目录";

            // Accept only the Windows startup-error wording, including spacing and quote variants.
            // Extra text, including a report/upload request or another code, fails closed.
            return Regex.IsMatch(p.Title, @"\ACrashCapture\.exe\s*-\s*(?:Application Error|应用程序错误)\z",
                       RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
                Regex.IsMatch(Regex.Replace(p.Message, @"\s+", ""),
                    @"\A应用程序无法正常启动[（(]0[xX][cC]0000142[）)][。.]?请(?:单击|点击)[“""「]?确定[”""」]?(?:以)?关闭(?:该)?应用程序[。.]?\z")
                ? null : "标题、启动失败提示或错误号不符";
        }

        private string _reason = "无法核对原窗口";
        private int _seen, _spent, _attempted;
        private (int Pid, long Created)? _child;
        internal string Describe(string result) => result == Confirmed ? result : $"{result}（{_reason}）";
        internal bool Attempted => Volatile.Read(ref _attempted) != 0;

        // This lives inside the existing wait. There is no background task that can outlive
        // the desktop lease. A stop interrupts retries; an uncertain delivery is never retried.
        internal async Task<string?> ObserveAsync(Task helperExit, CancellationToken token)
        {
            if (Volatile.Read(ref _seen) != 0) return null;
            try
            {
                do
                {
                    await Task.WhenAny(helperExit, Task.Delay(3000, token)).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (helperExit.IsCompleted) return null;
                    if (!IsHungAppWindow(client.Handle)) continue;
                    _reason = "无法核实原游戏窗口与进程";
                    if (!IsOriginalOwner(client)) return Skipped;
                    _reason = "未找到唯一且可核实的系统错误框";
                    var dialogs = Dialogs();
                    if (dialogs.Count == 0) continue;
                    if (Interlocked.Exchange(ref _seen, 1) != 0 || dialogs is not [var dialog]) return Skipped;
                    var thread = GetWindowThreadProcessId(dialog, out var owner);
                    if (thread == 0 || owner == 0) return Skipped;
                    bool Same() => DesktopInputs.SoleRun() == generation &&
                        GetWindowThreadProcessId(dialog, out var current) == thread && current == owner &&
                        Dialogs() is [var only] && only == dialog;
                    var sample = await FirstAsync(helperExit, Same, Read, Task.Delay, token).ConfigureAwait(false);
                    if (sample == null || sample.Dialog != dialog || sample.SystemPid != owner) return Skipped;
                    var first = true;
                    Snapshot? Recheck()
                    {
                        if (!first) return !helperExit.IsCompleted && Same() ? Read() : null;
                        first = false;
                        return sample;
                    }
                    return await TryOnceAsync(Recheck, p => Send(p, helperExit, token), Gone, Task.Delay, token)
                        .ConfigureAwait(false);
                } while (!helperExit.IsCompleted);
                return null;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { return Attempted ? Unconfirmed : Skipped; }
        }

        // Before the first complete sample, allow the original dialog to finish initializing
        // and the normal desktop idle interval to elapse. Never poll past helper termination.
        internal static async Task<Snapshot?> FirstAsync(Task helperExit, Func<bool> same, Func<Snapshot?> read,
            Func<int, CancellationToken, Task> delay, CancellationToken token)
        {
            for (var i = 0; i <= 6; i++)
            {
                token.ThrowIfCancellationRequested();
                if (helperExit.IsCompleted || !same()) break;
                if (read() is { } p) return p;
                if (i < 6) await Task.WhenAny(helperExit, delay(750, token)).ConfigureAwait(false);
            }
            return null;
        }

        internal const string Skipped = "异环错误框证据不完整或已变化，保留现场。";
        internal const string Unconfirmed = "异环 CrashCapture 启动失败，已尝试一次确认，未证实全部退出，保留现场。";
        internal const string Confirmed = "异环 CrashCapture 启动失败，已确认错误框、子进程和原游戏退出。";

        internal async Task<string?> TryOnceAsync(Func<Snapshot?> read, Func<Snapshot, bool?> send,
            Func<Snapshot, bool> gone, Func<int, CancellationToken, Task> delay, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref _spent, 1) != 0 || read() is not { } p) return Skipped;
            if (Rejection(client, p) is { } cause)
            {
                _reason = cause;
                return Skipped;
            }
            await delay(400, token).ConfigureAwait(false);
            if (read() != p || read() != p) return Skipped;
            token.ThrowIfCancellationRequested();
            _reason = "原按钮或桌面输入已变化";
            // A timeout is not proof that BM_CLICK was lost. Always check the original objects.
            if (send(p) == null) return Skipped;
            Volatile.Write(ref _attempted, 1);
            for (var i = 0; i < 15; i++)
            {
                await delay(200, token).ConfigureAwait(false);
                if (gone(p)) return Confirmed;
            }
            return Unconfirmed;
        }

        private bool Gone(Snapshot p)
        {
            _reason = "无法确认原错误框已消失";
            if (IsWindow(p.Dialog) || Dialogs().Count != 0) return false;
            _reason = "无法确认原子进程已退出";
            if (!OriginalProcessExited(p.Child)) return false;
            _reason = "无法确认原游戏进程和窗口已退出";
            return !IsWindow(p.Game.Handle) && OriginalProcessExited(p.Game);
        }

        private bool? Send(Snapshot p, Task helperExit, CancellationToken token) =>
            IsOriginalOwner(client) &&
            GetDlgItem(p.Dialog, 2) == p.Button && GetParent(p.Button) == p.Dialog &&
            GetWindowThreadProcessId(p.Button, out var owner) != 0 && owner == p.SystemPid &&
            OnTarget(p.Dialog, p.Button) && DesktopInputs.SoleRun() == generation &&
            WeGameRecovery.Input() == p.Input && !helperExit.IsCompleted && !token.IsCancellationRequested
                ? SendMessageTimeoutW(p.Button, 0x00F5 /* BM_CLICK */, 0, 0, 2, 2500, out _) != 0 : null;

        private bool OnTarget(nint dialog, nint button)
        {
            var focus = GetForegroundWindow();
            var point = new Point();
            return (focus == client.Handle || focus == dialog) &&
                IsWindowVisible(button) && IsWindowEnabled(button) &&
                GetClientRect(button, out var bounds) && bounds.Width > 0 && bounds.Height > 0 &&
                ClientToScreen(button, ref point) &&
                WindowFromPoint(new Point(point.X + bounds.Width / 2, point.Y + bounds.Height / 2)) == button &&
                VisualKeysReleased(GetAsyncKeyState, true) && GetAsyncKeyState(27) >= 0;
        }

        private Snapshot? Read()
        {
            _reason = "桌面归属或操作输入已变化";
            if (DesktopInputs.SoleRun() != generation || !WeGameRecovery.IsGameDesktop() ||
                WeGameRecovery.Input() is not { } input || !DesktopIdleForClick((uint)Environment.TickCount, input))
                return null;
            _reason = "无法核验原游戏路径或启动器进程链";
            if (FindWindow(client.Image, null, out _) != client || !HasLaunchOrigin(origin, client)) return null;
            _reason = "无法确认原游戏窗口持续无响应";
            if (!IsHungAppWindow(client.Handle) || !IsWindowEnabled(client.Handle) || IsIconic(client.Handle) ||
                GetLastActivePopup(client.Handle) != client.Handle || ClassName(client.Handle) != "UnrealWindow" ||
                SendMessageTimeoutW(client.Handle, 0 /* WM_NULL */, 0, 0, 0x21, 250, out _) != 0 ||
                Marshal.GetLastPInvokeError() is not (0 or 1460)) return null;

            _reason = "找不到唯一的 CrashCapture 子进程";
            var children = Process.GetProcessesByName("CrashCapture");
            try
            {
                using var self = Process.GetCurrentProcess();
                if (children is not [var child] || child.MainWindowHandle != 0) return null;
                _reason = "无法核验子进程的父进程和创建时间";
                if (!ProcessAncestry.SnapshotParentIds().TryGetValue(child.Id, out var parent) ||
                    parent != client.Pid) return null;
                var created = child.StartTime.ToFileTimeUtc();
                _child ??= (child.Id, created);
                if (_child != (child.Id, created)) return null;
                _reason = "无法读取子程序路径";
                if (GameGpuPreferenceService.QueryImagePath(child.Id) is not { } image) return null;
                _reason = "未找到唯一的系统错误框或所属会话";
                if (Dialogs() is not [var dialog] || GetWindowThreadProcessId(dialog, out var owner) == 0 ||
                    GetParent(dialog) != 0 ||
                    !IsWindowVisible(dialog) || !IsWindowEnabled(dialog) || GetLastActivePopup(dialog) != dialog)
                    return null;
                using var system = Process.GetProcessById((int)owner);
                if (!system.ProcessName.Equals("csrss", StringComparison.OrdinalIgnoreCase)) return null;
                var gameSession = self.SessionId;
                var childSession = child.SessionId;
                var dialogSession = system.SessionId;
                _reason = "原错误框控件不唯一或无法核对";
                var controls = new List<nint>();
                EnumChildWindows(dialog, (h, _) => { controls.Add(h); return controls.Count <= 3; }, 0);
                if (controls.Count != 3 || controls.Any(h => GetParent(h) != dialog ||
                    GetWindowThreadProcessId(h, out var pid) == 0 || pid != owner || !IsWindowVisible(h))) return null;
                var button = GetDlgItem(dialog, 2);
                var icon = GetDlgItem(dialog, 20);
                if (!controls.Remove(button) || !controls.Remove(icon) || ClassName(button) != "Button" ||
                    (GetWindowLongW(button, -16) & 15) > 1 || ClassName(icon) != "Static" ||
                    ClassName(controls[0]) != "Static" || GetDlgCtrlID(controls[0]) is not (-1 or 65535)) return null;
                _reason = "原按钮被遮挡或桌面已有输入";
                if (!OnTarget(dialog, button)) return null;
                _reason = "原错误框、进程或输入已变化";
                return new(client, new(child.Id, 0, created, image), parent,
                    gameSession, childSession, dialogSession, system.Id, dialog, controls[0], button,
                    Title(dialog), Text(controls[0]), Text(button), GetDlgCtrlID(button), input);
            }
            finally { foreach (var child in children) child.Dispose(); }
        }

        private static string ClassName(nint h)
        {
            var s = new StringBuilder(64);
            return GetClassName(h, s, s.Capacity) > 0 ? s.ToString() : "";
        }

        private static string Title(nint h)
        {
            var s = new StringBuilder(128);
            return GetWindowTextW(h, s, s.Capacity) > 0 ? s.ToString() : "";
        }

        private static List<nint> Dialogs()
        {
            var result = new List<nint>();
            if (!EnumWindows((h, _) =>
            {
                if (ClassName(h) == "#32770" && GetWindowThreadProcessId(h, out var pid) != 0 &&
                    pid != Environment.ProcessId && Title(h).StartsWith("CrashCapture.exe",
                        StringComparison.OrdinalIgnoreCase)) result.Add(h);
                return true;
            }, 0)) throw new InvalidOperationException();
            return result;
        }

        private static string Text(nint h)
        {
            var text = new StringBuilder(256);
            return ReadText(h, 0x000D /* WM_GETTEXT */, (nuint)text.Capacity, text, 2, 150, out var size) != 0 &&
                size < (nuint)text.Capacity - 1 && size == (nuint)text.Length ? text.ToString() : "";
        }

        private delegate bool Visitor(nint hwnd, nint data);
        [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visitor, nint data);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, Visitor visitor, nint data);
        [DllImport("user32.dll")] private static extern nint GetDlgItem(nint dialog, int id);
        [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint hwnd);
        [DllImport("user32.dll")] private static extern nint GetParent(nint hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetWindowTextW(nint hwnd, StringBuilder text, int count);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern nint SendMessageTimeoutW(nint hwnd, uint message, nuint wParam, nint lParam,
            uint flags, uint timeout, out nuint result);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern nint ReadText(nint hwnd, uint message, nuint wParam, StringBuilder text,
            uint flags, uint timeout, out nuint result);
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // Windows 11, console desktop only. Neither WM_CLOSE nor a hidden main window proves exit.
    internal sealed class ApTray(OfficialLauncherProfile profile, long generation, CancellationToken token,
        long deadline, Action<string>? report)
    {
        private const string Taskbar = "Shell_TrayWnd", Overflow = "TopLevelWindowForOverflowXamlIsland";
        private Window[]? _group;
        private Window? _new;
        private uint? _input;

        private void Check()
        {
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
            if (DesktopInputs.SoleRun() != generation || !WeGameRecovery.IsGameDesktop() ||
                !VisualKeysReleased(GetAsyncKeyState, true) || GetAsyncKeyState(27) < 0 || InputTick() != _input)
                throw ApRecovery.Changed();
        }

        // Hold a read-only handle from signature/digest verification through the actual action.
        private FileStream Pin()
        {
            var file = File.Open(profile.LauncherPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (SilverSigner(file) == null || !MatchesLauncherDigest(file.Name, profile.UiLauncherSha256))
                    throw ApRecovery.Changed();
                return file;
            }
            catch { file.Dispose(); throw; }
        }

        // GetProcessesByName includes games with restricted path queries. Do not ignore them.
        private static void NoClient()
        {
            var games = Process.GetProcessesByName("AzurPromilia");
            try
            {
                if (games.Length != 0) throw ApRecovery.Changed();
            }
            finally { foreach (var game in games) game.Dispose(); }
        }

        // The Electron group has multiple same-path processes. Exclude any unowned root,
        // new helper, update process or unrelated child before closing or opening anything.
        internal static bool OneGroup(Window host, Window[] group, Dictionary<int, int> parents)
        {
            if (!group.Any(p => p.Pid == host.Pid && p.Created == host.Created)) return false;
            var ids = group.Select(p => p.Pid).ToHashSet();
            if (parents.Any(p => ids.Contains(p.Value) && !ids.Contains(p.Key))) return false;
            foreach (var p in group)
            {
                if (!parents.ContainsKey(p.Pid) || p.Created < host.Created) return false;
                int id = p.Pid;
                for (int i = 0; i < ids.Count && id != host.Pid; i++)
                    if (!ids.Contains(id = parents.GetValueOrDefault(id))) return false;
                if (id != host.Pid) return false;
            }
            return !ids.Contains(parents[host.Pid]);
        }

        private Window[] Group()
        {
            NoClient();
            using var self = Process.GetCurrentProcess();
            var found = new List<Window>();
            var processes = Process.GetProcessesByName("launcher");
            try
            {
                foreach (var p in processes)
                {
                    if (p.SessionId != self.SessionId) continue;
                    var path = GameGpuPreferenceService.QueryImagePath(p.Id) ?? throw ApRecovery.Changed();
                    if (path.Equals(profile.LauncherPath, StringComparison.OrdinalIgnoreCase))
                        found.Add(new(p.Id, 0, p.StartTime.ToFileTimeUtc(), path));
                }
            }
            finally { foreach (var p in processes) p.Dispose(); }
            return found.OrderBy(p => p.Pid).ToArray();
        }

        private void SameGroup(Window host, nint visible)
        {
            var group = Group();
            if (!OneGroup(host, group, ProcessAncestry.SnapshotParentIds()) ||
                _group != null && !_group.SequenceEqual(group) ||
                !Visible(h => group.Any(p => IsPid(h, p.Pid))).SequenceEqual(visible == 0 ? [] : [visible]))
                throw ApRecovery.Changed();
            _group ??= group;
            Check();
        }

        internal bool Arm(Window host, Rect rect)
        {
            try
            {
                _input = InputTick();
                using var dpi = new PhysicalPixels();
                if (!dpi.Ready || !Hit(host.Handle, rect) || GetForegroundWindow() != host.Handle) return false;
                SameGroup(host, host.Handle);
                return IsOriginalOwner(host) && GetLastActivePopup(host.Handle) == host.Handle &&
                    GetForegroundWindow() == host.Handle && InputTick() == _input;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or COMException or
                IOException or UnauthorizedAccessException or ArgumentException) { return false; }
        }

        internal bool Stable(Window host, Rect rect)
        {
            Check();
            if (GetForegroundWindow() != host.Handle || !IsOriginalOwner(host) ||
                !host.Image.Equals(profile.LauncherPath, StringComparison.OrdinalIgnoreCase) ||
                !Usable(host.Handle) || GetLastActivePopup(host.Handle) != host.Handle) return false;
            var state = InspectControls(profile, host);
            if (state.Step != Step.Start || !state.ApIdleGroup || state.LauncherOwner != host || state.ApBounds != rect)
                return false;
            SameGroup(host, host.Handle);
            using var dpi = new PhysicalPixels();
            return dpi.Ready && Hit(host.Handle, rect) && GetForegroundWindow() == host.Handle;
        }

        internal bool Reopen(Window host, Rect rect)
        {
            try
            {
                using var dpi = new PhysicalPixels();
                using (Pin())
                {
                    if (!dpi.Ready || !Stable(host, rect) ||
                        !DesktopIdleForClick((uint)Environment.TickCount, _input!.Value)) return false;
                    report?.Invoke(Loc.Get("AP_Retiring"));
                    SameGroup(host, host.Handle);
                    if (!IsOriginalOwner(host) || GetForegroundWindow() != host.Handle ||
                        GetLastActivePopup(host.Handle) != host.Handle) return false;
                    CheckGameDay();
                    if (!PostMessageW(host.Handle, 0x0010 /* WM_CLOSE */, 0, 0)) return false;
                }
                Wait(() => !IsWindowVisible(host.Handle));
                bool AllGone() => _group!.All(OriginalProcessExited) && Group().Length == 0;
                if (!Retired(OriginalProcessExited(host), () => ExitMenu(host), AllGone, ms =>
                    { Pause(ms); NoClient(); Check(); })) return false;
                using var pinned = Pin();
                if (!AllGone() ||
                    deadline - Environment.TickCount64 < 30_000) return false;
                Check();
                CheckGameDay();
                // AP has no arbitrary arguments. Only the profile's signed launcher is allowed.
                using var root = Process.Start(new ProcessStartInfo(profile.LauncherPath)
                {
                    UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(profile.LauncherPath)!
                }) ?? throw ApRecovery.Changed();
                _new = new(root.Id, 0, root.StartTime.ToFileTimeUtc(), profile.LauncherPath);
                _group = null;
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or COMException or
                ElementNotAvailableException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false; // Result uncertain: the caller can only observe. Never repeat.
            }
        }

        internal static bool Retired(bool rootGone, Action exitMenu, Func<bool> allGone, Action<int> waitQuiet)
        {
            if (!rootGone) exitMenu();
            for (int i = 0; i < 30; i++)
            {
                waitQuiet(150);
                if (!allGone()) continue;
                waitQuiet(1000);
                return allGone();
            }
            return false;
        }

        internal bool NewRoot(Window host, Rect rect)
        {
            if (_new is not { } root || host.Pid != root.Pid || host.Created != root.Created ||
                !host.Image.Equals(root.Image, StringComparison.OrdinalIgnoreCase)) return false;
            using var pinned = Pin();
            return Stable(host, rect) && InputTick() == _input;
        }

        private void ExitMenu(Window host)
        {
            SameGroup(host, 0);
            GetWindowThreadProcessId(GetShellWindow(), out var shell);
            if (shell == 0 || !string.Equals(GameGpuPreferenceService.QueryImagePath((int)shell),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                StringComparison.OrdinalIgnoreCase)) throw ApRecovery.Changed();
            var bar = Visible(h => Class(h) == Taskbar).Single();
            if (!IsPid(bar, (int)shell) || Panels().Count > 0) throw ApRecovery.Changed();
            List<nint> Panels() => Visible(h => Class(h) == Overflow);
            var initial = GetForegroundWindow();
            var chevron = Buttons(bar, (int)shell).Where(b => b.Name is "显示隐藏的图标" or "显示隐藏图标").SingleOrDefault();
            if (chevron != null)
            {
                var element = chevron.Element;
                if (!element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke) ||
                    !Hit(bar, chevron.Bounds) || initial == 0 || GetForegroundWindow() != initial)
                    throw ApRecovery.Changed();
                SameGroup(host, 0);
                if (initial != GetForegroundWindow() || !Hit(bar, chevron.Bounds)) throw ApRecovery.Changed();
                CheckGameDay();
                ((InvokePattern)invoke).Invoke();
                Wait(() => Panels().Count == 1);
            }
            var panel = Panels().SingleOrDefault();
            if (panel != 0 && !IsPid(panel, (int)shell)) throw ApRecovery.Changed();
            var foreground = GetForegroundWindow();
            if (foreground == 0 || (panel != 0 ? foreground != panel && foreground != bar : foreground != initial))
                throw ApRecovery.Changed();

            SilverButton? Icon()
            {
                var icons = Buttons(bar, (int)shell);
                if (panel != 0) icons = icons.Concat(Buttons(panel, (int)shell));
                var icon = icons.Where(x => x.Name.Contains("蓝色星原")).SingleOrDefault();
                return icon != null && IconLabel(icon.Name) ? Button(icon) : null;
            }
            void VerifyIcon() => SameGroup(host, 0);
            Click(Icon, VerifyIcon, foreground, right: true);
            Wait(() => IsPid(GetForegroundWindow(), host.Pid));
            var menu = GetForegroundWindow();
            SilverButton? Exit()
            {
                var entries = Items(menu, host.Pid, ControlType.MenuItem).ToArray();
                if (!UniqueExit(entries.Select(x => x.Name))) return null;
                return Button(entries.Single(e => e.Name == "退出启动器"));
            }
            using (Pin()) Click(Exit, () => SameGroup(host, menu), menu, right: false);
        }

        internal static bool IconLabel(string name) =>
            name is "蓝色星原" or "蓝色星原启动器" or "蓝色星原：旅谣" or "蓝色星原：旅谣启动器";

        internal static bool UniqueExit(IEnumerable<string> labels)
        {
            var names = labels.ToArray();
            var opens = names.Where(n => n.Contains("打开")).ToArray();
            return opens.Length == 1 && opens[0] is "打开" or "打开主窗口" or "打开主界面" or "打开启动器" &&
                names.Count(n => n == "退出启动器") == 1;
        }

        private sealed record Item(Window Window, Rect Bounds, string Name, AutomationElement Element);
        private SilverButton Button(Item i) => new(profile, i.Window, (int)i.Bounds.Left, (int)i.Bounds.Top,
            (int)i.Bounds.Width, (int)i.Bounds.Height);
        private static IEnumerable<Item> Buttons(nint handle, int pid) => Items(handle, pid, ControlType.Button);

        private static IEnumerable<Item> Items(nint handle, int pid, ControlType kind)
        {
            if (!Usable(handle) || !IsPid(handle, pid)) throw ApRecovery.Changed();
            using var process = Process.GetProcessById(pid);
            var window = new Window(pid, handle, process.StartTime.ToFileTimeUtc(),
                GameGpuPreferenceService.QueryImagePath(pid) ?? throw ApRecovery.Changed());
            var root = AutomationElement.FromHandle(handle);
            if (root.Current.ProcessId != pid || root.Current.NativeWindowHandle != (int)handle)
                throw ApRecovery.Changed();
            foreach (AutomationElement element in root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, kind)))
            {
                var node = element.Current;
                if (node.IsOffscreen || !node.IsEnabled) continue;
                var name = node.Name.Trim();
                if (kind == ControlType.Button && !name.Contains("蓝色星原") && !name.Contains("显示隐藏")) continue;
                if (node.ProcessId != pid) throw ApRecovery.Changed();
                yield return new(window, node.BoundingRectangle, name, element);
            }
        }

        private void Click(Func<SilverButton?> read, Action verify, nint foreground, bool right)
        {
            var target = read() ?? throw ApRecovery.Changed();
            var bounds = new Rect(target.X, target.Y, target.Width, target.Height);
            void Verify()
            {
                verify();
                if (!IsOriginalOwner(target.Window) || GetForegroundWindow() != foreground ||
                    !Hit(target.Window.Handle, bounds)) throw ApRecovery.Changed();
                Check();
            }
            void Move(int x, int y)
            {
                Verify();
                var before = (uint)Environment.TickCount;
                CheckGameDay();
                if (!SetCursorPos(x, y)) throw ApRecovery.Changed();
                var now = InputTick();
                if (!IsMoveTick(_input!.Value, now, before, (uint)Environment.TickCount)) throw ApRecovery.Changed();
                _input = now;
            }
            uint down = 0;
            ClickVerifiedSilver(target, () => read() == target ? target : null, Pause, Move,
                () => GetCursorPos(out var p) ? (p.X, p.Y) : (-1, -1), () =>
                {
                    Verify();
                    if (!GetCursorPos(out var p) || (p.X, p.Y) != target.Center) throw ApRecovery.Changed();
                    down = (uint)Environment.TickCount;
                    CheckGameDay();
                    mouse_event(right ? 8u : 2u, 0, 0, 0, 0);
                }, () => mouse_event(right ? 16u : 4u, 0, 0, 0, 0), token, Loc.Get("AP_Retained"));
            var end = InputTick();
            if (!IsMoveTick(_input!.Value, end, down, (uint)Environment.TickCount)) throw ApRecovery.Changed();
            _input = end;
        }

        private void Pause(int ms)
        {
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
            if (token.WaitHandle.WaitOne(ms)) token.ThrowIfCancellationRequested();
        }

        private void Wait(Func<bool> ready)
        {
            for (var i = 0; i < 30; i++)
            {
                Pause(150);
                NoClient();
                Check();
                if (ready()) return;
            }
            throw ApRecovery.Changed();
        }

        private static bool Hit(nint hwnd, Rect rect)
        {
            if (rect.IsEmpty || rect.Width < 10 || rect.Height < 10) return false;
            foreach (int x in new[] { 1, 2, 3 })
            foreach (int y in new[] { 1, 2, 3 })
                if (GetAncestor(WindowFromPoint(new((int)(rect.X + x * rect.Width / 4),
                    (int)(rect.Y + y * rect.Height / 4))), 2) != hwnd) return false;
            return true;
        }

        private static bool IsPid(nint hwnd, int pid) =>
            GetWindowThreadProcessId(hwnd, out var owner) != 0 && owner == pid;
        private static bool Usable(nint hwnd) =>
            IsWindowVisible(hwnd) && IsWindowEnabled(hwnd) && !IsIconic(hwnd) && !IsHungAppWindow(hwnd);
        private static string Class(nint hwnd)
        {
            var buf = new StringBuilder(128);
            return GetClassName(hwnd, buf, buf.Capacity) > 0 ? buf.ToString() : "";
        }
        private static List<nint> Visible(Func<nint, bool> include)
        {
            List<nint> result = [];
            if (!EnumWindows((h, _) =>
            {
                if (IsWindowVisible(h) && include(h)) result.Add(h);
                return true;
            }, 0)) throw ApRecovery.Changed();
            return result;
        }

        private delegate bool Visitor(nint hwnd, nint unused);
        [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visitor, nint data);
        [DllImport("user32.dll")] private static extern nint GetShellWindow();
    }
}

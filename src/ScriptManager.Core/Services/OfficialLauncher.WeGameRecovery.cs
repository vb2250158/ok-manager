using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // Only armed by a completed, verified Start click. Attach-only, background and child
    // session runs never participate. A service window is not a valid foreground sample.
    internal sealed class WeGameRecovery(uint clickInput)
    {
        private Window? _client, _source;
        private bool _spent, _moved;

        internal static bool Enabled(OfficialLauncherProfile p, bool mainDesktop) =>
            mainDesktop && !p.HandoffForeground && p.WeGameVisual is { RecoverHiddenGameInput: true };

        internal static uint? Input()
        {
            var state = new InputInfo { Size = (uint)Marshal.SizeOf<InputInfo>() };
            return GetLastInputInfo(ref state) ? state.Tick : null;
        }

        internal Action<string>? Report { get; init; }

        internal static WeGameRecovery? Arm(Action<string>? report) =>
            Input() is { } input ? new(input) { Report = report } : null;

        // Accepted ShowWindowAsync calls only. The two subsequent foreground checks still decide readiness.
        private void ReportPosts(string posted, CancellationToken token)
        {
            if (token.IsCancellationRequested || Report == null) return;
            try { Report($"event=WG_Focus stage=afterStart source=hiddenGameInput posted={posted}"); }
            catch (Exception) { /* Diagnostics cannot replace the original launch outcome. */ }
        }

        internal static bool Released(Func<int, short> state)
        {
            for (var key = 1; key <= 254; key++)
                if (state(key) < 0) return false;
            return true;
        }

        internal void Observe(Observation current, OfficialLauncherProfile p, StartupOrigin origin,
            long? deadline, CancellationToken token)
        {
            bool Quiet() => !token.IsCancellationRequested && IsGameDesktop() &&
                Released(GetAsyncKeyState) && Input() == clickInput && deadline > Environment.TickCount64;
            Window? Read(Window client, bool minimized)
            {
                if (!Quiet() || !DesktopIdleForClick((uint)Environment.TickCount, clickInput)) return null;
                var fg = HiddenGameInput();
                if (fg == null) return null;
                // WaitForWeGameClient includes the direct WeGame parent, creation times,
                // session, Unity class, enabled state, complete hit grid and popup checks.
                if (minimized ? !IsIconic(client.Handle) || !SameGame(client) || !HasLaunchOrigin(origin, client)
                              : WaitForWeGameClient(p, origin).WeGameBackground != client) return null;
                return fg == HiddenGameInput() && Quiet() ? fg : null;
            }
            bool Show(Window client, int command)
            {
                // Recheck the owner at dispatch, after the potentially slow process and desktop reads.
                if (command != 4 && (_source == null || HiddenGameInput() != _source || !Quiet() ||
                    IsIconic(client.Handle) != (command == 9))) return false;
                if (!SameGame(client)) return false;
                if (command != 4 && (!Quiet() || !CanPost(command, GetForegroundWindow(), _source?.Handle, Input(),
                    deadline, Environment.TickCount64, token.IsCancellationRequested))) return false;
                if (command != 4) CheckGameDay();
                return ShowWindowAsync(client.Handle, command);
            }
            Consider(current, Read, Quiet, SameGame, Show, Thread.Sleep, token);
        }

        internal bool CanPost(int command, nint foreground, nint? expected, uint? input,
            long? deadline, long now, bool cancelled) =>
            command is 7 or 9 && foreground != 0 && foreground == expected && input == clickInput &&
            deadline - now > (command == 7 ? 750 : 0) && !cancelled;

        internal void Consider(Observation current, Func<Window, bool, Window?> read, Func<bool> quiet,
            Func<Window, bool> sameWindow, Func<Window, int, bool> show, Action<int> settle, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_spent)
            {
                if (_moved && current.Client is { } ready && (ready != _client || !quiet()))
                    throw new InvalidOperationException(Loc.Get("Handoff_ClientChanged"));
                return;
            }
            // A single Ready may still lose foreground before the second Ready. Pin its
            // identity without turning it into a background observation or spending the attempt.
            if (current.WeGameBackground is not { } client)
            {
                _client ??= current.Client;
                if (_source != null || _client != current.Client) _spent = true;
                return;
            }
            if (_client != null && _client != client) { _spent = true; return; }
            var source = read(client, false);
            if (_source == null)
            {
                if (source != null) (_client, _source) = (client, source);
                return;
            }

            // Two complete polls of the same hidden source and verified game, then
            // revalidate at the call site. Never re-arm after an intervening change.
            _spent = true;
            if (source != _source || read(client, false) != source || !quiet()) return;
            token.ThrowIfCancellationRequested();
            // SW_MINIMIZE can activate an unrelated window. Leave the existing foreground alone.
            if (!sameWindow(client)) return;
            token.ThrowIfCancellationRequested();
            CheckGameDay();
            if (!show(client, 7 /* SW_SHOWMINNOACTIVE */))
            {
                ReportPosts("none", token);
                return;
            }
            _moved = true;
            var restored = false;
            try
            {
                // Bounded settle also lets us unwind our own pending minimize on cancellation.
                settle(750);
                token.ThrowIfCancellationRequested();
                if (read(client, true) == source && quiet() && sameWindow(client) && !token.IsCancellationRequested)
                {
                    CheckGameDay();
                    restored = show(client, 9 /* SW_RESTORE */);
                }
            }
            finally
            {
                // A posted minimize can land after the settle interval. Queue a passive undo for
                // this original window even if the minimize is not yet observable.
                var unwound = !restored && sameWindow(client) && show(client, 4 /* SW_SHOWNOACTIVATE */);
                ReportPosts(restored ? "7,9" : unwound ? "7,4" : "7", token);
            }
            token.ThrowIfCancellationRequested();
            // Neither sample is promoted. WaitForClientAsync still requires two fresh foreground polls.
        }

        private static bool SameGame(Window client)
        {
            var h = client.Handle;
            var kind = new StringBuilder(64);
            return IsWindowVisible(h) && IsWindowEnabled(h) && GetLastActivePopup(h) == h &&
                GetAncestor(h, 3) == h && GetClassName(h, kind, kind.Capacity) > 0 &&
                kind.ToString() == "UnityWndClass" && IsOriginalOwner(client);
        }

        internal static bool IsGameInput(string kind, string? path, bool visible, bool ownSession) =>
            !visible && ownSession && kind == "GameInputServiceWindow" &&
            string.Equals(path, Path.Combine(Environment.SystemDirectory, "GameInputSvc.exe"), StringComparison.OrdinalIgnoreCase);

        private static Window? HiddenGameInput()
        {
            var h = GetForegroundWindow();
            var kind = new StringBuilder(64);
            if (h == 0 || GetClassName(h, kind, kind.Capacity) <= 0 ||
                GetWindowThreadProcessId(h, out var pid) == 0 || pid == 0) return null;
            try
            {
                using var owner = Process.GetProcessById((int)pid);
                using var self = Process.GetCurrentProcess();
                var path = GameGpuPreferenceService.QueryImagePath(owner.Id);
                if (!IsGameInput(kind.ToString(), path, IsWindowVisible(h), owner.SessionId == self.SessionId)) return null;
                var source = new Window(owner.Id, h, owner.StartTime.ToFileTimeUtc(), path!);
                return IsOriginalOwner(source) && GetForegroundWindow() == h && !IsWindowVisible(h) ? source : null;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
        }

        internal static bool IsGameDesktop()
        {
            using var self = Process.GetCurrentProcess();
            if (WTSGetActiveConsoleSessionId() != self.SessionId) return false;
            var desktop = OpenInputDesktop(0, false, 1 /* DESKTOP_READOBJECTS */);
            if (desktop == 0) return false;
            try
            {
                var name = new char[128];
                return GetUserObjectInformationW(desktop, 2, name, (uint)name.Length * 2, out _) &&
                    new string(name).TrimEnd('\0').Equals("Default", StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseDesktop(desktop); }
        }

        [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
        [DllImport("user32.dll")] private static extern nint OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool GetUserObjectInformationW(nint handle, int index, [Out] char[] buffer, uint size, out uint needed);
    }
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Automation;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // Only the main desktop enters here. The original AP state machine still
    // owns update/start, cancellation, late-client detection and close leases.
    internal sealed class ApEntry(OfficialLauncherProfile bound, DesktopHandoff? handoff,
        CancellationToken token, long deadline, Action<string>? report)
    {
        private readonly long? _generation = DesktopInputs.SoleRun();
        private bool _opened, _updating;
        private ApInstallation? _replacement;
        private string? _digest;
        private readonly ApFocus _focus = new();

        private OfficialLauncherProfile? _effective;
        internal OfficialLauncherProfile Profile => _effective ?? bound;

        private void Check()
        {
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
            handoff?.RequestedDay?.Check();
        }

        internal Observation Inspect()
        {
            Check();
            Observation state;
            try { state = InspectWithToken(Profile, token, deadline); }
            catch (FileNotFoundException) when (!_opened && !_updating && _replacement == null &&
                ApInstallation.Eligible(bound) && !File.Exists(bound.LauncherPath))
            {
                // Client discovery in InspectWithToken runs first. Never redirect
                // an in-flight update or an old launcher that has not exited.
                FindWindow(bound.LauncherPath, null, out var alive);
                if (alive) throw ApInstallation.Invalid("AP_Conflict");
                Check();
                try
                {
                    _replacement = ApInstallation.Resolve(bound.LauncherPath, token);
                    using var file = _replacement.Pin(null);
                    _digest = ApInstallation.Digest(file);
                }
                catch (Exception ex) when (VerificationFailed(ex))
                {
                    throw ApInstallation.Invalid("AP_Signature");
                }
                Check();
                _effective = bound with { LauncherPath = _replacement.Image };
                report?.Invoke(Loc.Format("AP_ResolvedFmt", _replacement.Version));
                state = InspectWithToken(Profile, token, deadline);
            }
            if (!_updating) state = _focus.Observe(state, Sample, Activate);
            if (state.Invoke is not { } invoke) return state;
            if (state.Step == Step.Update) _updating = true;
            if (state.Step == Step.Launch) _opened = true;
            if (_replacement == null || state.Step == Step.Select) return state;
            return state with { Invoke = () =>
            {
                using var image = Confirm();
                var host = FindWindow(Profile.LauncherPath, null, out var running);
                if ((state.Step == Step.Launch ? running : host == null || host != state.LauncherOwner) ||
                    FindBoundClient(Profile, out var client) != null || client)
                    throw ApInstallation.Invalid("AP_Conflict");
                Check();
                invoke();
            } };
        }

        private FileStream Confirm()
        {
            Check();
            try
            {
                if (_replacement != null)
                {
                    FindWindow(bound.LauncherPath, null, out var alive);
                    if (alive || !ApInstallation.Resolve(bound.LauncherPath, token).Image.Equals(
                        _replacement.Image, StringComparison.OrdinalIgnoreCase))
                        throw ApInstallation.Invalid("AP_Conflict");
                }
                var target = _replacement ?? ApInstallation.Shape(Profile.LauncherPath)
                    ?? throw ApInstallation.Invalid("AP_Signature");
                return target.Pin(_digest ?? Profile.UiLauncherSha256);
            }
            catch (Exception ex) when (VerificationFailed(ex))
            {
                throw ApInstallation.Invalid("AP_Signature");
            }
        }

        private static bool VerificationFailed(Exception ex) => ex is IOException or UnauthorizedAccessException
            or CryptographicException or Win32Exception or ArgumentException or System.Security.SecurityException;

        private ApFocus.Frame? Sample(Window host)
        {
            if (_generation is not { } generation || handoff?.ManagerWindow is not { } manager ||
                DesktopInputs.SoleRun() != generation || !WeGameRecovery.IsGameDesktop()) return null;
            var source = GetForegroundWindow();
            var shell = GetShellWindow();
            if (source != shell && (GetWindowThreadProcessId(source, out var owner) == 0 ||
                owner != Environment.ProcessId || source != manager())) return null;
            var input = new InputInfo { Size = (uint)Marshal.SizeOf<InputInfo>() };
            if (!GetLastInputInfo(ref input) || !ApFocus.Allowed(source, manager(), shell, host.Handle,
                IdleMilliseconds((uint)Environment.TickCount, input.Tick)) || !Clear(source) ||
                !Clear(host.Handle) || !IsOriginalOwner(host) || !VisualKeysReleased(GetAsyncKeyState, true) ||
                GetAsyncKeyState(27) < 0 || GetForegroundWindow() != source) return null;
            return new(host, source, input.Tick);
        }

        private void Activate(ApFocus.Frame sample)
        {
            var host = sample.Host;
            if (Sample(host) != sample) return;
            try
            {
                using var image = Confirm();
                if (FindWindow(Profile.LauncherPath, null, out _) != host ||
                    !InspectControls(Profile, host).BlankApShell ||
                    FindBoundClient(Profile, out var running) != null || running || Sample(host) != sample) return;
                Check();
                SetForegroundWindow(host.Handle);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException ||
                _replacement == null && ex is InvalidOperationException)
            {
                // Optional activation cannot invalidate an existing launcher binding.
                return;
            }
            // A foreground request is never a game-start receipt. The next
            // poll must rediscover a usable control via the normal UIA route.
        }

        private static bool Clear(nint hwnd) => IsWindowVisible(hwnd) && IsWindowEnabled(hwnd) &&
            !IsIconic(hwnd) && !IsHungAppWindow(hwnd) && GetLastActivePopup(hwnd) == hwnd &&
            GetAncestor(hwnd, 3) == hwnd;
        [DllImport("user32.dll")] private static extern nint GetShellWindow();
    }

    internal sealed class ApFocus
    {
        internal sealed record Frame(Window Host, nint Source, uint LastInput);
        private Frame? _previous;
        private bool _sent;

        internal static bool Allowed(nint source, nint manager, nint shell, nint target, uint idle) =>
            source != 0 && target != 0 && source != target && (source == manager || source == shell) && idle >= 4200;

        internal static bool Empty(int owner, int pid, int kind, string text, bool password, bool invoke) =>
            owner == pid && !password && !invoke && string.IsNullOrWhiteSpace(text) &&
            (kind == ControlType.Pane.Id || kind == ControlType.Group.Id || kind == ControlType.Custom.Id ||
                kind == ControlType.Document.Id);

        internal Observation Observe(Observation current, Func<Window, Frame?> sample, Action<Frame> activate)
        {
            if (_sent) return current;
            var before = _previous;
            _previous = current is { Step: Step.Wait, BlankApShell: true, ClientRunning: false,
                Client: null, LauncherOwner: { } host } ? sample(host) : null;
            if (_previous is not { } frame || before != frame) return current;
            _sent = true;
            return new(Step.Select, () => activate(frame), Reason: Loc.Get("AP_Shell"));
        }
    }
}

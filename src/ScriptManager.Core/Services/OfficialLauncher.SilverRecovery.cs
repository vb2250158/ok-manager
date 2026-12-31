using System.Diagnostics;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // Non-actionable Qt text. Never turn a waiting label into a start target.
    internal sealed record SilverWaitFrame(Window Owner, System.Windows.Rect Bounds, int Nodes);

    // This applies only to an old, already visible launcher on entry. A fresh launch, update,
    // active client or changed owner cannot be mistaken for a stale session later in the run.
    internal sealed class SilverRecovery(long started, Func<SilverWaitFrame, uint?> sample,
        Func<SilverWaitFrame, uint, bool> close, Func<Window, bool> exited,
        Func<SilverWaitFrame, uint, bool> reopen, Func<Window, bool> owned, Action<string>? report)
    {
        private SilverWaitFrame? _frame;
        private long _since, _last;
        private uint _input;
        private bool _disabled, _closing, _gone, _opened;

        internal static bool Enabled(string id, OfficialLauncherProfile profile, bool mainDesktop) =>
            mainDesktop && id.Equals("ok-spa", StringComparison.OrdinalIgnoreCase) &&
            profile.RecoverWaitingSilverLauncher && IsDigest(profile.UiLauncherSha256) &&
            profile.UiLauncherPath is { } path &&
            Path.GetFileName(path).Equals("SilverPalaceLauncherCN.exe", StringComparison.OrdinalIgnoreCase);

        internal Observation Observe(Observation state, long now)
        {
            if (_disabled) return state;
            if (_opened)
            {
                if (state.Step is Step.Start or Step.Update &&
                    ((state.Silver?.Window ?? state.LauncherOwner) is not { } host || !owned(host))) throw Changed();
                return state;
            }
            if (_closing)
            {
                var old = _frame!;
                if (state.Client != null || state.ClientRunning) throw Changed();
                if (!exited(old.Owner)) return Closing();
                // A successor, including a newly hidden tray process, is not our second launcher.
                if (state.Step != Step.Launch || state.Invoke is not { } open) throw Changed();
                if (!_gone) { _gone = true; return Closing(); }
                return state with { Invoke = () =>
                {
                    if (!reopen(old, _input)) throw Changed();
                    open();
                    _opened = true;
                    report?.Invoke(Loc.Get("SP_Reopened"));
                }};
            }

            if (state.WaitingFrame is not { } frame || state.SilverWait != SilverStage.Waiting ||
                state.Step != Step.Wait || state.Invoke != null || state.Silver != null ||
                state.ClientRunning || state.Client != null || frame.Owner.Created <= 0 || frame.Owner.Created >= started)
            {
                _disabled = true;
                return state;
            }
            if (_frame != null && _frame != frame)
            {
                _disabled = true;
                report?.Invoke(Loc.Get("SP_Changed"));
                return state;
            }
            var input = sample(frame);
            if (input == null || _frame != null && input.Value != _input)
            {
                _disabled = true;
                report?.Invoke(Loc.Get("SP_Retained"));
                return state;
            }
            if (_frame == null || now - _last > 6_000)
            {
                _frame = frame;
                _input = input.Value;
                _since = now;
            }
            _last = now;
            if (now - _since < 30_000) return state;

            // Never retry a close with an uncertain result. A hidden window still has a live PID.
            _closing = close(frame, _input);
            _disabled = !_closing;
            report?.Invoke(Loc.Get(_closing ? "SP_Retiring" : "SP_Retained"));
            return _closing ? Closing() : state;
        }

        private static Observation Closing() =>
            new(Step.Wait, Reason: Loc.Get("SP_Closing")) { SilverWait = SilverStage.Closing };
        private static InvalidOperationException Changed() => new(Loc.Get("SP_Changed"));

        internal static SilverRecovery? Create(OfficialLauncherProfile profile, Process root, long? deadline,
            CancellationToken token, Action<string>? report)
        {
            if (DesktopInputs.SoleRun() is not { } generation) return null;

            bool Quiet(uint input) => DesktopInputs.SoleRun() == generation &&
                GetForegroundWindow() != 0 && VisualKeysReleased(GetAsyncKeyState, true) && InputTick() == input;

            uint? Sample(SilverWaitFrame frame)
            {
                var host = frame.Owner;
                var input = InputTick();
                return host.Image.Equals(profile.UiLauncherPath, StringComparison.OrdinalIgnoreCase) &&
                       IsOriginalOwner(host) && IsWindowVisible(host.Handle) && !IsIconic(host.Handle) &&
                       IsWindowEnabled(host.Handle) && !IsHungAppWindow(host.Handle) &&
                       GetLastActivePopup(host.Handle) == host.Handle &&
                       !new SilverSession(profile, host).OtherActivity() && Quiet(input) ? input : null;
            }

            bool Verified(Window host) => MatchesLauncherDigest(host.Image, profile.UiLauncherSha256) &&
                SameSilverSigner(profile.LauncherPath, host.Image);

            bool Close(SilverWaitFrame frame, uint input)
            {
                var host = frame.Owner;
                if (!DesktopIdleForClick(unchecked((uint)Environment.TickCount), input) ||
                    !Verified(host) || InspectControls(profile, host, releaseOnly: true).WaitingFrame != frame ||
                    Sample(frame) != input) return false;
                CheckLaunchDeadline(token, deadline, Environment.TickCount64);
                if (!PostMessageW(host.Handle, 0x0010 /* WM_CLOSE */, 0, 0)) return false;
                Volatile.Write(ref _silverExit, new(host, Environment.TickCount64));
                return true;
            }

            bool Reopen(SilverWaitFrame frame, uint input)
            {
                var safe = Verified(frame.Owner) && OriginalProcessExited(frame.Owner) &&
                    !new SilverSession(profile, frame.Owner).OtherActivity(exited: true) && Quiet(input);
                CheckLaunchDeadline(token, deadline, Environment.TickCount64);
                return safe;
            }

            return new(DateTime.UtcNow.ToFileTimeUtc(), Sample, Close, OriginalProcessExited, Reopen,
                host => DesktopInputs.SoleRun() == generation &&
                    SilverSession.Capture(root, profile, host) is { } session && !session.OtherActivity(), report);
        }
    }
}

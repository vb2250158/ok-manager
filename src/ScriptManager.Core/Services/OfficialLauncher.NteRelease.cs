using System.Diagnostics;
using System.Runtime.InteropServices;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // Provenance is independent of permission to close. Child sessions and reused or
    // updated clients keep the ordinary attach-only path without either capability.
    internal static bool CanBindNte(OfficialLauncherProfile profile, bool mainDesktop,
        bool startedHere, NteProgress? progress, StartupOrigin? origin, Window client) =>
        mainDesktop && startedHere && progress is { CleanStart: true, UpdateSent: false } &&
        origin is { Requested: > 0, Host.Created: > 0 } && RequiresNtePair(profile) &&
        IsNteHost(profile, origin.Host) && origin.Host.Created <= origin.Requested &&
        origin.Requested < client.Created && client.Pid != origin.Host.Pid &&
        client.Image.Equals(Path.GetFullPath(profile.ClientPath), StringComparison.OrdinalIgnoreCase);

    internal sealed record NteClaim(string Account, string ReportPath)
    {
        internal const string TaskName = "DailyRoutineTask";

        internal bool Matches(ScriptRunResult run, RunHistoryItem row, DateTimeOffset now) =>
            run.AssistantStartedAt is { } started && row.AssistantStartedAt == started &&
            row.TaskName == TaskName && row.AccountKey == Account &&
            row.TargetKey == QueueAttempt.KeyFor(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop)) &&
            run.ReportPath == ReportPath && row.ReportPath == ReportPath &&
            row.EndedAt <= now && row.ResetHour is >= 0 and <= 23 &&
            DailyResetSchedule.GetLogicalDate(now, row.ResetHour.Value) == row.GameDay &&
            RunHistoryEvidence.GetClaimStatus(row) == RunClaimStatus.Verified;
    }

    internal sealed class NteRelease(OfficialLauncherProfile profile, StartupOrigin origin, Window client, long generation)
    {
        internal bool CanRelease { get; } = profile.CloseStartedClient && profile.CloseVerifiedNteClient;
        internal const string Launched = "OK_MANAGER_NTE_LAUNCHED_BY_MANAGER";
        internal const string Switch = "OK_MANAGER_NTE_RELEASE";
        private const string Returned = "OK_MANAGER_WORKER_RETURNED ok-nte";
        private bool _returned, _invalid;
        private ReleaseProof? _final;
        private NteCrashDialog? _crash;
        internal NteCrashDialog? CrashRecovery(NteClaim? claim) =>
            CanRelease && claim != null ? _crash ??= new(origin, client, generation) : null;

        internal static void Clear(ProcessStartInfo helper)
        {
            helper.Environment.Remove(Launched);
            helper.Environment.Remove(Switch);
        }

        internal static string? ResolveAccount(AppPaths paths, DailyAttemptScope? scope)
        {
            if (scope is not { ScriptId: "ok-nte", TaskName: NteClaim.TaskName, AccountKey: not null } ||
                scope.TargetKey != QueueAttempt.KeyFor(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop))) return null;
            var account = DailyClaimVerifier.ResolveDailyDesktopAccount(paths, scope.ScriptId, NteClaim.TaskName, null);
            return account == scope.AccountKey ? account : null;
        }

        // Resolve this again at Process.Start, after any foreground handoff. Losing the
        // optional observation must not stop a normal attachment to an existing world.
        internal NteClaim? Arm(AppPaths paths, DailyAttemptScope? scope, ProcessStartInfo helper, RunCapture? capture)
        {
            try
            {
                return Bind(helper, capture, ResolveAccount(paths, scope), () => WeGameRecovery.IsGameDesktop() &&
                    FindWindow(client.Image, null, out _) == client && HasLaunchOrigin(origin, client) &&
                    DesktopInputs.SoleRun() == generation);
            }
            catch (Exception)
            {
                Clear(helper);
                return null;
            }
        }

        internal NteClaim? Bind(ProcessStartInfo helper, RunCapture? capture, string? account, Func<bool> stillOwned)
        {
            Clear(helper);
            if (string.IsNullOrEmpty(account) ||
                !helper.Environment.TryGetValue("OK_MANAGER_SCRIPT_ID", out var id) || id != "ok-nte" ||
                !CaptureWindowIdentity.FromHelper(helper).Matches(client.Pid, client.Handle, client.Created, client.Image) ||
                !stillOwned()) return null;
            helper.Environment[Launched] = "1";
            if (!CanRelease || capture?.GameWindow is not { IsEmpty: false } || capture.OnFrame == null ||
                !Path.IsPathFullyQualified(capture.FramesDirectory)) return null;
            var report = Path.Combine(Path.GetDirectoryName(capture.FramesDirectory)!, "report.html");
            helper.Environment[Switch] = "1";
            return new(account, report);
        }

        // Only nonblank lines from this process's stdout reach here. An early or repeated
        // marker, extra output after the terminal pair or an ordinary idle hint is insufficient.
        internal void Observe(string line, ReleaseProof? proof)
        {
            if (_final != null || _returned != (proof != null) || line == "OK_MANAGER_CLIENT_IDLE" ||
                line.StartsWith("OK_MANAGER_RELEASE_IDLE_V1", StringComparison.Ordinal) && proof == null ||
                line.StartsWith("OK_MANAGER_WORKER_RETURNED", StringComparison.Ordinal) && line != Returned)
                _invalid = true;
            if (line == Returned) _returned = true;
            _final = proof;
        }

        internal ReleaseProof? Accept(ReleaseProof? proof, int exitCode, bool drained, bool recordingStopped, IProcessJob? job)
        {
            if (!CanRelease || _invalid || !_returned || proof == null || !ReferenceEquals(proof, _final) ||
                exitCode != 0 || !drained || !recordingStopped || job == null) return null;

            // An empty PID list can also mean the job enumeration failed. Check accounting
            // independently while the runner still owns the job. Uncertainty only cancels cleanup.
            try { return job.ActiveProcessCount == 0 ? proof : null; }
            catch (Exception) { return null; }
        }

        // On this game Windows can flag a responsive foreground window as hung.
        // Probe only the bound client, outside the input lock. Send checks ownership,
        // foreground, input and proof age again immediately before posting WM_CLOSE.
        [DllImport("user32.dll")]
        private static extern nint SendMessageTimeoutW(nint hwnd, uint message, nuint wParam, nint lParam,
            uint flags, uint timeout, out nuint result);

        internal bool Post(Window expected, Func<bool> send) =>
            CanRelease && expected == client && HasLaunchOrigin(origin, client) && WeGameRecovery.IsGameDesktop() &&
            GetWindowThreadProcessId(client.Handle, out var owner) != 0 && owner == client.Pid &&
            SendMessageTimeoutW(client.Handle, 0 /* WM_NULL */, 0, 0, 0x21 /* BLOCK | ERRORONEXIT */, 250, out _) != 0 &&
            DesktopInputs.PostIfIdle(generation, () => GetAncestor(client.Handle, 3) == client.Handle &&
                VisualKeysReleased(GetAsyncKeyState, true) && GetAsyncKeyState(27) >= 0 && send());
    }
}

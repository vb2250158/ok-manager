using System.Diagnostics;
using System.Globalization;
using System.Text;
using ScriptManager.Core.Localization;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    private const string ResourceMode = "--ok-manager-nk-resource-v2";
    private const string WeGameId = "custom-ok-nikke-cn";
    private static InvalidOperationException ResourceStopped() => new(Loc.Get("WG_ResourceStop"));

    internal enum ResourceStage { Owner, Verify, Child, Permit, Receipt, Recheck, Handoff, Reentry }

    // Failure-only diagnostics. No child output, OCR text, exceptions, handles or IDs.
    // Exit codes are observations, never substitutes for a valid resource reply.
    internal sealed class ResourceTrace(Action<string>? report, CancellationToken token, bool observeOnly) : IDisposable
    {
        private readonly long _start = Environment.TickCount64;
        private ResourceStage _stage = ResourceStage.Owner;
        private int? _exit;
        private bool _done;

        internal void At(ResourceStage stage)
        {
            _stage = stage;
            if (stage == ResourceStage.Child) _exit = null;
        }

        internal void Exited(int code) => _exit = code;
        internal void Complete() => _done = true;
        public void Dispose()
        {
            if (_done || report == null) return;
            _done = true;
            var reason = token.IsCancellationRequested ? "Cancelled" :
                observeOnly && _stage is ResourceStage.Permit or ResourceStage.Receipt
                ? _exit switch
                {
                    90 => "PermitRejected",
                    91 => "ContextRejected",
                    92 => "FirstFrameRejected",
                    93 => "LobbyRecheckRejected",
                    94 => "ReadyStoreRejected",
                    95 => "ReplyRejected",
                    _ => "Unconfirmed"
                }
                : "Unconfirmed";
            try
            {
                var exit = _exit?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
                report(FormattableString.Invariant(
                    $"event=WG_Resource stage={_stage} reason={reason} elapsedMs={Environment.TickCount64 - _start} exit={exit}"));
            }
            catch (Exception) { } // A diagnostic sink must not replace the original failure.
        }
    }

    // This is the existing attach-only entry. Never pass a probe switch to
    // a legacy helper or discover a different executable from the page.
    internal static FileStream? OpenWeGameProbe(ProcessStartInfo helper)
    {
        const string prefix = "-I -B -X utf8 -u \"";
        if (helper.UseShellExecute || !Path.IsPathFullyQualified(helper.FileName) ||
            !Path.GetFileName(helper.FileName).Equals("python.exe", StringComparison.OrdinalIgnoreCase) ||
            helper.ArgumentList.Count != 0 || !helper.Arguments.StartsWith(prefix, StringComparison.Ordinal) ||
            !helper.Arguments.EndsWith('"') || helper.Arguments.Length <= prefix.Length + 1) return null;
        var path = helper.Arguments[prefix.Length..^1];
        if (path.Contains('"') || !Path.IsPathFullyQualified(path) ||
            !Path.GetFullPath(path).EndsWith(@"\custom\attach-only\custom-ok-nikke-cn.py", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(path)) return null;
        var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            const string prefixMarker = "# OK_MANAGER_NK_RESOURCE_PROBE_";
            const string marker = prefixMarker + "V2";
            Span<byte> header = stackalloc byte[marker.Length + 2];
            var read = file.ReadAtLeast(header, header.Length, false);
            if (header[..read].StartsWith(Encoding.ASCII.GetBytes(prefixMarker)))
            {
                if (read <= marker.Length || !header[..marker.Length].SequenceEqual(Encoding.ASCII.GetBytes(marker)) ||
                    !(header[^2] == 10 || header[^2] == 13 && read == header.Length && header[^1] == 10))
                    throw ResourceStopped();
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
                    File.GetAttributes(Path.GetDirectoryName(path)!).HasFlag(FileAttributes.ReparsePoint))
                    throw ResourceStopped();
                return file;
            }
        }
        catch { file.Dispose(); throw; }
        file.Dispose();
        return null;
    }

    // Only this probe's stdout can describe the pre-daily phase. A progress
    // heartbeat without a larger observed counter never extends the watchdog.
    internal sealed class ResourceReply(string tag, Window client, bool reentry)
    {
        private readonly string _id = FormattableString.Invariant($"{tag} {client.Pid} {client.Created}");
        private int _phase, _current, _total;
        private int? _exit;
        private bool _invalid;
        internal bool Consume(string line, Action advanced)
        {
            if (_invalid || _exit != null) { _invalid = true; return false; }
            _invalid = true;
            if (line == "OK_MANAGER_NK_READY " + _id) _exit = 0;
            else if (!reentry && line == "OK_MANAGER_NK_RESTART_REQUIRED " + _id) _exit = 73;
            else
            {
                var prefix = "OK_MANAGER_NK_PROGRESS " + _id + " ";
                if (reentry || !line.StartsWith(prefix, StringComparison.Ordinal) ||
                    line[prefix.Length..].Split(' ') is not [var kind, var done, var size] ||
                    !int.TryParse(done, NumberStyles.None, CultureInfo.InvariantCulture, out var current) ||
                    !int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var total) ||
                    current <= 0 || current > total) return false;
                var phase = kind switch { "download" => 1, "unpack" => 2, _ => 0 };
                if (phase == 0 || phase < _phase ||
                    phase == _phase && (_total != total || current <= _current)) return false;
                (_phase, _current, _total) = (phase, current, total);
                advanced();
            }
            _invalid = false;
            return true;
        }

        internal bool RestartRequired(ProcessResult result)
        {
            if (_invalid || _exit == null || _exit != result.ExitCode ||
                result.StdErr.Length != 0 || result.StdOut.Length != 0) throw ResourceStopped();
            return _exit == 73;
        }
    }

    internal static Dictionary<string, string> ResourceEnvironment(Window owner, Window client, Window? previous,
        string tag, ulong deadline, long day, bool observeOnly = false)
    {
        static string Number(long n) => n.ToString(CultureInfo.InvariantCulture);
        var values = ClientEnvironment(WeGameId, client);
        values["OK_MANAGER_LAUNCHER_PID"] = Number(owner.Pid);
        values["OK_MANAGER_LAUNCHER_CREATED"] = Number(owner.Created);
        values["OK_MANAGER_LAUNCHER_IMAGE"] = owner.Image;
        values["OK_MANAGER_PROBE_OWNER"] = Number(Environment.ProcessId);
        values["OK_MANAGER_STARTUP_UPDATE_TAG"] = tag;
        values["OK_MANAGER_STARTUP_DEADLINE_MS"] = deadline.ToString(CultureInfo.InvariantCulture);
        if (observeOnly && previous != null) throw ResourceStopped();
        values["OK_MANAGER_NK_OBSERVE_ONLY"] = observeOnly ? "1" : "0";
        values["OK_MANAGER_NK_PREPARE_DAY"] = Number(day);
        values["OK_MANAGER_NK_REENTRY"] = previous == null ? "0" : "1";
        if (previous != null)
        {
            values["OK_MANAGER_NK_PREVIOUS_PID"] = Number(previous.Pid);
            values["OK_MANAGER_NK_PREVIOUS_CREATED"] = Number(previous.Created);
        }
        return values;
    }

    internal static int ResourceGuardMilliseconds(ulong now, ulong last, ulong deadline) =>
        now < last || now >= deadline || now - last >= 150000 ? 0 :
        (int)Math.Min(deadline - now, 150000UL - (now - last));

    internal static async Task<bool> RunResourceProbeAsync(ProcessStartInfo helper, string script, Window owner,
        Window client, Window? previous, string tag, ulong deadline, CancellationToken token, long day,
        ResourceInputs? gate = null, bool observeOnly = false, ResourceTrace? trace = null)
    {
        token.ThrowIfCancellationRequested();
        if (day != ResourceDay(DateTimeOffset.UtcNow)) throw ResourceStopped();
        var env = ResourceEnvironment(owner, client, previous, tag, deadline, day, observeOnly);
        if (observeOnly && trace != null) env["OK_MANAGER_NK_FAILURE_STAGE"] = "1";
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(token);
        var reply = new ResourceReply(tag, client, previous != null || observeOnly);
        int invalid = 0;
        var last = GetTickCount64();
        void Invalid()
        {
            Interlocked.Exchange(ref invalid, 1);
            try { _ = guard.CancelAsync(); }
            catch (ObjectDisposedException) { } // A late stream event after cancellation cannot arm an action.
        }
        void Arm()
        {
            last = GetTickCount64();
            var left = ResourceGuardMilliseconds(last, last, deadline);
            if (left == 0) { Invalid(); return; }
            try { guard.CancelAfter(left); }
            catch (ObjectDisposedException) { Invalid(); }
        }
        bool Receive(string line)
        {
            var now = GetTickCount64();
            if (guard.IsCancellationRequested || ResourceGuardMilliseconds(now, last, deadline) == 0 ||
                !reply.Consume(line, Arm)) Invalid();
            return true;
        }
        if (last >= deadline || !Guid.TryParseExact(tag, "N", out var nonce) ||
            nonce == Guid.Empty || tag != nonce.ToString("N")) throw ResourceStopped();
        Arm();
        guard.Token.ThrowIfCancellationRequested();
        try
        {
            var result = await ProcessRunner.RunFilteredAsync(helper.FileName,
                ["-I", "-B", "-X", "utf8", "-u", script, ResourceMode], helper.WorkingDirectory,
                Receive, _ => Invalid(), env, guard.Token,
                inputProbe: new ResourceChild(gate ?? DesktopInputs, tag, previous != null, trace)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref invalid) != 0 || guard.IsCancellationRequested ||
                ResourceGuardMilliseconds(GetTickCount64(), last, deadline) == 0) throw ResourceStopped();
            if (day != ResourceDay(DateTimeOffset.UtcNow)) throw ResourceStopped();
            return reply.RestartRequired(result);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw ResourceStopped(); }
    }

    // A matching executable that has no window is still in flight. Never
    // discard a failed inspection as proof that the desktop is empty.
    private static Window? ResourceClient(OfficialLauncherProfile profile, out bool running)
    {
        using var self = Process.GetCurrentProcess();
        var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(profile.ClientPath));
        int? match = null;
        try
        {
            foreach (var p in processes)
            {
                if (p.SessionId != self.SessionId) continue;
                if (match != null || !string.Equals(GameGpuPreferenceService.QueryImagePath(p.Id),
                    profile.ClientPath, StringComparison.OrdinalIgnoreCase)) throw ResourceStopped();
                match = p.Id;
            }
        }
        finally { foreach (var p in processes) p.Dispose(); }
        var window = FindBoundClient(profile, out running);
        if (running != match.HasValue || window != null && window.Pid != match) throw ResourceStopped();
        return window;
    }

    internal static bool Replacement(Window old, Window candidate, long exited) =>
        old.Pid != candidate.Pid && old.Handle != candidate.Handle && candidate.Handle > 0 &&
        candidate.Pid > 0 && exited >= old.Created && candidate.Created > exited &&
        candidate.Image.Equals(old.Image, StringComparison.OrdinalIgnoreCase);

    // A replacement CEF browser is expected. Pin it independently, but never
    // replace the original WeGame parent. One observed client disarms Start.
    internal sealed class WeGameReentry(long began)
    {
        private Window? _browser;
        private int _clear;
        private bool _appeared, _sent;

        internal bool Pin(Window browser) => (_browser ??= browser) == browser;

        internal Observation Inspect(bool running, long now, Func<Observation> inspect, Func<bool> clear,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            _appeared |= running;
            if (_appeared && !running) throw ResourceStopped();
            if (!running && (++_clear < 2 || now - began < 5000))
                return new(Step.Wait, Reason: Loc.Get("WG_ResourceRestart"));
            var step = inspect();
            if (step.Step == Step.Ready && running || step.Step == Step.Wait) return step;
            if (step.Step != Step.Start || _appeared || _sent || step.Invoke == null || _browser == null)
                return new(Step.Wait, Reason: Loc.Get("WG_ResourceRestart"));
            return step with
            {
                Invoke = () =>
                {
                    token.ThrowIfCancellationRequested();
                    if (_sent || _appeared || !clear()) throw ResourceStopped();
                    CheckGameDay();
                    _sent = true;
                    step.Invoke();
                }
            };
        }
    }

    private static async Task<(Window Client, StartupOrigin? Started)> ReenterWeGameAsync(OfficialLauncherProfile profile,
        Window old, Window owner, long exited, Action<string>? report, long deadline, CancellationToken token,
        Func<bool> sameOrder)
    {
        var attempt = new WeGameReentry(Environment.TickCount64);
        StartupOrigin? started = null;
        bool Clear()
        {
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
            if (!sameOrder()) throw ResourceStopped();
            ResourceClient(profile, out var running);
            return !running;
        }
        var shortcut = new WeGameShortcut(exited)
        {
            Report = report,
            ReentryValid = browser => attempt.Pin(browser) && Clear()
        };
        shortcut.Observe(owner);
        Observation Next()
        {
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
            var client = ResourceClient(profile, out var running);
            if (client != null && !Replacement(old, client, exited)) throw ResourceStopped();
            if (running) shortcut.ClientAppeared();
            return attempt.Inspect(running, Environment.TickCount64, () =>
                InspectWeGameVisual(profile, profile.WeGameVisual!, shortcut, token, deadline), Clear, token);
        }
        // No second dedicated shortcut, page selection, update, or focus command.
        var current = await ObserveWithDeadlineAsync(() => WaitForClientAsync(Next,
            ct => Task.Delay(1000, ct), _ => { }, token, starting: root =>
            {
                if (root != owner) throw ResourceStopped();
                started = new(root, DateTime.UtcNow.ToFileTimeUtc());
            }, afterStart: () => WaitForWeGameClient(profile, started)), token).ConfigureAwait(false);
        if (!Replacement(old, current, exited)) throw ResourceStopped();
        return (current, started);
    }

    internal static bool ObservedWeGameIdentity(Window client, Window owner, string expectedImage,
        int parent, int sameSessionCount) =>
        sameSessionCount == 1 && parent > 0 && owner.Pid == parent && owner.Pid != client.Pid &&
        client.Pid > 0 && client.Handle != 0 && owner.Created > 0 && owner.Created <= client.Created &&
        owner.Image.Equals(expectedImage, StringComparison.OrdinalIgnoreCase);

    // An already running client has no manager launch timestamp or close lease.
    // In this case the original platform must still be the unique direct parent.
    private static Window ExistingWeGameRoot(OfficialLauncherProfile profile, Window client)
    {
        var expected = Path.GetFullPath(profile.LauncherPath);
        using var self = Process.GetCurrentProcess();
        var parent = ProcessAncestry.SnapshotParentIds().GetValueOrDefault(client.Pid);
        var matches = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(expected));
        try
        {
            var here = matches.Where(p => p.SessionId == self.SessionId).ToArray();
            if (here.Length != 1 || here[0].Id != parent) throw ResourceStopped();
            var owner = new Window(parent, 0, here[0].StartTime.ToFileTimeUtc(),
                GameGpuPreferenceService.QueryImagePath(parent) ?? "");
            if (!ObservedWeGameIdentity(client, owner, expected, parent, here.Length) ||
                profile.WeGameVisual == null || !MatchesLauncherDigest(expected, profile.WeGameVisual.RootSha256))
                throw ResourceStopped();
            return owner;
        }
        finally { foreach (var p in matches) p.Dispose(); }
    }


    // A pre-existing client permits observation only. A fresh launch can
    // have its own update inputs, so start its quiet interval only at READY.
    internal sealed class ResourceQuiet(Func<uint?> read, Func<int, short> state)
    {
        private readonly uint _stamp = read() ?? throw ResourceStopped();

        internal void Check()
        {
            if (state(1) < 0 || state(2) < 0 || state(27) < 0 || read() != _stamp)
                throw ResourceStopped();
        }
    }

    private static async Task<(Window Client, StartupOrigin? Started)> CheckWeGameResourcesAsync(
        OfficialLauncherProfile profile, ProcessStartInfo helper, string script, Window original, StartupOrigin? origin, WeGameShortcut shortcut,
        Action<string>? report, long deadline, ulong expires, CancellationToken token, ResourceBinding binding)
    {
        using var trace = new ResourceTrace(report, token, observeOnly: origin == null);
        var quiet = origin == null ? new ResourceQuiet(WeGameRecovery.Input, GetAsyncKeyState) : null;
        var root = origin?.Host ?? ExistingWeGameRoot(profile, original);
        if (origin == null && shortcut.Observe(root)?.Host != root) throw ResourceStopped();
        using var self = Process.GetCurrentProcess();
        using var owner = Process.GetProcessById(root.Pid);
        using var first = Process.GetProcessById(original.Pid);
        _ = first.Handle; // Retain the original process object throughout the transition.
        _ = owner.Handle;
        if (first.StartTime.ToFileTimeUtc() != original.Created || first.HasExited ||
            owner.StartTime.ToFileTimeUtc() != root.Created || owner.HasExited) throw ResourceStopped();
        void Verify(Window expected)
        {
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
            if (ResourceBinding.Capture(script) != binding || GetTickCount64() >= expires || owner.HasExited || owner.SessionId != self.SessionId ||
                owner.StartTime.ToFileTimeUtc() != root.Created ||
                ResourceClient(profile, out _) != expected || GetForegroundWindow() != expected.Handle ||
                ProcessAncestry.SnapshotParentIds().GetValueOrDefault(expected.Pid) != root.Pid ||
                (origin == null ? ExistingWeGameRoot(profile, expected) != root : !HasLaunchOrigin(origin, expected)))
                throw ResourceStopped();
            _ = WeGameEntry(profile); // Verify all three original files without launching anything.
            quiet?.Check();
        }
        var tag = Guid.NewGuid().ToString("N");
        var client = original;
        StartupOrigin? started = origin;
        for (int index = 0; index < 2; index++)
        {
            trace.At(ResourceStage.Verify);
            Verify(client);
            trace.At(ResourceStage.Child);
            var restart = await RunResourceProbeAsync(helper, script, root, client,
                index == 0 ? null : original, tag, expires, token, binding.Day, observeOnly: origin == null,
                trace: trace).ConfigureAwait(false);
            if (!restart)
            {
                trace.At(ResourceStage.Recheck);
                quiet ??= new ResourceQuiet(WeGameRecovery.Input, GetAsyncKeyState);
                Verify(client);
                await Task.Delay(500, token).ConfigureAwait(false);
                trace.At(ResourceStage.Handoff);
                Verify(client);
                helper.Environment["OK_MANAGER_NK_READY_TAG"] = tag;
                report?.Invoke(Loc.Get("WG_ResourceReady"));
                trace.Complete();
                return (client, started);
            }
            trace.At(ResourceStage.Reentry);
            if (origin == null || index != 0 || !first.HasExited || first.StartTime.ToFileTimeUtc() != original.Created ||
                owner.HasExited || owner.StartTime.ToFileTimeUtc() != root.Created) throw ResourceStopped();
            var exited = first.ExitTime.ToFileTimeUtc();
            if (exited < original.Created || exited > DateTime.UtcNow.ToFileTimeUtc()) throw ResourceStopped();
            _ = WeGameEntry(profile);
            report?.Invoke(Loc.Get("WG_ResourceRestart"));
            var remaining = deadline - Environment.TickCount64;
            var budget = Math.Min(remaining, Math.Min(150, profile.TimeoutSeconds) * 1000L);
            if (budget <= 0) throw ResourceStopped();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromMilliseconds(budget));
            (client, started) = await ReenterWeGameAsync(profile, original, root, exited, report,
                Environment.TickCount64 + budget, limit.Token,
                () => ResourceBinding.Capture(script) == binding).ConfigureAwait(false);
        }
        throw ResourceStopped();
    }
}

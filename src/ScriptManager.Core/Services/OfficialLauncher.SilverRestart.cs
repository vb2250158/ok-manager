using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    // Only the first, bound helper can make this request. Never parse a log, a saved
    // report or a localized description to decide whether to start the game again.
    internal sealed class SilverUpdateReply(Window client, string scope)
    {
        internal const int Exit = 75;
        internal const string Marker = "OK_MANAGER_SPA_UPDATE_RESTART_V1";
        internal const string Check = "OK_MANAGER_SPA_UPDATE_CHECK";
        internal const string Scope = "OK_MANAGER_SPA_UPDATE_SCOPE";
        internal const string Resume = "OK_MANAGER_SPA_UPDATE_RESUME";
        private enum Stage { Initial, Handoff, Dispatch, Capture }
        private Stage _stage;
        private string? _expectedRecovery;
        private bool _invalid;
        private string? _proof;
        private uint _input;
        private ulong _observed;

        internal static void Clear(ProcessStartInfo helper)
        {
            helper.Environment.Remove(Check);
            helper.Environment.Remove(Scope);
            helper.Environment.Remove(Resume);
        }

        internal void Bind(ProcessStartInfo helper, bool resume)
        {
            Clear(helper);
            helper.Environment[Scope] = scope;
            if (resume) helper.Environment[Resume] = _proof ?? throw SilverStopped();
            else helper.Environment[Check] = "1";
        }

        internal void Observe(string? line)
        {
            if (_invalid) return;
            // The helper checks the original window twice before reporting recovery.
            // Only adjacent pairs, in startup order and before capture, are diagnostics.
            if (_expectedRecovery != null)
            {
                _invalid = line != _expectedRecovery;
                _expectedRecovery = null;
                return;
            }
            if (string.IsNullOrWhiteSpace(line)) return;
            if (_proof != null) { _invalid = true; return; }
            if (!line.TrimStart().StartsWith("OK_MANAGER_", StringComparison.Ordinal)) return;
            switch (line)
            {
                case "OK_MANAGER_SP_WINDOW handoff hidden" or "OK_MANAGER_SP_WINDOW handoff hung"
                    when _stage == Stage.Initial:
                    _stage = Stage.Handoff;
                    _expectedRecovery = "OK_MANAGER_SP_WINDOW handoff recovered";
                    return;
                case "OK_MANAGER_SP_WINDOW dispatch hidden" or "OK_MANAGER_SP_WINDOW dispatch hung"
                    when _stage is Stage.Initial or Stage.Handoff:
                    _stage = Stage.Dispatch;
                    _expectedRecovery = "OK_MANAGER_SP_WINDOW dispatch recovered";
                    return;
                case "OK_MANAGER_CAPTURE_NOW":
                    _stage = Stage.Capture;
                    return;
            }
            _invalid = true;
            if (_stage is Stage.Handoff or Stage.Dispatch) return; // Recovery must be followed by a capture request.
            var prefix = FormattableString.Invariant($"{Marker} {client.Pid} {client.Handle.ToInt64()} {client.Created} {scope} ");
            if (!line.StartsWith(prefix, StringComparison.Ordinal) ||
                line[prefix.Length..].Split(' ') is not [var proof, var input, var tick] ||
                proof.Length != 64 || !proof.All(char.IsAsciiHexDigitLower) ||
                !uint.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out _input) ||
                !ulong.TryParse(tick, NumberStyles.None, CultureInfo.InvariantCulture, out _observed) || _observed == 0) return;
            _proof = proof;
            _invalid = false;
        }

        internal bool Accept(int code, bool drained, bool recorded, int? remaining) =>
            code == Exit && drained && recorded && remaining == 0 && !_invalid && _proof != null;

        internal uint LastInput => _input;

        internal bool HasRecentFrame(ulong frame) => frame > 0 && _observed > 0 &&
            (frame >= _observed ? frame - _observed : _observed - frame) <= 5000;

        internal bool Fresh(ulong now, uint lastInput) =>
            !_invalid && _proof != null && lastInput == _input && now >= _observed && now - _observed <= 5000;
    }

    private static InvalidOperationException SilverStopped() =>
        new("无法确认白银之城更新后的原窗口、角色或操作状态，已停止本项接续。");

    internal sealed class SilverRestart
    {
        private readonly OfficialLauncherProfile _profile;
        private readonly StartupOrigin _origin;
        private readonly Window _client;
        private readonly DailyAttemptScope _scope;
        private readonly int? _projectResetHour;
        private readonly AppPaths _paths;
        private readonly long _generation;
        private readonly string _binding;
        private readonly SilverUpdateReply _reply;
        private Window? _replacement;
        private StartupOrigin? _reopened;
        private bool _used;
        private long _deadline;
        private int _originalBoot;
        private SilverSession? _owned;

        private SilverRestart(OfficialLauncherProfile profile, StartupOrigin origin, Window client,
            DailyAttemptScope scope, AppPaths paths, long generation, string binding, int? projectResetHour)
        {
            (_profile, _origin, _client, _scope, _paths, _generation, _binding) =
                (profile, origin, client, scope, paths, generation, binding);
            _projectResetHour = projectResetHour;
            _reply = new(client, Guid.NewGuid().ToString("N"));
        }

        internal static bool Enabled(string id, OfficialLauncherProfile profile, bool mainDesktop) =>
            mainDesktop && id == "ok-spa" && profile.RestartAfterSilverUpdate &&
            IsDigest(profile.UiLauncherSha256) && profile.UiLauncherPath is { } ui &&
            Path.GetFileName(ui).Equals("SilverPalaceLauncherCN.exe", StringComparison.OrdinalIgnoreCase);

        internal static bool Eligible(ScriptManifest manifest, OfficialLauncherProfile? profile, RunCapture? capture,
            DateTimeOffset now) =>
            manifest is { Id: "ok-spa", RequiresOfficialClient: true,
                DispatchScope: { ScriptId: "ok-spa", TaskName: "AutoDailyTask" or "1", ResetHour: >= 0 and <= 23 } scope } &&
            profile != null && Enabled(manifest.Id, profile, true) &&
            capture is { GameWindow.IsEmpty: false, OnFrame: not null } && Path.IsPathFullyQualified(capture.FramesDirectory) &&
            scope.TargetKey == QueueAttempt.KeyFor(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop)) &&
            !string.IsNullOrWhiteSpace(scope.AccountKey) && DailyResetSchedule.GetLogicalDate(now, scope.ResetHour) == scope.GameDay;

        // Keep the private entry points and both binding files out of reports.
        internal static string? Binding(AppPaths paths, DailyAttemptScope scope, OfficialLauncherProfile profile,
            int? projectResetHour = null)
        {
            if (DailyClaimVerifier.ResolveDailyDesktopAccount(paths, "ok-spa", scope.TaskName!, null) != scope.AccountKey ||
                (projectResetHour ?? DailyClaimVerifier.ResolveResetHour(paths, "ok-spa", scope.ResetHour)) != scope.ResetHour) return null;
            var root = Path.Combine(paths.BaseDirectory, "custom");
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var file in new[] { "official-launchers/ok-spa.json", "claim-profiles/ok-spa.json",
                         "attach-only/ok-spa.py", "attach-only/manager_attach.py" })
            {
                var info = new FileInfo(Path.Combine(root, file));
                if (!info.Exists || info.Length is <= 0 or > 1048576 ||
                    info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
                var bytes = File.ReadAllBytes(info.FullName);
                using var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true);
                if (file == "official-launchers/ok-spa.json" &&
                    JsonSerializer.Serialize(JsonSerializer.Deserialize<OfficialLauncherProfile>(reader.ReadToEnd(),
                        AgentMessage.JsonOptions)) != JsonSerializer.Serialize(profile)) return null;
                if (file == "attach-only/manager_attach.py" && !reader.ReadToEnd().Split('\n')
                    .Any(line => line.TrimEnd('\r') == "# OK_MANAGER_SPA_UPDATE_PROOF_V1")) return null;
                digest.AppendData(SHA256.HashData(bytes));
            }
            return Convert.ToHexString(digest.GetHashAndReset());
        }

        internal static bool DailyEntry(ProcessStartInfo helper, string entry)
        {
            var prefix = $"-I -B -X utf8 -u \"{entry}\" ";
            if (helper.UseShellExecute || !helper.RedirectStandardOutput || helper.ArgumentList.Count != 0 ||
                !helper.Arguments.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            return System.Text.RegularExpressions.Regex.IsMatch(helper.Arguments[prefix.Length..],
                @"\A-t 1 -e --headless(?: -r [1-9][0-9]{1,4}x[1-9][0-9]{1,4})?\z");
        }

        internal static SilverRestart? Arm(ScriptManifest manifest, OfficialLauncherProfile? profile, StartupOrigin? origin,
            SilverSession? owned, AppPaths paths, RunCapture? capture, ProcessStartInfo helper)
        {
            if (origin == null || profile == null || !Eligible(manifest, profile, capture, DateTimeOffset.Now)) return null;
            try
            {
                var scope = manifest.DispatchScope!;
                var entry = Path.Combine(paths.BaseDirectory, "custom", "attach-only", "ok-spa.py");
                if (!DailyEntry(helper, entry) ||
                    !origin.Host.Image.Equals(profile.UiLauncherPath, StringComparison.OrdinalIgnoreCase) ||
                    DesktopInputs.SoleRun() is not { } generation || !WeGameRecovery.IsGameDesktop() ||
                    FindBoundClient(profile, out _) is not { } client || !IsNewClient("ok-spa", origin, client) ||
                    !CaptureWindowIdentity.FromHelper(helper).Matches(client.Pid, client.Handle, client.Created, client.Image) ||
                    Binding(paths, scope, profile, manifest.ProjectResetHour) is not { } binding) return null;
                var restart = new SilverRestart(profile, origin, client, scope, paths, generation, binding,
                    manifest.ProjectResetHour);
                if (!restart.SameChain(origin, client) || Bootstraps() is not [var boot]) return null;
                restart._originalBoot = boot;
                restart._owned = owned;
                restart._reply.Bind(helper, false);
                return restart;
            }
            catch (Exception) { SilverUpdateReply.Clear(helper); return null; }
        }

        internal void Observe(string? line) => _reply.Observe(line);

        internal bool Accept(int exit, bool drained, RunFrameRecorder recorder, IProcessJob? job)
        {
            if (_used) return false;
            _used = true;
            try
            {
                var recorded = recorder.Drained && recorder.LastGameSequence > 0 && _reply.HasRecentFrame(recorder.LastGameTick);
                return _reply.Accept(exit, drained, recorded, job?.ActiveProcessCount);
            }
            catch (Exception) { return false; }
        }

        private void Check(CancellationToken token, bool binding = false)
        {
            token.ThrowIfCancellationRequested();
            if (DesktopInputs.SoleRun() != _generation || !WeGameRecovery.IsGameDesktop() ||
                binding && Binding(_paths, _scope, _profile, _projectResetHour) != _binding ||
                DailyResetSchedule.GetLogicalDate(DateTimeOffset.Now, _scope.ResetHour) != _scope.GameDay) throw SilverStopped();
            token.ThrowIfCancellationRequested();
            if (Environment.TickCount64 >= _deadline) throw new TimeoutException("白银之城更新后等待新窗口超时。");
        }

        // Includes the UE bootstrapper, which can outlive its window or start a replacement.
        private static int[] LocalProcesses(string name)
        {
            using var self = Process.GetCurrentProcess();
            var processes = Process.GetProcessesByName(name);
            try { return processes.Where(p => p.SessionId == self.SessionId).Select(p => p.Id).ToArray(); }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        private static int[] Clients() => LocalProcesses(Path.GetFileNameWithoutExtension(Games["ok-spa"].Client));
        private static int[] Bootstraps() => LocalProcesses("SilverPalaceClient");

        private bool SameChain(StartupOrigin launch, Window window)
        {
            var parents = ProcessAncestry.SnapshotParentIds();
            return Clients() is [var client] && client == window.Pid && Bootstraps() is [var boot] &&
                parents.GetValueOrDefault(client) == boot && parents.GetValueOrDefault(boot) == launch.Host.Pid &&
                HasLaunchOrigin(launch, window) && IsOriginalOwner(launch.Host) &&
                FindBoundClient(_profile, out _) == window;
        }

        private bool CloseOriginal(CancellationToken token)
        {
            Check(token, binding: true);
            if (!_reply.Fresh(GetTickCount64(), InputTick())) throw SilverStopped();
            if (OriginalProcessExited(_client)) return false;
            if (!SameChain(_origin, _client) || Bootstraps() is not [var boot] || boot != _originalBoot ||
                !IsOriginalOwner(_client) || IsIconic(_client.Handle) ||
                !IsWindowEnabled(_client.Handle) || GetLastActivePopup(_client.Handle) != _client.Handle ||
                IsHungAppWindow(_client.Handle) || GetForegroundWindow() != _client.Handle ||
                !VisualKeysReleased(GetAsyncKeyState, true) || GetAsyncKeyState(27) < 0 ||
                !_reply.Fresh(GetTickCount64(), InputTick()) || token.IsCancellationRequested) throw SilverStopped();
            CheckGameDay();
            if (!PostMessageW(_client.Handle, 0x0010 /* WM_CLOSE */, 0, 0)) throw SilverStopped();
            return true;
        }

        internal static bool NewWindow(Window old, Window current) =>
            old.Pid != current.Pid && old.Handle != current.Handle && current.Created > old.Created &&
            old.Image.Equals(current.Image, StringComparison.OrdinalIgnoreCase);

        // An emerging process makes this transition attach-only, even if its window
        // subsequently disappears. A hidden bootstrapper is not permission to click.
        internal sealed class Reentry
        {
            private bool _seen;
            private int _quiet;
            internal bool MayStart(bool exited, bool client, bool oldBoot, bool newBoot)
            {
                _seen |= client || newBoot;
                if (!exited || _seen || oldBoot) { _quiet = 0; return false; }
                return ++_quiet >= 3;
            }
        }

        internal static CloseRequest? Transfer(OfficialLauncherProfile profile, StartupOrigin? reopened,
            Window client, SilverSession? owned) =>
            reopened == null || !profile.CloseStartedClient ? null : new CloseRequest(client, true,
                silver: profile.CloseOwnedLauncher && owned?.Host == reopened.Host && owned.Profile == profile ? owned : null);

        internal async Task<CloseRequest?> RestartAsync(ProcessStartInfo helper, CancellationToken cancellation,
            Action<string> report, ProjectGameDay? requestedDay = null)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            var budget = Math.Min(_profile.TimeoutSeconds, 120) * 1000;
            limit.CancelAfter(budget);
            _deadline = Environment.TickCount64 + budget;
            var token = limit.Token;
            var closed = CloseOriginal(token);
            report(closed ? "白银之城更新已完成，已请求原游戏窗口正常退出。" : "白银之城更新完成，原客户端已退出。");
            var state = new Reentry();
            var host = _origin.Host;
            bool Clear() => OriginalProcessExited(_client) && Clients().Length == 0 && Bootstraps().Length == 0;
            void Guard()
            {
                Check(token);
                if (_reopened == null && InputTick() != _reply.LastInput) throw SilverStopped();
            }
            Observation InspectAgain()
            {
                Guard();
                var exited = OriginalProcessExited(_client);
                var clients = Clients();
                var boots = Bootstraps();
                var ready = state.MayStart(exited, clients.Any(id => id != _client.Pid),
                    boots.Contains(_originalBoot), boots.Any(id => id != _originalBoot));
                if (!exited) return new(Step.Wait);
                if (clients.Length > 1 || clients.Contains(_client.Pid) ||
                    GetWindowThreadProcessId(_client.Handle, out _) != 0) throw SilverStopped();
                var next = FindBoundClient(_profile, out var running);
                if (running && clients.Length == 0)
                {
                    state.MayStart(true, true, false, false);
                    return new(Step.Wait);
                }
                if (next != null) return new(Step.Ready, Client: next);
                if (!ready || _reopened != null) return new(Step.Wait);
                if (!IsOriginalOwner(host)) throw SilverStopped();
                if (!IsWindowVisible(host.Handle)) return new(Step.Wait);
                if (IsIconic(host.Handle))
                    return new(Step.Restore, () =>
                    {
                        Guard();
                        if (!IsOriginalOwner(host)) return;
                        requestedDay?.Check();
                        ShowWindowAsync(host.Handle, 4);
                    });
                var observation = InspectControls(_profile, host, releaseOnly: true);
                return observation.Silver is { } button && button.Window == host ? observation : new(Step.Wait);
            }
            bool Press(SilverButton button, CancellationToken ct)
            {
                Check(ct, binding: true);
                Guard();
                return TryClickSilver(button, ct, () =>
                {
                    var input = InputTick();
                    if (_reopened != null || !Clear() || !IsOriginalOwner(host)) throw SilverStopped();
                    Check(ct);
                    if (GetForegroundWindow() != host.Handle || input != InputTick()) throw SilverStopped();
                    _reopened = new(host, DateTime.UtcNow.ToFileTimeUtc());
                });
            }
            try
            {
                _replacement = await ObserveWithDeadlineAsync(() => WaitForClientAsync(InspectAgain,
                    ct => Task.Delay(1000, ct), _ => { }, token, press: Press, requestedDay: requestedDay), token).ConfigureAwait(false);
                Guard();
                VerifyReplacement(token);
                foreach (var (key, value) in ClientEnvironment("ok-spa", _replacement)) helper.Environment[key] = value;
                report(_reopened != null ? "已从原官方启动器重新启动白银之城，继续同一项任务。" :
                    "已核实官方启动器自行重启白银之城，直接接回新窗口。");
                return Transfer(_profile, _reopened, _replacement, _owned);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                throw new TimeoutException("白银之城更新后等待原进程退出或新窗口就绪超时，已停止本项接续。");
            }
        }

        private void VerifyReplacement(CancellationToken token)
        {
            Check(token, binding: true);
            if (_replacement == null || !NewWindow(_client, _replacement) || !OriginalProcessExited(_client) ||
                !SameChain(_reopened ?? _origin, _replacement) || Bootstraps().Contains(_originalBoot) ||
                _reopened != null && !IsNewClient("ok-spa", _reopened, _replacement)) throw SilverStopped();
        }

        internal void Resume(ProcessStartInfo helper, CancellationToken token)
        {
            VerifyReplacement(token);
            if (_replacement is not { } next ||
                !CaptureWindowIdentity.FromHelper(helper).Matches(next.Pid, next.Handle, next.Created, next.Image))
                throw SilverStopped();
            _reply.Bind(helper, true);
        }
    }
}

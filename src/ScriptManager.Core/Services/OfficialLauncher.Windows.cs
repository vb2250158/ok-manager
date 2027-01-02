using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    private static void CheckGameDay() => ProjectGameDay.Preparing?.Check();
    private static bool MayActivate => ProjectGameDay.Preparing?.IsCurrent != false;

    internal enum Step { Wait, Launch, Restore, Select, Update, Start, Ready, Focus }
    internal sealed record Window(int Pid, nint Handle, long Created, string Image);
    internal sealed record Observation(Step Step, Action? Invoke = null, Window? Client = null,
        string Reason = "等待官方启动器或游戏窗口", SilverButton? Silver = null, Window? LauncherOwner = null,
        HoyoPair? Pair = null)
    {
        internal Window? WeGameBackground { get; init; }
        internal NtePair? Nte { get; init; }
        internal KuroAnchor? Kuro { get; init; }
        internal bool BlankHoyoShell { get; init; }
        internal bool RequestsHoyoPage { get; init; }
        internal bool NoHoyoControls { get; init; }
        internal HoyoControl? Control { get; init; }
        internal HoyoPageCheck? HoyoPage { get; init; }
        internal System.Windows.Rect? ApBounds { get; init; }
        internal bool ApIdleGroup { get; init; }
        internal Func<bool>? ReopenAp { get; init; }
        internal bool BlankApShell { get; init; }
        internal bool ClientRunning { get; init; }
        internal Func<bool>? TryOpenEndfield { get; init; }
        internal SilverStage SilverWait { get; init; } = SilverStage.Button;
        internal SilverWaitFrame? WaitingFrame { get; init; }
    }

    /// <summary>Runs on the same Windows session as the helper. Only the helper receives the verified window.</summary>
    public static Task<CloseRequest?> PrepareHelperAsync(string id, OfficialLauncherProfile? profile,
        ProcessStartInfo helper, CancellationToken cancellationToken) =>
        PrepareHelperAsync(id, profile, helper, cancellationToken, null);

    public static Task<CloseRequest?> PrepareHelperAsync(string id, OfficialLauncherProfile? profile,
        ProcessStartInfo helper, CancellationToken cancellationToken, Action<string>? report) =>
        PrepareHelperAsync(id, profile, helper, cancellationToken, report, mainDesktop: false);

    internal static async Task<CloseRequest?> PrepareHelperAsync(string id, OfficialLauncherProfile? profile,
        ProcessStartInfo helper, CancellationToken cancellationToken, Action<string>? report, bool mainDesktop,
        DesktopHandoff? handoff = null, HoyoProgress? hoyo = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsClient(helper.FileName)) throw new InvalidOperationException("助手路径指向游戏本体。");
        // ShellExecute (the unbound settings UI) rejects even reading its Environment dictionary.
        if (!helper.UseShellExecute && id.Equals("ok-nte", StringComparison.OrdinalIgnoreCase)) NteRelease.Clear(helper);
        if (!helper.UseShellExecute) SilverUpdateReply.Clear(helper);
        if (profile == null) return null;
        if (Validate(id, profile) is { } error) throw new InvalidOperationException(error);
        if (helper.UseShellExecute)
            throw new InvalidOperationException("助手需要管理员权限，请以管理员身份运行 OK-Manager。");

        using var probe = id == WeGameId ? OpenWeGameProbe(helper) : null;
        if (probe != null && (!mainDesktop || profile.WeGameVisual == null)) throw ResourceStopped();
        using var reservation = probe == null ? null : DesktopInputs.Enter(true);
        var binding = probe == null ? null : ResourceBinding.Capture(probe.Name);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // A busy thread pool can deliver CancelAfter late. Check the same deadline before physical input.
        var kuro = CanRecoverKuroUpdate(id, profile) ? new KuroUpdate
        {
            Probe = () => ProbeKuroClient(profile),
            CanRestore = host => host.Image.Equals(Path.GetFullPath(profile.UiLauncherPath!), StringComparison.OrdinalIgnoreCase)
                && IsOriginalOwner(host) && IsWindowVisible(host.Handle) && IsIconic(host.Handle)
        } : null;
        if (id is "zzz-od" or "m7a") hoyo ??= new HoyoProgress();
        var ap = id.Equals("ok-ap", StringComparison.OrdinalIgnoreCase) ? new ApProgress() : null;
        long? deadline = kuro != null || profile.WeGameVisual != null || profile.EndfieldPage != null ||
            hoyo != null || ap != null ||
            (id == "ok-nte" && profile.UiLauncherSha256 != null) ||
            (id == "ok-spa" && profile.RecoverWaitingSilverLauncher)
            ? Environment.TickCount64 + profile.TimeoutSeconds * 1000L : null;
        if (hoyo != null)
        {
            hoyo.Deadline = deadline;
            hoyo.BoundClientRunning = () =>
            {
                FindBoundClient(profile, out var running);
                return running;
            };
        }
        timeout.CancelAfter(TimeSpan.FromSeconds(profile.TimeoutSeconds));
        var token = timeout.Token;
        using var startup = StartupWait.For(profile, token);
        var waitToken = startup?.Token ?? token;
        var apEntry = ap != null && mainDesktop ? new ApEntry(profile, handoff, waitToken, deadline!.Value, report) : null;
        var apRecovery = ap != null && ApRecovery.Enabled(id, profile, mainDesktop)
            ? ApRecovery.Create(profile, waitToken, deadline!.Value, report) : null;
        var reason = "等待官方启动器或游戏窗口";
        var startedHere = false;
        var nte = RequiresNtePair(profile) ? new NteProgress() : null;
        var nteGeneration = mainDesktop && nte != null ? DesktopInputs.SoleRun() : null;
        var isSilver = id.Equals("ok-spa", StringComparison.OrdinalIgnoreCase);
        var releaseSilver = SilverSession.Enabled(id, profile, mainDesktop);
        var recoverSilver = SilverRecovery.Enabled(id, profile, mainDesktop);
        using var silverRoot = releaseSilver || recoverSilver ? new Process() : null;
        var silver = isSilver ? new SilverProgress
        {
            Root = silverRoot,
            Recovery = recoverSilver ? SilverRecovery.Create(profile, silverRoot!, deadline, waitToken, report) : null,
            Closing = Volatile.Read(ref _silverExit)?.ForRun(profile, Environment.TickCount64)
        } : null;
        var endfield = profile.EndfieldPage == null ? null : new EndfieldRecovery(message =>
        {
            CheckLaunchDeadline(waitToken, deadline, Environment.TickCount64);
            report?.Invoke(message);
        });
        try
        {
            // A nonresponsive UIA provider must not hold the manager's queue. Recheck the token before every action.
            var ntePair = false;
            StartupOrigin? origin = null;
            var shortcut = profile.WeGameVisual == null ? null : new WeGameShortcut(DateTime.UtcNow.ToFileTimeUtc()) { Report = report };
            WeGameRecovery? recovery = null;
            void Started()
            {
                Volatile.Write(ref startedHere, true);
                if (origin != null && WeGameRecovery.Enabled(profile, mainDesktop))
                    recovery = WeGameRecovery.Arm(report);
            }
            Observation AfterStart()
            {
                var current = WaitForWeGameClient(profile, origin);
                recovery?.Observe(current, profile, origin!, deadline, waitToken);
                return shortcut!.Describe(current);
            }
            void CheckKuro()
            {
                CheckLaunchDeadline(waitToken, deadline, Environment.TickCount64);
                startup?.Check();
            }
            Observation Observe()
            {
                if (ap != null)
                {
                    var state = ap.Observe(() => apEntry?.Inspect() ?? InspectWithToken(profile, waitToken, deadline),
                        () => ap.Poll(profile), waitToken, deadline);
                    return apRecovery?.Observe(state, ap.Stage, () =>
                    {
                        startedHere = false;
                        origin = null;
                        ap = new ApProgress();
                    }) ?? state;
                }
                if (hoyo != null && (startedHere || hoyo.Seen))
                {
                    var client = FindBoundClient(profile, out var running);
                    return new(client == null ? Step.Wait : Step.Ready, Client: client,
                        Reason: "等待米哈游游戏窗口出现") { ClientRunning = running };
                }
                if (startedHere && kuro?.Anchor is { } anchor)
                    return kuro.Poll(final => ReadKuro(profile, anchor, final, kuro), CheckKuro,
                        () => origin = new(anchor.Host, DateTime.UtcNow.ToFileTimeUtc()));
                if (startedHere && ntePair)
                {
                    var opened = FindBoundClient(profile, out _);
                    return new(opened == null ? Step.Wait : Step.Ready, Client: opened, Reason: Localization.Loc.Get("NTE_Client"));
                }
                var observation = InspectWithToken(profile, waitToken, deadline, shortcut, silver, endfield);
                if (kuro != null) observation = kuro.Observe(observation, startedHere);
                ntePair = observation.Nte != null;
                startup?.Check();
                return observation;
            }
            var window = await ObserveWithDeadlineAsync(() => WaitForClientAsync(Observe,
                ct => Task.Delay(1000, ct), message => Volatile.Write(ref reason, message), waitToken,
                Started, starting: host => origin = new(host, DateTime.UtcNow.ToFileTimeUtc()),
                afterStart: shortcut != null ? AfterStart :
                    isSilver ? () => WaitForSilverClient(FindBoundClient(profile, out _)) :
                    profile.EndfieldPage == null ? null : () => WaitForEndfield(profile),
                afterLaunch: profile.WeGameVisual is { } page ? () => InspectWeGameVisual(profile, page, shortcut!, waitToken, deadline) : null,
                silver: silver, nte: nte, hoyo: hoyo, requestedDay: handoff?.RequestedDay),
                waitToken).ConfigureAwait(false);
            // An existing matching game can be attached. Only the verified HYP
            // process chain can confer ownership of a newly launched game.
            var ownsLaunch = hoyo == null || startedHere && OwnsHoyoClient(id, origin, window, HasLaunchOrigin);
            hoyo?.Confirm(ownsLaunch);
            if (startedHere && startup != null)
            {
                Volatile.Write(ref reason, "等待鸣潮启动更新或登录画面");
                window = await InspectStartupAsync(profile, helper, origin, window, startup).ConfigureAwait(false);
            }
            if (probe != null && binding != null)
            {
                if (startedHere != (origin != null) || shortcut == null) throw ResourceStopped();
                // Initial launch has already met its original deadline. One
                // bounded preparation phase, still linked to the queue stop.
                CheckLaunchDeadline(waitToken, deadline, Environment.TickCount64);
                const int preparation = 20 * 60 * 1000;
                var expires = GetTickCount64() + preparation;
                deadline = Environment.TickCount64 + preparation;
                timeout.CancelAfter(preparation);
                Volatile.Write(ref reason, Localization.Loc.Get("WG_ResourceStop"));
                (window, origin) = await CheckWeGameResourcesAsync(profile, helper, probe.Name,
                    window, origin, shortcut, report, deadline.Value, expires, waitToken, binding).ConfigureAwait(false);
                handoff?.ResourceReady();
                // A self-restarted game is attach-only, with no inherited close lease.
                startedHere = origin != null;
            }
            startup?.Check();
            endfield?.ClientReady();
            CheckLaunchDeadline(token, deadline, Environment.TickCount64);
            if (apEntry != null && apEntry.Profile != profile)
            {
                profile = apEntry.Profile;
                handoff?.UseApLauncher(profile);
            }
            foreach (var (key, value) in ClientEnvironment(id, window)) helper.Environment[key] = value;
            if (id == "ok-nte")
            {
                if (handoff == null || !CanBindNte(profile, mainDesktop, startedHere, nte, origin, window) ||
                    nteGeneration is not { } generation) return null;
                handoff.StartedNte = new NteRelease(profile, origin!, window, generation);
                return handoff.StartedNte.CanRelease
                    ? new CloseRequest(window, verifiedOrigin: true) { Nte = handoff.StartedNte } : null;
            }
            if (startedHere && handoff != null && SilverRestart.Enabled(id, profile, mainDesktop))
                handoff.SilverOrigin = origin;
            var recheck = handoff != null && CanObserveAp(id, profile, mainDesktop, startedHere, origin, window);
            if (!startedHere || !ownsLaunch || (!profile.CloseStartedClient && !recheck) ||
                !IsNewClient(id, origin, window)) return null;
            var verified = SupportsFailureRelease(id) && HasLaunchOrigin(origin!, window);
            if (recheck && verified) handoff!.StartedAp = window;
            if (!profile.CloseStartedClient) return null;
            return new CloseRequest(window, verified, profile.WeGameVisual != null,
                verified && releaseSilver ? SilverSession.Capture(silverRoot, profile, origin!.Host) : null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (silver != null)
                throw new TimeoutException(silver.Timeout(GetForegroundWindow(), Localization.Loc.CurrentLanguage));
            if (nte != null)
                throw new TimeoutException(NteTimeout(profile, Volatile.Read(ref startedHere),
                    Localization.Loc.CurrentLanguage, nte.UpdateSent));
            if (hoyo != null)
                throw new TimeoutException(Localization.Loc.Format(
                    profile.HoyoVisual == null ? "HY_HostTimeoutFmt" : "HY_TimeoutFmt",
                    hoyo.TimeoutReason(Volatile.Read(ref reason))));
            if (profile.WeGameVisual != null)
                throw new TimeoutException(Localization.Loc.Format("WG_TimeoutFmt", Volatile.Read(ref reason)));
            if (profile.EndfieldPage != null)
                throw new TimeoutException(Localization.Loc.Format("EF_TimeoutFmt", Volatile.Read(ref reason)));
            var fallback = $"{Volatile.Read(ref reason)}超时，已跳过该项。";
            throw new TimeoutException(ap?.Timeout(fallback, Localization.Loc.CurrentLanguage) ?? fallback);
        }
        finally
        {
            if (kuro != null && handoff != null) handoff.KuroSnapshot = kuro.Snapshot;
        }
    }

    internal static Task<Window> ObserveWithDeadlineAsync(Func<Task<Window>> poll, CancellationToken token) =>
        Task.Run(poll, token).WaitAsync(token);

    internal static async Task<Window> WaitForClientAsync(Func<Observation> inspect,
        Func<CancellationToken, Task> delay, Action<string> status, CancellationToken token, Action? started = null,
        Func<SilverButton, CancellationToken, bool>? press = null, Action<Window>? starting = null,
        Func<Observation>? afterStart = null, Func<Observation>? afterLaunch = null, SilverProgress? silver = null,
        NteProgress? nte = null, HoyoProgress? hoyo = null, ProjectGameDay? requestedDay = null)
    {
        requestedDay ??= ProjectGameDay.Preparing;
        var sent = new HashSet<Step>();
        Window? previous = null;
        HoyoPair? previousPair = null;
        HoyoControl? previousControl = null;
        string? previousPage = null;
        var pageRequested = false;
        hoyo?.Begin();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            requestedDay?.Check();
            silver?.Inspecting();
            Observation current;
            // Once the verified start action was sent, a changing launcher page is no longer relevant.
            try
            {
                current = afterStart != null && sent.Contains(Step.Start) ? afterStart() :
                    afterLaunch != null && sent.Contains(Step.Launch) ? afterLaunch() : inspect();
            }
            catch (FileNotFoundException) when (sent.Contains(Step.Update))
            {
                // Self-updates may temporarily replace the executable. Never fall back to the game binary.
                current = new(Step.Wait, Reason: "等待官方启动器完成自更新") { SilverWait = SilverStage.Update };
            }
            token.ThrowIfCancellationRequested();
            // The wall clock may jump while UIA is blocked, ahead of the expiry timer.
            requestedDay?.Check();
            if (silver != null && sent.Contains(Step.Update) && current.Step == Step.Launch)
                current = new(Step.Wait) { SilverWait = SilverStage.Update };
            if (silver?.Recovery is { } recovery)
                current = recovery.Observe(current, silver.Clock());
            // The updater can briefly hide its window while the original launcher still exists.
            if (nte?.UpdateSent == true && current.Step == Step.Launch)
                current = new(Step.Wait, Reason: Localization.Loc.Get("NTE_UpdateSent"));
            // A reused HYP can disappear during self-update without consuming Step.Launch.
            // Neither a hidden host nor a lost client permits a second launch or page selection.
            hoyo?.Observe(current);
            if (hoyo != null && hoyo.Seen && current.Invoke != null)
                current = new(Step.Wait, Reason: hoyo.TimeoutReason(current.Reason));
            else if (hoyo != null && sent.Contains(Step.Update) && current.Step is Step.Launch or Step.Select or Step.Focus)
                current = new(Step.Wait, Reason: "等待官方更新完成");
            if (current.RequestsHoyoPage && pageRequested)
                current = new(Step.Wait, Reason: current.Reason);
            status(current.Reason);
            silver?.Observed(current);
            requestedDay?.Check();
            // Discard a splash window, a client that exited, or an HWND recycled between observations.
            if (current.Step == Step.Ready && current.Client is { } window && window == previous)
                return window;
            previous = current.Client;
            var stable = (current.Pair == null || previousPair == current.Pair) &&
                (current.Control == null || previousControl == current.Control) &&
                (current.HoyoPage == null || previousPage == current.HoyoPage.Source);
            previousPage = current.HoyoPage?.Source;
            previousControl = current.Control;
            previousPair = current.Pair;
            if (!stable) status(current.Control == null ? "复核米哈游启动器当前页和重叠按钮" : current.Reason);
            else if (current.Silver is { } button && !sent.Contains(Step.Start))
            {
                void Starting()
                {
                    starting?.Invoke(button.Window);
                    if (silver != null) silver.Stage = SilverStage.Pressing;
                }
                if (press == null ? TryClickSilver(button, token, Starting) : press(button, token))
                {
                    sent.Add(Step.Start);
                    if (silver != null) silver.Stage = SilverStage.Client;
                    silver = null; // Keep the completed click even if the launcher page changes.
                    started?.Invoke();
                }
                else
                {
                    if (silver != null) silver.Stage = SilverStage.Idle;
                    status("等待桌面输入空闲，尚未点击白银之城开始游戏");
                }
            }
            else if (current.ReopenAp is { } reopen && sent.SetEquals([Step.Start]))
            {
                token.ThrowIfCancellationRequested();
                if (reopen())
                {
                    // The original launcher group has exited. Only a verified new root may start again.
                    sent.Remove(Step.Start);
                    sent.Add(Step.Launch);
                }
            }
            else if (current.TryOpenEndfield is { } open && !sent.Contains(Step.Start) && !sent.Contains(Step.Launch))
            {
                // A process discovered in the last snapshot can disappear before the next poll.
                // Only a real root launch consumes this attempt. An exception ends the attempt.
                token.ThrowIfCancellationRequested();
                if (open()) sent.Add(Step.Launch);
            }
            else if (current.Invoke != null && !sent.Contains(Step.Start) && !sent.Contains(current.Step))
            {
                // The client might appear while the UI provider is reading the
                // launcher. Stop sending input even before it owns a window.
                bool ClientAppeared()
                {
                    if (hoyo?.BoundClientRunning?.Invoke() != true) return false;
                    hoyo.Observe(new(Step.Wait) { ClientRunning = true });
                    status(Localization.Loc.Get("HY_ProcessOnly"));
                    return true;
                }
                if (ClientAppeared())
                {
                    await delay(token).ConfigureAwait(false);
                    continue;
                }
                if (current.HoyoPage is { } page)
                {
                    void CheckTime()
                    {
                        CheckLaunchDeadline(token, hoyo?.Deadline, Environment.TickCount64);
                        requestedDay?.Check();
                    }
                    Observation? Verify(Func<Observation?> read)
                    {
                        var next = read();
                        CheckTime();
                        if (ClientAppeared()) return null;
                        CheckTime();
                        return SameHoyoAction(current, next) ? next : null;
                    }

                    // One full refresh after the process lookup, then only the
                    // observed controls. Never recurse or invoke an old callback.
                    CheckTime();
                    var fresh = Verify(page.Read);
                    if (fresh?.HoyoPage?.ReadKnown is { } readKnown) fresh = Verify(readKnown);
                    if (fresh == null || page.SameWindow?.Invoke() == false)
                    {
                        previousControl = null;
                        previousPair = null;
                        previousPage = null;
                        if (hoyo?.Seen != true) status(Localization.Loc.Get("HY_Page"));
                        await delay(token).ConfigureAwait(false);
                        continue;
                    }
                    current = fresh;
                }
                sent.Add(current.Step);
                pageRequested |= current.RequestsHoyoPage;
                if (current.Step == Step.Start && current.LauncherOwner is { } host) starting?.Invoke(host);
                token.ThrowIfCancellationRequested();
                if (hoyo != null) CheckLaunchDeadline(token, hoyo.Deadline, Environment.TickCount64);
                requestedDay?.Check();
                hoyo?.Mark(current.Step, HoyoAction.Attempted);
                token.ThrowIfCancellationRequested();
                current.Invoke!();
                hoyo?.Mark(current.Step, HoyoAction.Submitted);
                if (current.Step == Step.Update && current.Nte != null)
                    (nte ??= new NteProgress()).UpdateSent = true;
                token.ThrowIfCancellationRequested();
                if (current.Step == Step.Start)
                {
                    if (nte != null) nte.CleanStart = current.Nte != null && !sent.Contains(Step.Update);
                    started?.Invoke();
                }
            }
            await delay(token).ConfigureAwait(false);
        }
    }

    private static Observation Inspect(OfficialLauncherProfile profile) => InspectWithToken(profile, default);

    private static Observation InspectWithToken(OfficialLauncherProfile profile, CancellationToken token,
        long? deadline = null, WeGameShortcut? shortcut = null, SilverProgress? silver = null,
        EndfieldRecovery? endfield = null)
    {
        var client = FindBoundClient(profile, out var running);
        if (running || client != null) endfield?.ClientSeen();
        if (client != null) return new(Step.Ready, Client: client, Reason: "复核游戏窗口");
        if (running) return new(Step.Wait, Reason: "等待已运行的游戏窗口就绪")
            { SilverWait = SilverStage.Existing, ClientRunning = true };
        if (silver?.AwaitClose(OriginalProcessExited) is { } closing) return closing;
        if (profile.WeGameEntrySha256 != null)
            return InspectWeGame(profile, token, deadline, shortcut);
        var noHoyoControls = false;
        var launcher = FindWindow(profile.LauncherPath, null, out var rootRunning);
        var uiRunning = false;
        if (profile.UiLauncherPath is { } ui)
            launcher = FindWindow(ui, null, out uiRunning) ?? launcher;
        if (profile.HoyoVisual != null && ((launcher == null && (rootRunning || uiRunning)) ||
            HasOtherHoyoHost(launcher?.Pid)))
            return new(Step.Wait, Reason: Localization.Loc.Get("HY_Window"));
        if (launcher == null && silver?.AwaitExit(rootRunning || uiRunning, OriginalProcessExited) is { } pending)
            return pending;
        if (endfield != null)
        {
            var hung = launcher != null && IsHungAppWindow(launcher.Handle);
            var wait = endfield.Inspect(launcher, rootRunning || uiRunning, hung,
                hung && IsEndfieldOwner(profile, launcher!), EndfieldExited);
            if (wait != null) return wait;
        }
        if (launcher != null)
        {
            if (silver != null) silver.Launcher = launcher.Handle;
            if (IsIconic(launcher.Handle))
                return new(Step.Restore, () => ShowWindowAsync(launcher.Handle, 4 /* SW_SHOWNOACTIVATE */),
                    LauncherOwner: launcher);
            if (profile.EndfieldPage is { } page)
                return InspectEndfieldPage(profile, launcher, page, token, deadline);
            try
            {
                var state = InspectControls(profile, launcher);
                if (silver != null && state.Step == Step.Update) state = state with { LauncherOwner = launcher };
                if (state.BlankHoyoShell && profile.HoyoVisual is { } hyp)
                    return InspectHoyoVisual(profile, launcher, hyp, token, deadline);
                if (profile.HoyoVisual != null) return PreserveHoyoSelection(profile, launcher, state);
                if (state.Nte != null)
                    return PlanNteAction(profile, launcher, state, token, deadline);
                // A real HYP shortcut can select a game in a window already showing another game.
                // Recheck the selected page before touching any start/update button.
                if (state.Step == Step.Select && state.Invoke != null && (profile.SelectedGame is "绝区零" or "崩坏：星穹铁道"))
                    return HoyoPageCommand(state, false);
                if (state.Step != Step.Select || state.Invoke != null || profile.Arguments is not { Length: > 0 })
                    return state;
                noHoyoControls = state.NoHoyoControls;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException)
            {
                return new(Step.Wait, Reason: "等待官方启动器完成刷新");
            }
        }
        if (!File.Exists(profile.LauncherPath))
            throw new FileNotFoundException("找不到官方启动器，请修复安装或更新绑定。");
        var start = new ProcessStartInfo(profile.LauncherPath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(profile.LauncherPath)!
        };
        foreach (var argument in profile.Arguments ?? []) start.ArgumentList.Add(argument);
        void OpenRoot()
        {
            if (profile.HoyoVisual is { } hyp)
            {
                static bool Running(string path) { FindWindow(path, null, out var found); return found; }
                CheckHoyoOpen(profile, hyp, Running, () => HasOtherHoyoHost(null), token, deadline);
            }
            if (silver?.Root is { } root && !rootRunning && !uiRunning)
            {
                root.StartInfo = start;
                token.ThrowIfCancellationRequested();
                CheckGameDay();
                if (!root.Start()) throw new InvalidOperationException("官方启动器未启动。");
                return;
            }
            CheckGameDay();
            using var process = Process.Start(start) ?? throw new InvalidOperationException("官方启动器未启动。");
        }
        if ((profile.SelectedGame is "绝区零" or "崩坏：星穹铁道") && profile.Arguments is { Length: > 0 })
            return HoyoPageCommand(new(Step.Launch, OpenRoot), noHoyoControls);
        if (profile.EndfieldPage is not { } target) return new(Step.Launch, OpenRoot);
        return new(Step.Launch, Reason: Localization.Loc.Get("EF_Window"))
        {
            TryOpenEndfield = () =>
            {
                var entry = endfield?.Entry ?? EndfieldEntry.Cold;
                if (!CanOpenEndfield(profile, target, entry, EndfieldRunning, token, deadline, StillInTray))
                    return false;
                OpenRoot();
                endfield?.RootOpened();
                return true;
            }
        };
    }

    private static Window? FindWindow(string expectedPath, string? title, out bool running,
        Action<Window>? seen = null)
    {
        using var self = Process.GetCurrentProcess();
        running = false;
        Window? match = null;
        var ambiguous = false;
        var fullPath = Path.GetFullPath(expectedPath);
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(fullPath)))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != self.SessionId ||
                        !string.Equals(GameGpuPreferenceService.QueryImagePath(process.Id), fullPath, StringComparison.OrdinalIgnoreCase))
                        continue;
                    running = true;
                    var hwnd = process.MainWindowHandle;
                    seen?.Invoke(new(process.Id, hwnd, process.StartTime.ToFileTimeUtc(), fullPath));
                    if (hwnd == 0 || !IsWindowVisible(hwnd) || GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid != process.Id ||
                        (!string.IsNullOrWhiteSpace(title) && !process.MainWindowTitle.Contains(title, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    var candidate = new Window(process.Id, hwnd, process.StartTime.ToFileTimeUtc(), fullPath);
                    ambiguous |= match != null;
                    match = candidate;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // The process exited between enumeration and inspecting its window.
                }
            }
        }
        if (ambiguous) throw new InvalidOperationException("同一会话有多个匹配窗口，无法确定助手应连接的游戏。");
        return match;
    }

    // A shared launcher may display both games in a sidebar. A visible label does not identify the active game.
    internal static bool IsGamePage(string game, string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || !uri.IsDefaultPort ||
            uri.Host != "hyp-api.mihoyo.com" || uri.AbsolutePath != "/hypfe/index.html") return false;
        var route = uri.Fragment.Split('?')[0];
        return (game, route) is ("绝区零", "#/nap_cn") or ("崩坏：星穹铁道", "#/hkrpg_cn");
    }

    // The shared Kuro launcher renders its selected game and action in a separate WebView2 process.
    internal sealed class KuroPage(string host)
    {
        private int? _selected, _action;
        private bool _ambiguous;

        public bool Observe(string name, string classes, int pid, bool action)
        {
            var tokens = classes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Contains("launcher-sidebar-game-item") && tokens.Contains("is-selected"))
            {
                _ambiguous |= _selected != null || name != "鸣潮";
                _selected = pid;
            }
            if (!action || !tokens.Contains("launcher-button") || !tokens.Contains("main-action-button")) return false;
            _ambiguous |= _action != null;
            _action = pid;
            return true;
        }

        public bool Ready(Func<int, string?> path) =>
            !_ambiguous && _selected is > 0 && _selected == _action &&
            string.Equals(path(_selected.Value), Path.Combine(Path.GetDirectoryName(host)!, "KRWebViewRuntime",
                "msedgewebview2.exe"), StringComparison.OrdinalIgnoreCase);
    }

    private static readonly string[] LauncherDialogButtons = ["确认支付", "购买", "同意", "确定"];

    private static Observation InspectControls(OfficialLauncherProfile profile, Window window, bool releaseOnly = false,
        List<AutomationElement>? remember = null, List<AutomationElement>? only = null)
    {
        KuroPage? kuro = null;
        if (profile.UiLauncherPath is { } ui && Path.GetFileName(ui).Equals("launcher_main.exe", StringComparison.OrdinalIgnoreCase))
        {
            if (!window.Image.Equals(Path.GetFullPath(ui), StringComparison.OrdinalIgnoreCase))
                return new(Step.Wait, Reason: "等待库洛启动器窗口");
            kuro = new(window.Image);
        }
        // Chromium launchers may expose only their native container through FromHandle.
        var root = profile.SelectedGame == null && kuro == null ? AutomationElement.FromHandle(window.Handle) :
            AutomationElement.RootElement.FindFirst(TreeScope.Children, new AndCondition(
                new PropertyCondition(AutomationElement.ProcessIdProperty, window.Pid),
                new PropertyCondition(AutomationElement.NativeWindowHandleProperty, (int)window.Handle)));
        if (root == null || root.Current.ProcessId != window.Pid || root.Current.NativeWindowHandle != (int)window.Handle ||
            root.Current.IsOffscreen || !root.Current.IsEnabled)
            return IsHoyoPage(profile, window) ? new(Step.Wait, Reason: Localization.Loc.Get("HY_NoControls")) : new(Step.Wait);
        AutomationElement? kuroStart = null;
        AutomationElement? apStart = null;
        var apIdle = profile.RecoverStaleApLauncher;
        var apGroup = false;
        var activePage = profile.SelectedGame == null;
        var sources = profile.SelectedGame is "绝区零" or "崩坏：星穹铁道" ? new List<string>() : null;
        AutomationElement? hoyoAction = null;
        var otherPage = false;
        var tabs = new List<Action>();
        var starts = new List<Action>();
        var hoyo = IsHoyoPage(profile, window) ? new List<AutomationElement>() : null;
        HoyoDocument? native = null, mirror = null;
        var documents = 0;
        var shellBlocked = false;
        var updates = new List<Action>();
        var login = false;
        var silver = Path.GetFileName(profile.ClientPath).Equals(Games["ok-spa"].Client, StringComparison.OrdinalIgnoreCase);
        SilverButton? silverButton = null;
        var silverUpdateVisible = false;
        var silverWaiting = false;
        SilverWaitFrame? waitingFrame = null;
        var nte = RequiresNtePair(profile) ? new List<AutomationElement>() : null;
        List<System.Windows.Rect>? nteExtras = null;
        var nteConflict = false;
        if (only != null && HoyoHasDialog(root))
            return new(Step.Wait, Reason: "等待官方启动器对话框关闭");
        var finalTabs = only == null ? null : new List<SelectionItemPattern>();
        System.Collections.ICollection controls = only is not null ? only :
            releaseOnly ? SilverReleaseFrame(root) : root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
        // The visual fallback can only replace an empty accessibility shell. A real page,
        // actionable control or uncertain provider must remain on the ordinary UIA route.
        var blankHoyo = hoyo != null && controls.Count is > 0 and <= 7;
        foreach (AutomationElement element in controls)
        {
            var control = releaseOnly ? element.Cached : element.Current;
            if (blankHoyo && !IsHoyoShellNode(window.Pid, control.ProcessId, control.ControlType.Id,
                control.Name.Trim(), control.IsPassword, element.TryGetCurrentPattern(InvokePattern.Pattern, out _)))
                blankHoyo = false;
            // A nested NTE update is a single physical action. Never also queue an Invoke on
            // either member, even if the launcher advertises only one (or no) Invoke pattern.
            var offscreen = control.IsOffscreen;
            if (offscreen && nte == null) continue;
            var title = control.Name;
            var name = title.Trim();
            var nteUpdate = nte != null && IsNteUpdateLabel(profile, name);
            if (nte != null)
            {
                if (nteUpdate || name == profile.StartButton) nte.Add(element);
                else if (!offscreen)
                {
                    nteConflict |= control.ProcessId != window.Pid ||
                        NteConflict(control.ControlType.Id, name, control.ControlType == ControlType.Text &&
                            (control.IsKeyboardFocusable || element.TryGetCurrentPattern(InvokePattern.Pattern, out _)));
                    (nteExtras ??= []).Add(control.BoundingRectangle);
                }
            }
            if (offscreen) continue;
            if (apIdle && ApRecovery.Busy(name, control.ControlType)) apIdle = false;
            if (silver && SilverBusy(name, control.ControlType == ControlType.ProgressBar) &&
                (releaseOnly || name != profile.UpdateButton || control.ControlType == ControlType.ProgressBar))
                return new(Step.Wait) { SilverWait = SilverStage.Update };
            if (control.IsPassword || name is "扫码登录" or "手机号登录" or "短信验证码" or "密码登录" or
                "输入验证码" or "立即登录" or "重新登录")
                login = true;
            if (silver && name is "登录" or "验证码" or "购买" or "支付" or "确认支付" or "同意" or "确定")
                return new(Step.Wait, Reason: "等待白银之城启动器对话框关闭") { SilverWait = SilverStage.Dialog };
            if (name is "服务器维护中" or "游戏维护中" or "停服维护中" or "维护中" or "正在维护")
                throw new InvalidOperationException("游戏维护中，已跳过该项。");
            if (control.ControlType == ControlType.Button && LauncherDialogButtons.Contains(name))
                return new(Step.Wait, Reason: "等待官方启动器对话框关闭");
            if (System.Text.RegularExpressions.Regex.IsMatch(name,
                    @"^(?:正在)?(?:更新|下载|校验|解压|安装|检查)(?:中|进度|[ .…0-9%])"))
                return new(Step.Wait, Reason: "等待官方更新完成", LauncherOwner: kuro == null ? null : window)
                    { SilverWait = SilverStage.Update };
            if (profile.SelectedGame is { } selected)
            {
                if (hoyo != null && selected == "崩坏：星穹铁道")
                {
                    shellBlocked |= name is "支付" or "确认支付" or "购买" or "确认购买" or "登录" or "验证码"
                        or "更新" or "更新游戏" or "立即更新" or "开始更新" ||
                        control.ControlType == ControlType.ProgressBar;
                    if ((control.ControlType == ControlType.TabItem || name is "绝区零" or "原神") &&
                        name.Replace(':', '：') != selected &&
                        element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var otherTab) &&
                        ((SelectionItemPattern)otherTab).Current.IsSelected)
                        shellBlocked = true;
                }
                if (control.ControlType == ControlType.Document)
                {
                    documents++;
                    var value = element.TryGetCurrentPattern(ValuePattern.Pattern, out var patternValue)
                        ? ((ValuePattern)patternValue).Current.Value : null;
                    remember?.Add(element);
                    var usable = sources == null || control.IsEnabled;
                    var named = usable && (name == selected || IsGamePage(selected, name));
                    var routed = usable && IsGamePage(selected, value);
                    if (named) sources?.Add(HoyoSource(element, "Name"));
                    if (routed) sources?.Add(HoyoSource(element, "Route"));
                    activePage |= named || routed;
                    if (hoyo != null && routed && control.ProcessId == window.Pid &&
                        IsRailDocument(selected, title, value, control.NativeWindowHandle))
                    {
                        var doc = new HoyoDocument(string.Join('.', element.GetRuntimeId()),
                            control.ProcessId, control.NativeWindowHandle);
                        if (doc.Handle == 0) mirror = doc;
                        else native = doc;
                    }
                    else otherPage |= ForeignHoyoDocument(selected, name) || ForeignHoyoDocument(selected, value);
                }
                if (name.Replace(':', '：') == selected && element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var tab))
                {
                    var item = (SelectionItemPattern)tab;
                    if (item.Current.IsSelected && (sources == null || control.IsEnabled))
                    {
                        activePage = true;
                        remember?.Add(element);
                        finalTabs?.Add(item);
                        if (only != null && !HoyoAncestors(element, root, selected, []))
                            return new(Step.Wait, Reason: Localization.Loc.Get("HY_Page"));
                        sources?.Add(HoyoSource(element, "Tab"));
                    }
                    else
                    {
                        shellBlocked = true;
                        if (control.IsEnabled) tabs.Add(item.Select);
                    }
                }
            }
            if (silver && name == profile.UpdateButton) silverUpdateVisible = true;
            if (silver && name is "等待中" or "等待")
            {
                var bounds = control.BoundingRectangle;
                waitingFrame = !silverWaiting && name == "等待中" && control.ProcessId == window.Pid &&
                    control.IsEnabled && control.ControlType == ControlType.Text &&
                    control.ClassName == "qctrl_components::QctrlLabel" && root.Current.ClassName == "SilverPlaceLauncher" &&
                    root.Current.FrameworkId == "Qt" && bounds.Width > 0 && bounds.Height > 0
                    ? new(window, bounds, controls.Count) : null;
                silverWaiting = true;
            }
            // A WebView modal leaves the covered main action enabled. Never invoke it through the dialog.
            if (kuro != null && (name == "提示" || name.Contains("检查到游戏版本存在更新") ||
                (name == "更新" && control.ControlType == ControlType.Button &&
                 !control.ClassName.Split(' ').Contains("main-action-button"))))
                return new(Step.Wait, Reason: "等待鸣潮启动器对话框关闭");
            if (kuro != null && (control.ControlType != ControlType.Button ||
                !kuro.Observe(name, control.ClassName, control.ProcessId,
                    control.IsEnabled && (name == profile.StartButton || name == profile.UpdateButton)))) continue;
            if (nteUpdate || !control.IsEnabled || (name != profile.StartButton && name != profile.UpdateButton)) continue;
            if (silver && name == profile.StartButton)
            {
                // The Qt text provider reports Invoke success even when the launcher does nothing.
                var rect = control.BoundingRectangle;
                if (silverButton != null || control.ControlType != ControlType.Text || control.ProcessId != window.Pid ||
                    !IsSilverLabel(profile, window, root.Current.ClassName, root.Current.FrameworkId, name, control.ClassName) ||
                    rect.IsEmpty)
                    return new(Step.Wait, Reason: "等待白银之城唯一可见的开始游戏按钮");
                silverButton = new(profile, window, (int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
                continue;
            }
            var target = element;
            if (control.ControlType == ControlType.Text && name == profile.StartButton &&
                Path.GetFileName(profile.ClientPath).Equals("AzurPromilia.exe", StringComparison.OrdinalIgnoreCase))
            {
                // The AP launcher exposes the label as Text and the action as a Group five ancestors up.
                for (var depth = 0; depth < 7; depth++)
                {
                    target = TreeWalker.RawViewWalker.GetParent(target);
                    if (target == null || target.Current.ProcessId != window.Pid) break;
                    if (IsApStartGroup(target.Current.ClassName) && target.Current.ControlType == ControlType.Group)
                        break;
                }
                if (target == null || target.Current.ProcessId != window.Pid || !IsApStartGroup(target.Current.ClassName) ||
                    target.Current.ControlType != ControlType.Group || !target.Current.IsEnabled || target.Current.IsOffscreen)
                    continue;
            }
            if (!target.TryGetCurrentPattern(InvokePattern.Pattern, out var pattern)) continue;
            if (kuro != null && name == profile.StartButton) kuroStart = target;
            if (name == profile.StartButton &&
                Path.GetFileName(profile.ClientPath).Equals("AzurPromilia.exe", StringComparison.OrdinalIgnoreCase))
            {
                apStart = target;
                apGroup = target != element;
            }
            if (name == profile.StartButton) hoyo?.Add(target);
            if (profile.SelectedGame != null)
            {
                hoyoAction = target;
                remember?.Add(target);
            }
            (name == profile.UpdateButton ? updates : starts).Add(((InvokePattern)pattern).Invoke);
        }
        if (kuro != null && !login && !kuro.Ready(GameGpuPreferenceService.QueryImagePath))
            return new(Step.Select, Reason: "等待库洛启动器选中鸣潮");
        if (silverWaiting && !login)
            return silverUpdateVisible ? new(Step.Wait) { SilverWait = SilverStage.Update }
                : SilverWaiting(window) with { WaitingFrame = silverButton == null ? waitingFrame : null };
        if (silverButton != null && !login)
            return silverUpdateVisible
                ? new(Step.Wait, Reason: "等待白银之城启动器完成更新") { SilverWait = SilverStage.Update }
                : new(Step.Start, Reason: "等待白银之城游戏窗口出现", Silver: silverButton);
        if (!login && nte != null && (nte.Count > 0 || updates.Count == 0))
            return ChooseNteAction(window, nte.Count, starts.Count, updates.Count, nteConflict || !IsNteHost(profile, window),
                () => ReadNtePair(root, window, nte[0], nte[1]), nteExtras);
        if (!login && (activePage && otherPage || native != null && (documents != 2 || shellBlocked)))
            return new(Step.Wait, Reason: "等待共用启动器选中当前游戏");
        if (hoyo != null && !activePage && !otherPage && !login && tabs.Count == 0 &&
            starts.Count == 0 && updates.Count == 0 &&
            HoyoShellState(profile.HoyoVisual != null, controls.Count, blankHoyo) is { } shell)
            return shell;
        if (activePage && !otherPage && !login && updates.Count == 0 && hoyo?.Count is 2 or 4 &&
            MatchHoyoButtons(profile, window, hoyo.Select((button, index) =>
                native == null ? ReadHoyoButton(button) :
                    ReadHoyoButton(button, index < 2 ? native : mirror)).ToArray()) is { } pair)
        {
            if (sources == null || native != null && !MatchesRailDocuments(pair, native, mirror) ||
                !HoyoAncestors(hoyo[0], root, profile.SelectedGame!, sources, native) ||
                (hoyo.Count == 4 && !HoyoAncestors(hoyo[2], root, profile.SelectedGame!, sources, native == null ? null : mirror)))
                return new(Step.Wait, Reason: Localization.Loc.Get("HY_Page"));
            return OnHoyoPage(profile, window, sources,
                new(Step.Start, starts[0], Reason: "等待米哈游游戏窗口出现", LauncherOwner: window, Pair: pair),
                remember, finalTabs, recheckDocuments: native != null);
        }
        if (native != null && !login) return new(Step.Wait, Reason: Localization.Loc.Get("HY_Page"));
        var choice = ChooseAction(activePage && !otherPage, login, tabs, updates, starts);
        if (kuro != null && choice.Step == Step.Update) return choice with { LauncherOwner = window };
        if (profile.HandoffForeground && profile.UiLauncherPath == null && profile.StartButton == "启动游戏" &&
            Path.GetFileName(profile.ClientPath).Equals("AzurPromilia.exe", StringComparison.OrdinalIgnoreCase) &&
            choice.Step == Step.Wait && starts.Count == 0 && updates.Count == 0 && controls.Count is > 0 and <= 16 &&
            controls.Cast<AutomationElement>().All(node =>
            {
                var c = node.Current;
                return ApFocus.Empty(window.Pid, c.ProcessId, c.ControlType.Id, c.Name, c.IsPassword,
                    node.TryGetCurrentPattern(InvokePattern.Pattern, out _));
            }))
            return new(Step.Wait, Reason: Localization.Loc.Get("AP_Shell"), LauncherOwner: window) { BlankApShell = true };
        if (choice.Step == Step.Update &&
            Path.GetFileName(profile.ClientPath).Equals("AzurPromilia.exe", StringComparison.OrdinalIgnoreCase))
            return choice with { LauncherOwner = window };
        if (hoyoAction != null && choice.Step is Step.Start or Step.Update)
        {
            var button = hoyoAction.Current;
            var bounds = button.BoundingRectangle;
            var id = hoyoAction.GetRuntimeId();
            if (button.ProcessId != window.Pid || !button.IsEnabled || button.IsOffscreen || button.IsPassword ||
                button.ControlType != ControlType.Button || id is not { Length: > 0 } ||
                bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0 ||
                button.Name.Trim() != (choice.Step == Step.Start ? profile.StartButton : profile.UpdateButton))
                return new(Step.Wait, Reason: "等待唯一可操作的官方更新或开始按钮");
            choice = choice with { Control = new(window, choice.Step, string.Join('.', id), bounds) };
            if (sources != null)
            {
                if (!HoyoAncestors(hoyoAction, root, profile.SelectedGame!, sources))
                    return new(Step.Wait, Reason: Localization.Loc.Get("HY_Page"));
                choice = OnHoyoPage(profile, window, sources, choice, remember, finalTabs);
            }
        }
        return choice.Step == Step.Start ? choice with
        {
            LauncherOwner = window,
            Kuro = kuroStart == null ? null : CaptureKuro(profile, window, kuroStart),
            ApIdleGroup = apIdle && apGroup,
            ApBounds = apStart == null ? null : ReadApBounds(apStart)
        } : choice;
    }

    internal static bool IsApStartGroup(string? className) =>
        className?.StartsWith("LaunchGameBtn_launchGameBtn_container_full__", StringComparison.Ordinal) == true;

    internal static Observation ChooseAction(bool activePage, bool login, List<Action> tabs, List<Action> updates, List<Action> starts)
    {
        if (login)
            throw new InvalidOperationException("官方启动器需要登录，已跳过该项。");
        if (!activePage)
            return tabs.Count == 1 ? new(Step.Select, tabs[0]) :
                new(Step.Select, Reason: "等待共用启动器选中当前游戏");
        // Never click a generic confirmation, payment, or account button, or guess coordinates.
        if (updates.Count == 1 && starts.Count == 0)
            return new(Step.Update, updates[0], Reason: "等待官方更新完成");
        if (starts.Count == 1 && updates.Count == 0)
            return new(Step.Start, starts[0], Reason: "等待游戏窗口出现");
        return new(Step.Wait, Reason: "等待唯一可操作的官方更新或开始按钮");
    }

    /// <summary>Single use in the owning session after a verified claim or a confirmed idle screen.</summary>
    public sealed class CloseRequest
    {
        private Window? _window;
        private readonly bool _verifiedOrigin;
        private readonly bool _weGameVisual;
        internal SilverSession? OwnedSilver { get; }
        private volatile ReleaseProof? _proof;
        private ReleaseProof? _accepted;
        internal NteRelease? Nte { get; init; }
        internal CloseRequest(Window window, bool verifiedOrigin = false, bool weGameVisual = false,
            SilverSession? silver = null)
        {
            _window = window;
            _verifiedOrigin = verifiedOrigin;
            _weGameVisual = weGameVisual;
            OwnedSilver = verifiedOrigin ? silver : null;
        }
        private volatile bool _idle;
        public bool Idle => _idle;

        // The marker only certifies the helper's final idle screen, never completion or a reward.
        public void ObserveOutput(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            _idle = line == "OK_MANAGER_CLIENT_IDLE";
            _proof = _verifiedOrigin ? ReleaseProof.Parse(line) : null;
            Nte?.Observe(line, _proof);
        }

        public bool TryAcceptFailureProof(int exitCode, bool drained)
        {
            if (Nte != null) return false;
            _accepted = drained && exitCode is 1 or 2 ? _proof : null;
            return _accepted != null;
        }

        internal bool AcceptNte(int exitCode, bool drained, bool recordingStopped, IProcessJob? job)
        {
            _accepted = Nte?.Accept(_proof, exitCode, drained, recordingStopped, job);
            return _accepted != null;
        }

        public async Task<string> CloseAsync(CancellationToken token)
        {
            var expected = Interlocked.Exchange(ref _window, null);
            if (expected == null) return "已处理关窗请求。";
            var proof = _accepted;
            var last = _weGameVisual ? InputTick() : 0;
            Window? SameClient()
            {
                var current = FindWindow(expected.Image, null, out _);
                return _weGameVisual ? ResolveWeGameClient(current) : current;
            }
            var exited = false;
            var input = proof == null ? OwnedSilver?.Begin(expected) : null;
            bool Fresh() => proof != null && ReferenceEquals(proof, _proof) &&
                GetAsyncKeyState(1) >= 0 && GetAsyncKeyState(2) >= 0 && GetAsyncKeyState(4) >= 0 &&
                proof.Matches(GetTickCount64(), InputTick(), GetForegroundWindow() == expected.Handle && !IsIconic(expected.Handle));
            bool Send() => IsWindowEnabled(expected.Handle) && GetLastActivePopup(expected.Handle) == expected.Handle &&
                    GetWindowThreadProcessId(expected.Handle, out var owner) != 0 && owner == expected.Pid &&
                    (!_weGameVisual || (GetForegroundWindow() == expected.Handle && InputTick() == last &&
                        VisualKeysReleased(GetAsyncKeyState, true))) &&
                    (proof == null || Fresh()) &&
                    !token.IsCancellationRequested &&
                    PostMessageW(expected.Handle, 0x0010 /* WM_CLOSE */, 0, 0);
            var message = await CloseWindowAsync(expected, SameClient,
                () => Nte == null ? Send() : Fresh() && Nte.Post(expected, Send),
                ct => Task.Delay(200, ct), token, () => exited = OriginalProcessExited(expected)).ConfigureAwait(false);
            if (exited && input is { } stamp && OwnedSilver != null)
                message += await OwnedSilver.FinishAsync(stamp, token).ConfigureAwait(false);
            return message;
        }
    }

    internal static async Task<string> CloseWindowAsync(Window expected, Func<Window?> inspect,
        Func<bool> requestClose, Func<CancellationToken, Task> delay, CancellationToken token,
        Func<bool>? processExited = null)
    {
        token.ThrowIfCancellationRequested();
        if (inspect() != expected) return "原游戏窗口已退出或归属变化，未请求关窗。";
        token.ThrowIfCancellationRequested();
        if (!requestClose()) return "游戏窗口已切换或有对话框，保留现场。";
        for (var attempt = 0; attempt < 15; attempt++)
        {
            await delay(token).ConfigureAwait(false);
            if (processExited?.Invoke() ?? inspect() != expected) return "本次启动的游戏进程已关闭。";
        }
        return "游戏未在 3 秒内关闭，保留现场并继续队列。";
    }

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32.dll")]
    private static extern nint GetLastActivePopup(nint hwnd);
    [DllImport("user32.dll")]
    private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
}

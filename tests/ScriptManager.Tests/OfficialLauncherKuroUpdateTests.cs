using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;
using Rect = System.Windows.Rect;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherKuroUpdateTests
{
    private static readonly Window Host = new(10, 20, 100, "launcher_main.exe");
    private static readonly Rect WindowBox = new(0, 0, 960, 576);
    private static readonly KuroAnchor Anchor = new(Host, 17, 125, new(730, 490, 190, 40));
    private static readonly KuroControl Selected = new(17, "s", "鸣潮", "launcher-sidebar-game-item is-selected",
        new(10, 90, 32, 32), true, true);
    private static readonly KuroControl Outer = new(17, "o", "更新", KuroMain, Anchor.Main, true, true);
    private static readonly KuroControl Title = new(17, "t", "提示", "", new(350, 224, 28, 16), false, true);
    private static readonly KuroControl Body = new(17, "b", KuroPrompt, "", new(350, 265, 245, 31), false, true);
    private static readonly KuroControl Inner = new(17, "i", "更新", KuroModal, new(528, 338, 85, 21), true, true);
    private static readonly KuroControl Start = Outer with { Name = "进入游戏" };
    private static readonly KuroControl Busy = Outer with { Name = "下载中", Enabled = false };
    private static KuroFrame Match(params KuroControl[] controls) => MatchKuro(Anchor, WindowBox, controls);
    private static readonly KuroFrame Prompt = Match(Selected, Outer, Title, Body, Inner);
    private static readonly KuroFrame Download = Match(Selected, Busy);
    private static readonly KuroFrame Enter = Match(Selected, Start);

    [Fact]
    public void OnlyVersionedPinnedAkiHostCanArmTheRecovery()
    {
        string Local(string name) => Path.GetFullPath(name);
        var profile = new OfficialLauncherProfile(Local("launcher.exe"), Local("Client-Win64-Shipping.exe"),
            Local("3.2.0.2/launcher_main.exe"), ["--game", "Aki"], StartButton: "进入游戏", UiLauncherSha256: new('a', 64));
        Assert.True(CanRecoverKuroUpdate("okww", profile));
        Assert.False(CanRecoverKuroUpdate("ok-nte", profile));
        Assert.False(CanRecoverKuroUpdate("okww", profile with { Arguments = ["--game", "other"] }));
        Assert.False(CanRecoverKuroUpdate("okww", profile with { UiLauncherSha256 = null }));
        Assert.False(CanRecoverKuroUpdate("okww", profile with { UiLauncherPath = Local("launcher.exe") }));
        Assert.False(CanRecoverKuroUpdate("okww", profile with { UpdateButton = "立即更新" }));
        var recovery = new KuroUpdate();
        recovery.Track(new(Step.Start, LauncherOwner: Host with { Created = 200 }) { Kuro = Anchor });
        Assert.Null(recovery.Anchor);
        recovery.Track(new(Step.Update));
        recovery.Track(new(Step.Start, LauncherOwner: Host) { Kuro = Anchor });
        Assert.Null(recovery.Anchor);
    }

    [Fact]
    public void ReplacedHostRendererDifferentForegroundOrAnySameSessionClientForbidsInput()
    {
        var image = Path.Combine("KRWebViewRuntime", "msedgewebview2.exe");
        Assert.True(SameKuroWindow(Anchor, Host, Host.Handle, Anchor.Created, image, true));
        Assert.False(SameKuroWindow(Anchor, Host, Host.Handle, Anchor.Created, image, false));
        Assert.False(SameKuroWindow(Anchor, Host, 21, Anchor.Created, image, true));
        Assert.False(SameKuroWindow(Anchor, Host with { Pid = 11 }, Host.Handle, Anchor.Created, image, true));
        Assert.False(SameKuroWindow(Anchor, Host with { Created = 101 }, Host.Handle, Anchor.Created, image, true));
        Assert.False(SameKuroWindow(Anchor, Host with { Handle = 21 }, 21, Anchor.Created, image, true));
        Assert.False(SameKuroWindow(Anchor, Host, Host.Handle, Anchor.Created + 1, image, true));
        Assert.False(SameKuroWindow(Anchor, Host, Host.Handle, Anchor.Created, "msedgewebview2.exe", true));
    }

    [Fact]
    public void ModalIsMatchedByExactTextAndOwnershipNeverByOrderOrOuterLabelAlone()
    {
        Assert.Equal(KuroPhase.Prompt, Prompt.Phase);
        Assert.Equal(Inner, Prompt.Target);
        Assert.Equal(Prompt, Match(Inner, Body, Selected, Title, Outer));
        Assert.Equal(KuroPhase.Download, Download.Phase);
        Assert.Equal(KuroPhase.Enter, Enter.Phase);
        foreach (var sample in new[]
        {
            Match(Selected, Outer), Match(Selected, Inner), Match(Outer, Title, Body, Inner),
            Match(Selected, Outer, Title, Body, Inner, Inner), Match(Selected, Outer, Title, Inner),
            Match(Selected, Outer, Title, Body with { Name = KuroPrompt[..^1] }, Inner),
            Match(Selected, Outer, Title, Body, Inner with { Enabled = false }),
            Match(Selected, Outer, Title, Body, Inner with { Box = Outer.Box }),
            Match(Selected, Outer, Title, Body, Inner with { Class = KuroMain }),
            Match(Selected, Outer, Title, Body, Inner with { Pid = 18 }),
            Match(Selected, Outer, Title, Body, Inner with { Name = "确定" }),
            Match(Selected with { Name = "其他游戏" }, Outer, Title, Body, Inner),
            Match(Selected, Selected, Outer, Title, Body, Inner),
            Match(Selected, Start, Title, Body, Inner), Match(Selected, Start with { Enabled = false }),
            Match(Selected, Start with { Box = Inner.Box }), Match(Selected, Start, Start),
            Match(Selected, Start, Busy), Match(Selected, Busy with { Box = Inner.Box })
        })
            Assert.Null(sample.Target);
    }

    private sealed class Run
    {
        internal readonly List<string> Calls = [];
        internal readonly KuroUpdate Recovery = new();
        internal Run() => Recovery.Track(new(Step.Start, LauncherOwner: Host) { Kuro = Anchor });
        internal Observation Feed(KuroFrame frame, KuroFrame? final = null, uint input = 1,
            uint? finalInput = null, Action? check = null, Window? client = null, bool callable = true)
        {
            return Recovery.Poll(last =>
            {
                var state = last ? final ?? frame : frame;
                return new(state, callable ? () => Calls.Add(last ? state.Target!.Id : "stale") : null,
                    last ? finalInput ?? input : input, last ? client : null);
            }, check ?? (() => { }), () => Calls.Add("origin"));
        }
        internal void Play(params KuroFrame[] frames)
        {
            foreach (var frame in frames) Feed(frame);
        }
    }

    [Fact]
    public async Task SameWindowModalThenObservedDownloadAuthorizesExactlyOneFreshStart()
    {
        var run = new Run();
        var frames = new Queue<KuroFrame>([Enter, Prompt, Prompt, Prompt, Download, Download, Enter, Enter, Enter]);
        var client = new Window(33, 77, 225, "Client-Win64-Shipping.exe");
        var started = false;
        var ready = 0;
        Observation Inspect()
        {
            if (!started)
                return new(Step.Start, () => run.Calls.Add("first"), LauncherOwner: Host) { Kuro = Anchor };
            if (frames.Count > 0) return run.Feed(frames.Dequeue());
            if (++ready > 2) throw new InvalidOperationException();
            return new(Step.Ready, Client: client);
        }
        var result = await WaitForClientAsync(Inspect, _ => Task.CompletedTask, _ => { }, CancellationToken.None,
            () => started = true);
        Assert.Equal(client, result);
        Assert.Equal(2, ready);
        Assert.Equal(["first", "i", "origin", "o"], run.Calls);
        Assert.Null(run.Recovery.Anchor);
    }

    [Fact]
    public void NoEvidenceOfAnUpdateMeansNoSecondStart()
    {
        var run = new Run();
        run.Play(Enter, Enter, Download, Enter, Enter, Prompt, Prompt, Prompt, Enter, Enter);
        Assert.Equal(["i"], run.Calls);
        var mainOnly = new Run();
        mainOnly.Play(Match(Selected, Outer), Match(Selected, Outer), Download, Enter, Enter);
        Assert.Empty(mainOnly.Calls);
    }

    [Theory]
    [InlineData("下载失败")]
    [InlineData("已暂停")]
    [InlineData("暂停下载")]
    [InlineData("重试")]
    [InlineData("购买")]
    [InlineData("确认支付")]
    [InlineData("重新登录")]
    [InlineData("同意")]
    [InlineData("确认")]
    [InlineData("维护中")]
    public void FailedOrConflictingUpdatesCannotRetry(string reason)
    {
        var run = new Run();
        run.Play(Prompt, Prompt, Download, Match(Selected, Start, Start, Inner with { Name = reason }), Enter, Enter);
        Assert.Equal(["i"], run.Calls);
        Assert.Null(run.Recovery.Anchor);
    }

    [Fact]
    public void ClientAppearingOrLosingForegroundAtTheLastReadDisarmsTheFollowup()
    {
        var client = new Window(33, 77, 225, "Client-Win64-Shipping.exe");
        var run = new Run();
        run.Play(Prompt, Prompt, Download, Enter);
        Assert.Equal(client, run.Feed(Enter, client: client).Client);
        run.Play(Enter, Enter);
        Assert.Equal(["i"], run.Calls);
        var lost = new Run();
        lost.Play(Prompt);
        lost.Feed(Prompt, new(KuroPhase.Stop));
        lost.Play(Prompt, Prompt, Download, Enter, Enter);
        Assert.Empty(lost.Calls);
    }

    [Fact]
    public void DuplicateProgressOrAnotherModalCannotRearmTheStart()
    {
        var run = new Run();
        run.Play(Prompt, Prompt, Match(Selected, Busy, Busy), Enter, Enter);
        Assert.Equal(["i"], run.Calls);
        run.Play(Download, Prompt, Prompt, Enter, Enter);
        Assert.Equal(["i"], run.Calls);
        Assert.Null(run.Recovery.Anchor);
    }

    [Fact]
    public void ChangedTargetInputMissingInvokeOrCancellationCannotCommit()
    {
        var run = new Run();
        run.Play(Prompt);
        run.Feed(Prompt, Prompt with { Target = Inner with { Id = "new" } });
        run.Play(Prompt);
        run.Feed(Prompt, finalInput: 7);
        run.Play(Prompt);
        run.Feed(Prompt, callable: false);
        run.Play(Prompt);
        var checks = 0;
        Assert.Throws<OperationCanceledException>(() => run.Feed(Prompt, check: () =>
        {
            if (++checks == 4) throw new OperationCanceledException();
        }));
        Assert.Empty(run.Calls);
    }

    [Theory]
    [InlineData(false, "entry")]
    [InlineData(true, "update")]
    public void EntryDiagnosticUsesOnlyTheOriginalAction(bool update, string code)
    {
        var trace = new KuroUpdate();
        int sent = 0;
        var entry = trace.Observe(new(update ? Step.Update : Step.Start, () => sent++, LauncherOwner: Host)
            { Kuro = Anchor }, false);
        Assert.Equal("[WW stage=no-call client=unseen]", trace.Snapshot);
        entry.Invoke!();
        Assert.Equal($"[WW stage={code}-returned client=unseen]", trace.Snapshot);
        Assert.Equal(1, sent);
        trace.Observe(new(Step.Wait) { ClientRunning = true }, true);
        trace.Observe(new(Step.Wait), true);
        Assert.EndsWith("client=process]", trace.Snapshot);
        trace.Seen(new(1, 2, 3, "private client"), true);
        trace.Seen(null, true);
        Assert.Equal($"[WW stage={code}-returned client=window]", trace.Snapshot);
    }

    [Fact]
    public void AnEntryExceptionPreservesTheOriginalFailure()
    {
        var progress = new KuroUpdate();
        var failure = new IOException("private detail");
        var state = progress.Observe(new(Step.Start, () => throw failure, LauncherOwner: Host), false);
        Assert.Same(failure, Assert.Throws<IOException>(state.Invoke!));
        Assert.Equal("[WW stage=entry-threw client=unseen]", progress.Snapshot);
    }

    [Fact]
    public async Task AnExpiredWaitDoesNotWaitForALateProviderOrRewriteItsSnapshot()
    {
        var trace = new KuroUpdate();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        using var resume = new ManualResetEventSlim();
        var state = trace.Observe(new(Step.Start, () =>
        {
            entered.SetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        }, LauncherOwner: Host), false);
        var wait = ObserveWithDeadlineAsync(() =>
        {
            state.Invoke!();
            returned.SetResult();
            return Task.FromResult(Host);
        }, stop.Token);
        string snapshot;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
            snapshot = trace.Snapshot;
        }
        finally { resume.Set(); }
        await returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("[WW stage=entry-pending client=unseen]", snapshot);
        Assert.Equal("[WW stage=entry-returned client=unseen]", trace.Snapshot);
    }

    [Theory]
    [InlineData(false, false, "modal-uia-miss")]
    [InlineData(false, true, "modal-root-miss")]
    [InlineData(true, false, "reentry-uia-miss")]
    [InlineData(true, true, "reentry-root-miss")]
    public void ARejectedUpdateTargetNeverGrantsInput(bool reentry, bool root, string code)
    {
        var run = new Run();
        if (reentry) run.Play(Prompt, Prompt, Download);
        var frame = reentry ? Enter : Prompt;
        run.Feed(frame);
        run.Recovery.Poll(final =>
        {
            if (!final) return new(frame, Input: 1);
            run.Recovery.PointMiss(frame.Phase, root);
            return new(new(KuroPhase.Stop));
        }, () => { }, () => throw new InvalidOperationException());
        Assert.Null(run.Recovery.Anchor);
        Assert.Equal(reentry ? 1 : 0, run.Calls.Count);
        Assert.Equal($"[WW stage={code} client=unknown]", run.Recovery.Snapshot);
    }

    [Fact]
    public void AnObservedUpdateAndDownloadRetainTheOriginalSingleReentry()
    {
        var run = new Run();
        run.Play(Prompt, Prompt);
        Assert.Contains("stage=modal-returned", run.Recovery.Snapshot);
        run.Play(Download, Enter, Enter, Enter);
        Assert.Contains("stage=reentry-returned", run.Recovery.Snapshot);
        Assert.Equal(["i", "origin", "o"], run.Calls);
    }

    [Fact]
    public async Task AReusedKuroWindowMustActuallyRestoreBeforeReturningEnterAndHandingOffAHotpatch()
    {
        // No test event can advance a minimized window or manufacture a game before the action.
        int poll = 0, update = 0, restore = 0, start = 0, root = 0, progress = 0;
        bool minimized = false, started = false;
        var trace = new KuroUpdate
        {
            Probe = () => KuroPresence.Absent,
            CanRestore = h => h == Host && minimized
        };
        var game = new Window(30, 31, 130, "client");
        var relay = new StartupRelay(21, 120, "relay");
        var next = new Window(40, 41, 170, game.Image);
        Observation Inspect()
        {
            Assert.True(++poll < 18, "the launcher never recovered");
            Observation Busy() => new(Step.Wait, LauncherOwner: Host) { SilverWait = SilverStage.Update };
            Observation Gap() => new(Step.Launch, () => root++);
            Observation Read()
            {
                if (poll == 1) return Busy(); // Checking, not an Update request.
                if (poll == 2 || poll == 5) return Gap();
                if (update == 0) return new(Step.Update, () => update++, LauncherOwner: Host);
                if (progress++ == 0) { minimized = true; return Busy(); }
                if (minimized) return new(Step.Restore, () => { restore++; minimized = false; }, LauncherOwner: Host);
                if (start == 0) return new(Step.Start, () => start++, LauncherOwner: Host) { Kuro = Anchor };
                return new(Step.Ready, Client: game);
            }
            return trace.Observe(Read(), started);
        }
        var accepted = await WaitForClientAsync(Inspect, _ => Task.CompletedTask, _ => { }, default,
            started: () => started = true);
        Assert.Equal((1, 1, 1, 0), (update, restore, start, root));
        Assert.Equal(game, accepted);
        Assert.Null(trace.Anchor); // The first real update precludes a second modal update.
        int checks = 0;
        var verified = await VerifyStartupAsync(accepted, relay, new(0, "OK_MANAGER_RESTART 160 40 170 41", ""),
            200, () => next, (window, old) =>
            {
                Assert.Equal(next, window);
                Assert.Equal(game.Pid, old);
                checks++;
                return relay;
            }, _ => Task.CompletedTask, default);
        Assert.Equal(next, verified);
        Assert.Equal(2, checks);
        Assert.Equal((1, 1, 1, 0), (update, restore, start, root));
    }

    [Fact]
    public void AGenericBusyLabelDoesNotConsumeEitherFirstActionOrTheModalAnchor()
    {
        var trace = new KuroUpdate();
        trace.Observe(new(Step.Wait, LauncherOwner: Host) { SilverWait = SilverStage.Update }, false);
        Assert.Null(trace.Observe(new(Step.Launch, () => { }), false).Invoke);
        Assert.Null(trace.Observe(new(Step.Select, () => { }), false).Invoke);
        var start = trace.Observe(new(Step.Start, () => { }, LauncherOwner: Host) { Kuro = Anchor }, false);
        Assert.NotNull(start.Invoke);
        Assert.Equal(Anchor, trace.Anchor);
    }

    [Fact]
    public void OnlyTheOriginalVerifiedMinimizedWindowCanRestoreAfterUpdate()
    {
        var trace = new KuroUpdate { CanRestore = _ => true };
        trace.Observe(new(Step.Update, () => { }, LauncherOwner: Host), false).Invoke!();
        foreach (var other in new Window?[]
            { null, Host with { Pid = 501 }, Host with { Created = 502 }, Host with { Handle = 503 }, Host with { Image = "other" } })
            Assert.Null(trace.Observe(new(Step.Restore, () => { }, LauncherOwner: other), false).Invoke);
        Assert.NotNull(trace.Observe(new(Step.Restore, () => { }, LauncherOwner: Host), false).Invoke);
        var hidden = new KuroUpdate { CanRestore = _ => false };
        Assert.Null(hidden.Observe(new(Step.Restore, () => { }, LauncherOwner: Host), false).Invoke);
    }

    [Theory]
    [InlineData("session")]
    [InlineData("access")]
    [InlineData("unreadable")]
    [InlineData("same-name")]
    [InlineData("relay-only")]
    public async Task UncertainProcessDefersThisPollWithoutSpendingTheFirstUpdate(string reason)
    {
        const string expected = @"C:\game\Client-Win64-Shipping.exe";
        IEnumerable<string?> Uncertain() => reason switch
        {
            "session" => throw new InvalidOperationException(),
            "access" => throw new System.ComponentModel.Win32Exception(),
            "unreadable" => [null],
            "same-name" => [@"C:\elsewhere\Client-Win64-Shipping.exe"],
            _ => [@"C:\game\Wuthering Waves.exe"]
        };
        int poll = 0, update = 0, start = 0;
        var trace = new KuroUpdate { Probe = () => ClassifyKuroClient(expected, poll < 4 ? Uncertain : () => []) };
        var client = new Window(40, 41, 50, expected);
        bool started = false;
        Observation Inspect()
        {
            Assert.True(++poll < 11);
            var result = trace.Observe(update == 0 ? new(Step.Update, () => update++, LauncherOwner: Host) :
                start == 0 ? new(Step.Start, () => start++, LauncherOwner: Host) : new(Step.Ready, Client: client), started);
            if (poll < 4)
            {
                Assert.Equal(Step.Wait, result.Step);
                Assert.Null(result.Invoke);
                Assert.False(result.ClientRunning);
                Assert.Equal("[WW stage=no-call client=unknown]", trace.Snapshot);
            }
            return result;
        }
        var game = await WaitForClientAsync(Inspect, _ => Task.CompletedTask, _ => { }, default, () => started = true);
        Assert.Equal(client, game);
        Assert.Equal((1, 1), (update, start));
    }

    [Fact]
    public void AConfirmedBoundProcessCannotAuthorizeAnotherRequestEvenAfterItDisappears()
    {
        const string path = @"C:\game\Client-Win64-Shipping.exe";
        var first = true;
        var trace = new KuroUpdate { Probe = () => ClassifyKuroClient(path,
            () => first ? [null, path.ToLowerInvariant()] : []) };
        Assert.True(trace.Observe(new(Step.Start, () => { }, LauncherOwner: Host), false).ClientRunning);
        Assert.Contains("client=process", trace.Snapshot);
        first = false;
        foreach (var step in new[] { Step.Launch, Step.Restore, Step.Select, Step.Update, Step.Start })
            Assert.Null(trace.Observe(new(step, () => { }, LauncherOwner: Host), false).Invoke);
        Assert.Contains("client=process", trace.Snapshot);
    }

    private sealed class KuroClock : TimeProvider
    {
        internal DateTimeOffset Now = new(new DateTime(2027, 1, 2, 3, 59, 59, DateTimeKind.Local));
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task CancelAndDayResetDuringAProcessReadBlockTheAction(bool stop, bool restore)
    {
        using var cancel = new CancellationTokenSource();
        var clock = new KuroClock();
        var day = new ScriptManager.Core.Models.ProjectGameDay(new(2027, 1, 1), 4, clock);
        int sent = 0;
        var trace = new KuroUpdate
        {
            CanRestore = h => h == Host,
            Probe = () =>
            {
                if (stop) cancel.Cancel();
                else clock.Now = clock.Now.AddSeconds(2);
                return KuroPresence.Absent;
            }
        };
        trace.Observe(new(Step.Wait, LauncherOwner: Host) { SilverWait = SilverStage.Update }, false);
        Task Run() => WaitForClientAsync(() => trace.Observe(new(restore ? Step.Restore : Step.Update,
            () => sent++, LauncherOwner: Host), false), _ => throw new Exception(), _ => { }, cancel.Token,
            requestedDay: day);
        if (stop) await Assert.ThrowsAnyAsync<OperationCanceledException>(Run);
        else await Assert.ThrowsAsync<InvalidOperationException>(Run);
        Assert.Equal(0, sent);
    }
}

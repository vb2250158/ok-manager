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
}

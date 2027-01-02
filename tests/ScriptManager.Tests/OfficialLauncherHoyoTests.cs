using Rect = System.Windows.Rect;
using System.Text.Json;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherHoyoTests
{
    private static readonly OfficialLauncherProfile Profile = new(
        Path.GetFullPath("fixture/launcher.exe"), Path.GetFullPath("fixture/ZenlessZoneZero.exe"),
        Path.GetFullPath("fixture/version/HYP.exe"), ["--game=nap_cn"], SelectedGame: "绝区零",
        MatchHoyoButtonPair: true);
    private static readonly Window Host = new(42, 50, 65, Profile.UiLauncherPath!);
    private static readonly HoyoButton First = new(42, "42.51.4.-31", "42.51.4.-28", "42.51.4.-6", "绝区零",
        new Rect(3339, 1889, 282, 84));
    private static readonly HoyoButton Second = First with { Runtime = "42.51.4.-32" };

    [Fact]
    public void ExistingBindingsMustExplicitlyTargetTheCurrentHoyoHostAndPage()
    {
        var old = JsonSerializer.Serialize(new
        {
            Profile.LauncherPath, Profile.ClientPath, Profile.SelectedGame, Profile.Arguments, Profile.UiLauncherPath
        }, AgentMessage.JsonOptions);
        var original = JsonSerializer.Deserialize<OfficialLauncherProfile>(old, AgentMessage.JsonOptions)!;
        Assert.Null(Validate("zzz-od", original));
        Assert.False(original.MatchHoyoButtonPair);
        Assert.Null(MatchHoyoPair(original, Host, First, Second));
        var enabled = JsonSerializer.Serialize(Profile, AgentMessage.JsonOptions);
        Assert.Contains("\"matchHoyoButtonPair\":true", enabled);
        var bound = JsonSerializer.Deserialize<OfficialLauncherProfile>(enabled, AgentMessage.JsonOptions)!;
        Assert.Null(MatchHoyoPair(bound with { UiLauncherPath = original.LauncherPath },
            Host with { Image = original.LauncherPath }, First, Second));
        Assert.NotNull(MatchHoyoPair(bound, Host, First, Second));
        Assert.Null(MatchHoyoPair(bound with { SelectedGame = null }, Host, First, Second));
        Assert.Null(MatchHoyoPair(bound with { MatchHoyoButtonPair = false }, Host, First, Second));
    }

    [Theory]
    [InlineData("绝区零", "nap_cn")]
    [InlineData("崩坏：星穹铁道", "hkrpg_cn")]
    public void OnlyTheTargetDocumentMayMergeSiblingButtons(string selected, string route)
    {
        var address = "https://hyp-api.mihoyo.com/hypfe/index.html?locale=zh-cn#/" + route + "?source=launcher";
        Assert.True(IsGamePage(selected, address));
        var other = selected == "绝区零" ? "崩坏：星穹铁道" : "绝区零";
        Assert.False(IsGamePage(other, address));
        var first = First with { Page = selected };
        var second = Second with { Page = selected };
        Assert.NotNull(MatchHoyoPair(Profile with { SelectedGame = selected }, Host, first, second));
        Assert.Null(MatchHoyoPair(Profile with { SelectedGame = other }, Host, first, second));
    }

    [Fact]
    public void SameTextOrSamePositionIsInsufficient()
    {
        Assert.Null(MatchHoyoPair(Profile with { MatchHoyoButtonPair = false }, Host, First, Second));
        Assert.Null(MatchHoyoPair(Profile with { StartButton = "启动" }, Host, First, Second));
        Assert.Null(MatchHoyoPair(Profile, Host with { Image = Profile.LauncherPath }, First, Second));
        Assert.Null(MatchHoyoPair(Profile, Host with { Pid = 99 }, First, Second));
        Assert.Null(MatchHoyoPair(Profile, Host, First, First));
        Assert.Null(MatchHoyoPair(Profile, Host, null, Second));
        foreach (var other in new[] { Second with { Document = "elsewhere" }, Second with { Group = "other" },
            Second with { Page = "崩坏：星穹铁道" }, Second with { Pid = 77 }, Second with { Runtime = "" },
            Second with { Bounds = new Rect(3340, 1889, 282, 84) } })
            Assert.Null(MatchHoyoPair(Profile, Host, First, other));
        static void Never() => throw new InvalidOperationException();
        Assert.Null(ChooseAction(true, false, [], [], [Never, Never]).Invoke);
        Assert.Null(ChooseAction(true, false, [], [Never], [Never, Never]).Invoke);
    }

    [Theory]
    [InlineData("unchanged", 1)]
    [InlineData("reload", 2)]
    [InlineData("moved", 2)]
    [InlineData("other-window", 2)]
    public async Task RecheckTheSameWindowAndPairBeforeInvokingOnce(string change, int expectedTick)
    {
        var pair = Assert.IsType<HoyoPair>(MatchHoyoPair(Profile, Host, First, Second));
        var prior = change switch
        {
            "reload" => pair with { Second = "42.51.4.-33" },
            "moved" => pair with { First = First with { Bounds = new Rect(3338, 1889, 282, 84) } },
            "other-window" => pair with { Host = Host with { Handle = 60 } },
            _ => pair
        };
        int ticks = 0, invokes = 0;
        var client = new Window(70, 80, 90, Profile.ClientPath);
        var actual = await WaitForClientAsync(
            () => ticks < 6 ? new(Step.Start, () => { Assert.Equal(expectedTick, ticks); invokes++; },
                Pair: ticks == 0 ? prior : pair) : new(Step.Ready, Client: client),
            _ => { Assert.True(++ticks <= 7); return Task.CompletedTask; }, _ => { }, default);
        Assert.Equal(client, actual);
        Assert.Equal(1, invokes);
    }

    private static HoyoButton[] MirroredButtons()
    {
        var document = new Rect(960, 459, 2847, 1604);
        var primary = First with { DocumentBounds = document, Pane = "42.63" };
        var mirror = primary with { Document = "42.63.4.0.-1.0", Group = "42.63.4.0.-1.0.2.0.0" };
        return [primary, primary with { Runtime = Second.Runtime },
            mirror with { Runtime = mirror.Group + ".0" }, mirror with { Runtime = mirror.Group + ".1" }];
    }

    [Fact]
    public void AChromiumTitleNeverIdentifiesAGameWithoutBothRoutedDocuments()
    {
        const string rail = "崩坏：星穹铁道";
        const string title = "Chrome Legacy Window";
        const string address = "https://hyp-api.mihoyo.com/hypfe/index.html?lang=zh-cn#/hkrpg_cn";
        Assert.True(ForeignHoyoDocument(rail, title));
        Assert.True(IsRailDocument(rail, title, address, 51));
        Assert.True(IsRailDocument(rail, title, address.Replace("lang=zh-cn", "text=%E6%98%9F%E9%93%81"), 51));
        Assert.True(IsRailDocument(rail, title, address.Replace("zh-cn", "zh%2Dcn"), 51));
        Assert.True(IsRailDocument(rail, "", address.Replace("lang=zh-cn", "theme=dark&game=hkrpg_cn"), 0));
        Assert.False(IsRailDocument("绝区零", title, address.Replace("hkrpg_cn", "nap_cn"), 51));
        Assert.False(IsRailDocument(rail, title, null, 51));
        Assert.False(IsRailDocument(rail, title, rail, 51));
        Assert.False(IsRailDocument(rail, title + " ", address, 51));
        Assert.False(IsRailDocument(rail, title.ToLowerInvariant(), address, 51));
        Assert.False(IsRailDocument(rail, title, address, 0));
        Assert.False(IsRailDocument(rail, "", address, 51));

        var buttons = MirroredButtons().Select(b => b with { Page = rail }).ToArray();
        var pair = Assert.IsType<HoyoPair>(MatchHoyoButtons(Profile with { SelectedGame = rail }, Host, buttons));
        var native = new HoyoDocument(buttons[0].Document, Host.Pid, 51);
        var mirror = new HoyoDocument(buttons[2].Document, Host.Pid, 0);
        Assert.True(MatchesRailDocuments(pair, native, mirror));
        Assert.True(MatchesRailDocuments(pair, native with { Handle = (int)Host.Handle }, mirror));
        Assert.False(MatchesRailDocuments(pair, native, null));
        Assert.False(MatchesRailDocuments(pair with { Mirror = null }, native, mirror));
        Assert.False(MatchesRailDocuments(pair, native with { Id = "unrelated" }, mirror));
        Assert.False(MatchesRailDocuments(pair, native, mirror with { Id = native.Id }));
        Assert.False(MatchesRailDocuments(pair, native, mirror with { Pid = Host.Pid + 1 }));
        Assert.False(MatchesRailDocuments(pair, native, mirror with { Handle = 51 }));
    }

    [Theory]
    [InlineData("https://hyp-api.mihoyo.com/hypfe/index.html#/nap_cn")]
    [InlineData("https://hyp-api.mihoyo.com/hypfe/index.html#/hkrpg_cn?game=nap_cn")]
    [InlineData("https://hyp-api.mihoyo.com/hypfe/index.html#/hkr%70g_cn")]
    [InlineData("https://hyp-api.mihoyo.com/else/../hypfe/index.html#/hkrpg_cn")]
    [InlineData("https://hyp-api.mihoyo.com:443/hypfe/index.html#/hkrpg_cn")]
    [InlineData("https://hyp-api.mihoyo.com/hypfe/index.html?game=nap_cn#/hkrpg_cn")]
    [InlineData("https://hyp-api.mihoyo.com/hypfe/index.html?game=hkrpg_cn&gameBiz=nap_cn#/hkrpg_cn")]
    [InlineData("https://hyp-api.mihoyo.com/hypfe/index.html?g%61me=hkrpg_cn#/hkrpg_cn")]
    [InlineData("https://hyp-api.mihoyo.com/hypfe/index.html?game_id=%6Eap_cn#/hkrpg_cn")]
    [InlineData("https://hyp-api.mihoyo.com/hypfe/index.html?redirect_uri=login#/hkrpg_cn")]
    [InlineData("https://hyp-api.mihoyo.com/hypfe/index.html?theme=%252fnap_cn#/hkrpg_cn")]
    [InlineData("https://hyp-api.mihoyo.com/hypfe/index.html?text=bad%2G#/hkrpg_cn")]
    [InlineData("https://hyp-api.mihoyo.com/hypfe/index.html?GaMe=hkrpg_cn&game=hkrpg_cn#/hkrpg_cn")]
    public void ARedirectOrConflictingGameDisqualifiesEitherDocument(string value)
    {
        Assert.False(IsRailDocument("崩坏：星穹铁道", "Chrome Legacy Window", value, 51));
        Assert.False(IsRailDocument("崩坏：星穹铁道", "", value, 0));
    }

    [Fact]
    public async Task OneNativeDocumentAndItsAccessibilityMirrorInvokeOnlyOnce()
    {
        var buttons = MirroredButtons();
        var pair = Assert.IsType<HoyoPair>(MatchHoyoButtons(Profile, Host, buttons));
        Assert.NotNull(pair.Mirror);
        int ticks = 0, calls = 0;
        var client = new Window(70, 80, 90, Profile.ClientPath);
        await WaitForClientAsync(() => ticks < 5
                ? new(Step.Start, () => { Assert.Equal(1, ticks); calls++; }, Pair: MatchHoyoButtons(Profile, Host, buttons))
                : new(Step.Ready, Client: client),
            _ => { Assert.True(++ticks <= 6); return Task.CompletedTask; }, _ => { }, default);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void DifferentDocumentsCannotMasqueradeAsTheSamePage()
    {
        var b = MirroredButtons();
        Assert.Null(MatchHoyoButtons(Profile, Host, b[..3]));
        Assert.Null(MatchHoyoButtons(Profile, Host, [.. b, b[0]]));
        Assert.Null(MatchHoyoButtons(Profile, Host, [b[0], b[1], b[2], null]));
        Assert.Null(MatchHoyoButtons(Profile, Host, [b[0], b[1], b[0], b[1]]));
        Assert.Null(MatchHoyoButtons(Profile, Host, [b[0], b[1], b[2] with { Runtime = b[0].Runtime }, b[3]]));
        foreach (var altered in new[] { b[2] with { Group = b[0].Group }, b[2] with { Document = b[0].Document },
            b[2] with { Page = "崩坏：星穹铁道" }, b[2] with { Pane = "42.100" }, b[2] with { Pane = null },
            b[2] with { DocumentBounds = new Rect(960, 460, 2847, 1604) },
            b[2] with { Bounds = new Rect(3340, 1889, 282, 84) } })
            Assert.Null(MatchHoyoButtons(Profile, Host, [b[0], b[1], altered, altered with { Runtime = b[3].Runtime }]));
    }

    [Fact]
    public async Task ContinuousChangeNeverClicksOrBlocksCancellation()
    {
        using var cancel = new CancellationTokenSource();
        int ticks = 0, calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(
            () => new(Step.Start, () => calls++, Pair: new(Host, First, "node-" + ticks)),
            _ => { if (++ticks == 4) cancel.Cancel(); return Task.CompletedTask; }, _ => { }, cancel.Token));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlowProviderCannotHoldTheQueueOrDispatchAfterTimeout(bool insideInvoke)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        var pair = MatchHoyoButtons(Profile, Host, MirroredButtons());
        int samples = 0, clicks = 0, handedOff = 0;
        void Block()
        {
            entered.TrySetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        }
        Observation Inspect()
        {
            if (++samples == 2 && !insideInvoke) Block();
            return new(Step.Start, () =>
            {
                clicks++;
                if (insideInvoke) Block();
            }, LauncherOwner: Host, Pair: pair);
        }
        var pending = ObserveWithDeadlineAsync(async () =>
        {
            try
            {
                return await WaitForClientAsync(Inspect, _ => Task.CompletedTask, _ => { }, stop.Token,
                    () => handedOff++);
            }
            finally { left.TrySetResult(); }
        }, stop.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(4));
            stop.CancelAfter(TimeSpan.FromMilliseconds(20));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(3)));
            var next = new Window(900, 300, 200, "other");
            Assert.Equal(next, await ObserveWithDeadlineAsync(() => WaitForClientAsync(
                () => new(Step.Ready, Client: next), _ => Task.CompletedTask, _ => { }, default), default)
                .WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.False(left.Task.IsCompleted);
        }
        finally { resume.Set(); }
        await left.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(insideInvoke ? 1 : 0, clicks);
        Assert.Equal(0, handedOff);
    }

    [Fact]
    public async Task CancellationBetweenValidationAndInvokePreventsThePress()
    {
        using var stop = new CancellationTokenSource();
        var pair = MatchHoyoButtons(Profile, Host, MirroredButtons());
        var clicks = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(
            () => new(Step.Start, () => clicks++, LauncherOwner: Host, Pair: pair),
            _ => Task.CompletedTask, _ => { }, stop.Token, starting: _ => stop.Cancel()));
        Assert.Equal(0, clicks);
    }
}

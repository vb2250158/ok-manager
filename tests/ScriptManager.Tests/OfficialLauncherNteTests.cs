using ScriptManager.Core.Services;
using ScriptManager.Core.Localization;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherNteTests
{
    private static readonly OfficialLauncherProfile Profile = new(
        Path.GetFullPath("game/NTELauncher.exe"), Path.GetFullPath("game/client/HTGame.exe"),
        Path.GetFullPath("game/launcher/NTEGame.exe"), UiLauncherSha256: new string('a', 64));
    private static readonly Window Host = new(17, 18, 19, Profile.UiLauncherPath!);
    private static readonly NteControl Button = new(17, 0, "B", 50000, new(101, 200, 301, 60), true, false, "开始游戏");
    private static readonly NteControl Label = new(17, 0, "T", 50020, new(158, 200, 200, 60), true, false, "开始游戏");
    private static NtePair? Read() => MatchNtePair(Host, Button, Label, true, true, true);

    [Fact]
    public void OnlyPinnedNteUsesTheNewRoute()
    {
        Assert.True(RequiresNtePair(Profile));
        Assert.True(IsNteHost(Profile, Host));
        Assert.False(IsNteHost(Profile, Host with { Image = Profile.LauncherPath }));
        Assert.False(RequiresNtePair(Profile with { UiLauncherSha256 = null }));
        Assert.False(RequiresNtePair(Profile with { UiLauncherPath = Profile.LauncherPath }));
        Assert.False(RequiresNtePair(Profile with { ClientPath = Profile.LauncherPath }));
        Assert.Equal(Step.Start, ChooseAction(true, false, [], [], [() => { }]).Step);
        Assert.Equal(Step.Update, ChooseAction(true, false, [], [() => { }], []).Step);
        Assert.Equal(Step.Wait, ChooseAction(true, false, [], [], [() => { }, () => { }]).Step);
    }

    [Fact]
    public void OnlyVisibleDirectChildrenInTheSameWindowCanFormAPair()
    {
        Assert.NotNull(Read());
        Assert.Null(MatchNtePair(Host, Button, Label, false, true, true));
        Assert.Null(MatchNtePair(Host, Button, Label, true, false, true));
        Assert.Null(MatchNtePair(Host, Button, Label, true, true, false));
        foreach (var other in new[] { Label with { Pid = 43 }, Label with { Hwnd = 44 }, Label with { Id = "" },
                     Label with { Type = 50000 }, Label with { Id = Button.Id }, Label with { Name = "更新" },
                     Label with { Enabled = false }, Label with { Hidden = true },
                     Label with { Bounds = new(159, 200, 300, 60) }, Label with { Bounds = new(301, 210, 50, 30) } })
            Assert.Null(MatchNtePair(Host, Button, other, true, true, true));
        Assert.Null(MatchNtePair(Host, Button with { Enabled = false }, Label, true, true, true));
        Assert.Null(MatchNtePair(Host, Button with { Hidden = true }, Label, true, true, true));
    }

    [Fact]
    public void PassiveInformationIsNotAnUpdateOrAnExtraAction()
    {
        Assert.False(NteConflict(50020, "当前版本 2.1.0", false));
        Assert.False(NteConflict(50020, "活动公告", false));
        Assert.False(NteConflict(50020, "更新公告", false));
        Assert.False(NteConflict(50000, "", true));
        Assert.True(NteConflict(50020, "更多", true));
        Assert.True(NteConflict(50000, "确定", true));
        Assert.True(NteConflict(50032, "", false));
        Assert.Equal(Step.Wait, ChooseNteAction(Host, 2, 2, 0, false, Read, [Label.Bounds]).Step);
        Assert.Equal(Step.Wait, ChooseNteAction(Host, 2, 2, 0, false, Read, [System.Windows.Rect.Empty]).Step);
        Assert.Equal(Step.Start, ChooseNteAction(Host, 2, 2, 0, false, Read, [new(20, 10, 30, 40)]).Step);
        foreach (var prompt in new[] { "正在更新", "下载中", "修复", "验证码", "支付", "登录", "确认", "同意协议" })
            Assert.True(NteConflict(50020, prompt, false));
    }

    [Theory]
    [InlineData(0, 0, 0, false)]
    [InlineData(1, 1, 0, false)]
    [InlineData(2, 1, 0, false)]
    [InlineData(3, 2, 0, false)]
    [InlineData(2, 2, 0, true)]
    [InlineData(2, 2, 1, false)]
    public void AmbiguousOrPartialControlsDoNotConsumeStart(int candidates, int available, int updates, bool conflict)
    {
        var state = ChooseNteAction(Host, candidates, available, updates, conflict, Read);
        Assert.Equal(Step.Wait, state.Step);
        Assert.NotEmpty(state.Reason);
        Assert.Null(state.Invoke);
        Assert.Null(state.Nte);
    }

    [Fact]
    public async Task WaitForBothControlsThenClickOnceOnlyAndRecheckTheRealClient()
    {
        var step = ChooseNteAction(Host, 2, 2, 0, false, Read);
        Assert.Equal(Step.Start, step.Step);
        Assert.Null(step.Invoke);
        var target = Assert.IsType<NtePair>(step.Nte).Target(Profile, Host);
        Assert.Equal((252, 230), target.Center);
        var client = new Window(8, 9, 10, Profile.ClientPath);
        int clicks = 0, releases = 0, frames = 0;
        Observation Next() => ++frames switch
        {
            1 or 2 => ChooseNteAction(Host, 1, 1, 0, false, Read),
            3 or 4 => step with
            {
                Invoke = () => ClickVerifiedSilver(target, () => target, _ => { }, (_, _) => { },
                    () => target.Center, () => clicks++, () => releases++, default)
            },
            5 => new(Step.Ready, Client: client with { Handle = 5 }),
            _ => new(Step.Ready, Client: client)
        };
        Assert.Equal(client, await WaitForClientAsync(Next, _ => Task.CompletedTask, _ => { }, default));
        Assert.Equal((7, 1, 1), (frames, clicks, releases));
    }

    [Fact]
    public async Task HalfTreeTimesOutWithoutSendingAnything()
    {
        using var cts = new CancellationTokenSource();
        int dispatches = 0;
        string? reason = null;
        var partial = ChooseNteAction(Host, 1, 1, 0, false, Read);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            WaitForClientAsync(() => partial, _ => { cts.Cancel(); return Task.CompletedTask; },
                status => reason = status, cts.Token, () => dispatches++));
        Assert.Equal(partial.Reason, reason);
        Assert.Equal(0, dispatches);
    }

    [Theory]
    [InlineData(AppLanguage.ZhHans, "可安全点击", "未等到异环游戏窗口", "核对官方版本", "超时，已跳过此项。")]
    [InlineData(AppLanguage.ZhHant, "可安全點選", "未等到異環遊戲視窗", "核對官方版本", "逾時，已略過此項。")]
    [InlineData(AppLanguage.En, "safe to click", "NTE game window", "Verify the official version", "timed out. Skipped this task.")]
    public async Task TimeoutUsesCompletedActionAndOneLanguage(AppLanguage language, string button, string client,
        string version, string suffix)
    {
        var ready = ChooseNteAction(Host, 2, 2, 0, false, Read);
        Assert.Equal(Loc.Get("NTE_Changed"), ready.Reason);
        foreach (var complete in new[] { false, true })
        {
            bool started = false;
            string? status = null;
            var action = ready with { Invoke = () =>
            {
                Assert.Equal(Loc.Get("NTE_Changed"), status);
                if (!complete) throw new OperationCanceledException();
            }};
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                WaitForClientAsync(() => action, _ => throw new OperationCanceledException(),
                    value => status = value, default, () => started = true));
            Assert.Equal(complete, started);
            var message = NteTimeout(Profile, started, language);
            Assert.Contains(complete ? client : button, message);
            Assert.DoesNotContain(complete ? button : client, message);
            Assert.EndsWith(suffix, message);
        }
        var mismatch = NteTimeout(Profile with { UiLauncherSha256 = "bad" }, false, language);
        Assert.Contains(version, mismatch);
        Assert.EndsWith(suffix, mismatch);
    }

    [Fact]
    public async Task UserStopNeverBecomesAnNteTimeout()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PrepareHelperAsync("ok-nte", Profile, new() { FileName = "helper.exe" }, stop.Token));
    }

    [Fact]
    public async Task AHiddenUpdatingWindowCannotReopenTheLauncherAndAReplacementMustRequalify()
    {
        var next = Host with { Pid = 28, Handle = 29, Created = 30 };
        Assert.True(IsNteHost(Profile, next));
        Assert.Null(MatchNtePair(next, Button, Label, true, true, true));
        var pair = MatchNtePair(next, Button with { Pid = next.Pid }, Label with { Pid = next.Pid }, true, true, true);
        var ready = ChooseNteAction(next, 2, 2, 0, false, () => pair);
        Assert.Equal(Step.Start, ready.Step);
        var actions = new List<string>();
        var progress = new NteProgress();
        var client = new Window(9, 10, 11, Profile.ClientPath);
        int frame = 0;
        Observation ReadFrame() => ++frame switch
        {
            1 or 3 => UpdateAction() with { Invoke = () => actions.Add("update") },
            2 or 4 => new(Step.Launch, () => actions.Add("reopen")),
            5 => new(Step.Select, () => actions.Add("focus")),
            6 => ready with { Invoke = () => actions.Add("start") },
            _ => new(Step.Ready, Client: client)
        };
        Assert.Equal(client, await WaitForClientAsync(ReadFrame, _ => Task.CompletedTask, _ => { }, default,
            starting: owner => Assert.Equal(next, owner), nte: progress));
        Assert.True(progress.UpdateSent);
        Assert.Equal(["update", "focus", "start"], actions);
    }

    [Fact]
    public async Task AFailedClickDoesNotCountAsAnUpdate()
    {
        var progress = new NteProgress();
        var failed = UpdateAction() with { Invoke = () => throw new InvalidOperationException() };
        await Assert.ThrowsAsync<InvalidOperationException>(() => WaitForClientAsync(() => failed,
            _ => Task.CompletedTask, _ => { }, default, nte: progress));
        Assert.False(progress.UpdateSent);
    }

    [Theory]
    [InlineData(AppLanguage.ZhHans, "已点击「开始更新」", "更新进度")]
    [InlineData(AppLanguage.ZhHant, "已點選「開始更新」", "更新進度")]
    [InlineData(AppLanguage.En, "Clicked Update", "update progress")]
    public async Task ATimeoutAfterUpdateReportsTheLastCompletedAction(AppLanguage language, string clicked, string check)
    {
        var progress = new NteProgress();
        using var stop = new CancellationTokenSource();
        int clicks = 0;
        var update = UpdateAction() with { Invoke = () => clicks++ };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(() => update, token =>
        {
            stop.CancelAfter(50);
            return Task.Delay(Timeout.Infinite, token);
        }, _ => { }, stop.Token, nte: progress));
        Assert.Equal(1, clicks);
        Assert.True(progress.UpdateSent);
        var message = NteTimeout(Profile, false, language, progress.UpdateSent);
        Assert.Contains(clicked, message);
        Assert.Contains(check, message);
        Assert.DoesNotContain(clicked, NteTimeout(Profile, true, language, progress.UpdateSent));
        Assert.DoesNotContain(clicked, NteTimeout(Profile, false, language));
    }

    [Theory]
    [InlineData(AppLanguage.ZhHans, "异环启动器按钮", "开始游戏")]
    [InlineData(AppLanguage.ZhHant, "異環啟動器按鈕", "開始遊戲")]
    [InlineData(AppLanguage.En, "NTE launcher button", "Start Game")]
    public void AnUpdateTimeoutNeverClaimsTheGameWasStarted(AppLanguage language, string action, string start)
    {
        var message = NteTimeout(Profile, false, language);
        Assert.Contains(action, message);
        Assert.DoesNotContain(start, message);
        Assert.Contains(start, NteTimeout(Profile, true, language));
    }

    private static readonly NteControl Update = Button with { Name = "开始更新" };
    private static readonly NteControl Caption = Label with { Name = "开始更新" };
    private static NtePair? ReadUpdate() => MatchNtePair(Host, Update, Caption, true, true, true);
    private static Observation UpdateAction() => ChooseNteAction(Host, 2, 0, 0, false, ReadUpdate);

    [Fact]
    public void UpdateLabelIsExactAndDoesNotReplaceAnotherBinding()
    {
        Assert.True(IsNteUpdateLabel(Profile, "开始更新"));
        Assert.True(IsNteUpdateLabel(Profile with { UpdateButton = "开始更新" }, "开始更新"));
        Assert.False(IsNteUpdateLabel(Profile with { UpdateButton = "立即更新" }, "开始更新"));
        foreach (var name in new[] { "更新", "暂停更新", "更新游戏", "开始游戏", "开始更新 2%", "等待", "下载中" })
            Assert.False(IsNteUpdateLabel(Profile, name));
        foreach (var name in new[] { "暂停更新", "正在下载", "等待", "校验中", "解压中", "进度 30%", "人机确认" })
            Assert.True(NteConflict(50020, name, false));
    }

    [Fact]
    public void NestedUpdateIsNeverDispatchedAsAGenericInvoke()
    {
        var state = UpdateAction();
        Assert.Equal(Step.Update, state.Step);
        Assert.Equal(Host, state.LauncherOwner);
        Assert.Equal(ReadUpdate(), state.Nte);
        Assert.Null(state.Invoke);
        Assert.Null(state.Silver);
        Assert.Null(MatchNtePair(Host, Update, Label, true, true, true));
        Assert.Null(MatchNtePair(Host, Button, Caption, true, true, true));
        Assert.Null(MatchNtePair(Host, Update, Caption, false, true, true));
        Assert.Null(MatchNtePair(Host, Update, Caption, true, false, true));
        Assert.Null(MatchNtePair(Host, Update, Caption, true, true, false));
        Assert.Null(MatchNtePair(Host, Update with { Pid = 99 }, Caption, true, true, true));
        Assert.Null(MatchNtePair(Host, Update, Caption with { Hidden = true }, true, true, true));
        Assert.Null(MatchNtePair(Host, Update, Caption with { Enabled = false }, true, true, true));
        Assert.Null(MatchNtePair(Host, Update, Caption with { Bounds = Update.Bounds with { X = 0 } }, true, true, true));
        Assert.Equal(Step.Wait, ChooseNteAction(Host, 2, 0, 0, false, ReadUpdate, [Caption.Bounds]).Step);
        Assert.Equal(Step.Wait, ChooseNteAction(Host, 2, 0, 0, false, Read).Step);
    }

    [Theory]
    [InlineData(1, 0, 0, false)]
    [InlineData(4, 0, 0, false)]
    [InlineData(2, 1, 0, false)]
    [InlineData(2, 2, 0, false)]
    [InlineData(2, 0, 1, false)]
    [InlineData(2, 0, 0, true)]
    public void PartialDuplicateAndMixedActionsCannotSendAnUpdate(int count, int starts, int updates, bool conflict)
    {
        var state = ChooseNteAction(Host, count, starts, updates, conflict, ReadUpdate);
        Assert.Equal(Step.Wait, state.Step);
        Assert.Null(state.Invoke);
        Assert.Null(state.Nte);
    }

    [Fact]
    public void UpdateHitMustBeAnUnchangedMemberOfTheVerifiedPair()
    {
        var pair = ReadUpdate()!;
        Assert.True(IsNteUpdateHit(pair, Update));
        Assert.True(IsNteUpdateHit(pair, Caption));
        Assert.False(IsNteUpdateHit(Read()!, Button));
        Assert.False(IsNteUpdateHit(pair, null));
        foreach (var other in new[] { Update with { Id = "another" }, Caption with { Pid = 99 },
                     Caption with { Hwnd = 33 }, Caption with { Hidden = true }, Caption with { Enabled = false },
                     Caption with { Bounds = Button.Bounds }, Caption with { Type = 50000 }, Button, Label })
            Assert.False(IsNteUpdateHit(pair, other));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangedParentOrAnOverlayAfterHoverStopsBeforeMouseDown(bool overlay)
    {
        var pair = ReadUpdate()!;
        var target = pair.Target(Profile, Host);
        bool moved = false;
        int presses = 0;
        SilverButton? Check()
        {
            var fresh = MatchNtePair(Host, Update, Caption, !moved || overlay, true, true);
            var hit = moved && overlay ? Caption with { Id = "overlay" } : Caption;
            return fresh == pair && IsNteUpdateHit(pair, hit) ? target : null;
        }
        Assert.Throws<InvalidOperationException>(() => ClickVerifiedSilver(target, Check, _ => { },
            (_, _) => moved = true, () => target.Center, () => presses++, () => presses++, default));
        Assert.True(moved);
        Assert.Equal(0, presses);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARepeatedUpdateAndARefreshedStartEachConsumeOneAction(bool genericFirst)
    {
        var actions = new List<string>();
        var update = UpdateAction() with { Invoke = () => actions.Add("nested") };
        var single = ChooseAction(true, false, [], [() => actions.Add("single")], []);
        var start = ChooseNteAction(Host, 2, 2, 0, false, Read) with { Invoke = () => actions.Add("start") };
        int time = 0;
        var client = new Window(9, 10, 11, Profile.ClientPath);
        Observation Inspect() => time switch
        {
            0 => genericFirst ? single : update,
            1 or 2 or 21 => update,
            3 => throw new FileNotFoundException(),
            10 => single,
            22 or 23 => start,
            24 => update,
            >= 25 => new(Step.Ready, Client: client),
            _ => new(Step.Wait)
        };
        Assert.Equal(client, await WaitForClientAsync(Inspect, _ =>
        {
            Assert.True(++time <= 26);
            return Task.CompletedTask;
        }, _ => { }, default, () => actions.Add("started"), starting: owner =>
        {
            Assert.Equal(22, time);
            Assert.Equal(Host, owner);
            actions.Add("owner");
        }));
        Assert.Equal(26, time);
        Assert.Equal([genericFirst ? "single" : "nested", "owner", "start", "started"], actions);
    }

    [Fact]
    public async Task UpdateFollowedByConfirmationOrCancellationNeverStartsTheClient()
    {
        using var cancel = new CancellationTokenSource();
        int updates = 0, attempts = 0, starts = 0;
        var update = UpdateAction() with { Invoke = () => updates++ };
        var blocked = ChooseNteAction(Host, 2, 2, 0, true, Read);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(
            () => attempts % 2 == 0 ? update : blocked, _ =>
            {
                if (++attempts == 5) cancel.Cancel();
                return Task.CompletedTask;
            }, _ => { }, cancel.Token, () => starts++, starting: _ => starts++));
        Assert.Equal((1, 0), (updates, starts));
    }
}

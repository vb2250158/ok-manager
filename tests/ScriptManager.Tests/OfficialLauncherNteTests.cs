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
}

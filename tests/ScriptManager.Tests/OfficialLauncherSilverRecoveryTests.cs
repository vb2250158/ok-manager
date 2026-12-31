using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherSilverRecoveryTests
{
    private static readonly OfficialLauncherProfile Profile = new(Path.GetFullPath("fixture/Launcher.exe"),
        Path.GetFullPath("fixture/SilverPalaceClient-Win64-Shipping.exe"),
        Path.GetFullPath("fixture/1.2.3.4/SilverPalaceLauncherCN.exe"),
        CloseStartedClient: true, UiLauncherSha256: new string('a', 64)) { CloseOwnedLauncher = true };

    // Sanitized Qt/UIA state replay. The waiting label is never a button.
    private static readonly Window Old = new(1, 2, 3, Profile.UiLauncherPath!);
    private static readonly SilverWaitFrame Frame = new(Old, new(10, 10, 100, 25), 88);
    private static readonly Observation Wait = SilverWaiting(Old) with { WaitingFrame = Frame };
    private static readonly Window New = Old with { Pid = 4, Handle = 5, Created = 6 };
    private static readonly Observation Start = new(Step.Start, Silver: new(Profile, New, 10, 10, 100, 25));
    private static readonly Observation Launch = new(Step.Launch, () => { });
    private static readonly Window Client = new(7, 8, 9, Profile.ClientPath);
    private static readonly long Started = Old.Created + TimeSpan.FromHours(21).Ticks;

    [Theory]
    [InlineData("下载中")]
    [InlineData("恢复下载")]
    [InlineData("正在安装")]
    [InlineData("等待更新")]
    [InlineData("正在检查资源完整性")]
    [InlineData("继续更新")]
    public void ASecondCaptionCanDisqualifyWaiting(string name) =>
        Assert.True(SilverBusy(name, false));

    [Fact]
    public void AnIntermediateBootstrapperStillBlocksRecovery()
    {
        Assert.True(SilverSession.ConflictingProcess("SilverPalaceClient.exe", child: false));
        Assert.True(SilverSession.ConflictingProcess("SILVERPALACECLIENT.EXE", child: false));
        Assert.False(SilverSession.ConflictingProcess("SilverPalaceMonitorCN.exe", child: true));
    }

    [Fact]
    public void ReusedWindowNeedsSeparatePermissionAndBoundHost()
    {
        var enabled = Profile with { RecoverWaitingSilverLauncher = true };
        Assert.False(SilverRecovery.Enabled("ok-spa", Profile, true));
        Assert.True(SilverRecovery.Enabled("ok-spa", enabled, true));
        var only = enabled with { CloseOwnedLauncher = false, CloseStartedClient = false };
        Assert.True(SilverRecovery.Enabled("ok-spa", only, true));
        Assert.False(SilverSession.Enabled("ok-spa", only, true));
        Assert.False(SilverRecovery.Enabled("ok-spa", enabled, false));
        Assert.False(SilverRecovery.Enabled("ok-ap", enabled, true));
        Assert.False(SilverRecovery.Enabled("ok-spa", enabled with { UiLauncherSha256 = null }, true));
        Assert.False(SilverRecovery.Enabled("ok-spa", enabled with { UiLauncherPath = Profile.LauncherPath }, true));
        Assert.True(SilverSession.Enabled("ok-spa", enabled, true));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(21 * 60)]
    public async Task OneNormalExitWaitsForTheProcessAndTwoEmptyPollsThenUsesTheOfficialRootOnce(int minutes)
    {
        int ticks = 0, close = 0, opened = 0, clicked = 0;
        var recovery = new SilverRecovery(Old.Created + TimeSpan.FromMinutes(minutes).Ticks, _ => 12, (f, i) =>
        {
            Assert.Equal((Frame, 12u, 30), (f, i, ticks));
            close++;
            return true;
        }, old => old == Old && ticks >= 40, (f, i) => f == Frame && i == 12, w => w == New, null);
        Observation Poll()
        {
            if (ticks <= 30) return Wait;
            if (ticks <= 35) return new(Step.Restore, () => Assert.Fail("old window restored"));
            if (ticks < 40) return SilverWaiting(Old); // Hidden while still running.
            if (ticks < 44) return new(Step.Launch, () => { Assert.Equal(41, ticks); opened++; });
            return Start;
        }
        var actual = await WaitForClientAsync(Poll, _ =>
            { Assert.True(++ticks < 53); return Task.CompletedTask; }, _ => { }, default,
            press: (button, _) => { Assert.Equal(New, button.Window); clicked++; return true; },
            afterStart: () => WaitForSilverClient(ticks >= 48 ? Client : null),
            silver: new SilverProgress { Recovery = recovery, Clock = () => ticks * 1_000L });
        Assert.Equal(Client, actual);
        Assert.Equal((1, 1, 1, 49), (close, opened, clicked, ticks));
    }

    [Theory]
    [InlineData("download")]
    [InlineData("update")]
    [InlineData("popup")]
    [InlineData("client")]
    [InlineData("start")]
    [InlineData("missing")]
    [InlineData("hidden")]
    [InlineData("not-idle")]
    [InlineData("input")]
    [InlineData("fresh")]
    [InlineData("younger")]
    [InlineData("pending")]
    [InlineData("stalled-observation")]
    public void AnyConflictPreservesTheOriginalLauncher(string change)
    {
        var value = 1u;
        var began = change switch { "fresh" => Old.Created, "younger" => Old.Created - 1, _ => Started };
        var recovery = new SilverRecovery(began,
            _ => change == "not-idle" ? null : value, (_, _) => throw new Exception("unexpected close"),
            _ => true, (_, _) => throw new Exception("unexpected open"), _ => false, null);
        for (int i = 0; i <= 55; i++)
        {
            if (change == "stalled-observation" && i > 18 && i < 40) continue;
            if (change == "input" && i == 22) value++;
            var current = i != 25 ? Wait : change switch
            {
                "download" => new(Step.Wait) { SilverWait = SilverStage.Update },
                "update" => new(Step.Update, () => { }),
                "popup" => new(Step.Wait) { SilverWait = SilverStage.Dialog },
                "client" => new(Step.Wait) { ClientRunning = true },
                "pending" => Wait with { ClientRunning = true },
                "start" => Start with { Silver = Start.Silver! with { Window = Old } },
                "missing" => new(Step.Wait),
                "hidden" => SilverWaiting(Old),
                _ => Wait
            };
            Assert.Equal(current, recovery.Observe(current, i * 1_000L));
        }
    }

    [Theory]
    [InlineData("pid")]
    [InlineData("window")]
    [InlineData("process-age")]
    [InlineData("overlap")]
    [InlineData("successor")]
    [InlineData("new-client")]
    [InlineData("changed-before-open")]
    [InlineData("wrong-parent")]
    public void IdentityChangesAndSuccessorsNeverGrantPermissionToAct(string change)
    {
        var opened = 0;
        var watch = new SilverRecovery(Started, _ => 1, (_, _) => true, _ => true,
            (_, _) => change != "changed-before-open", _ => false, null);
        watch.Observe(Wait, 0);
        var changed = change switch
        {
            "pid" => Frame with { Owner = Old with { Pid = 9 } },
            "window" => Frame with { Owner = Old with { Handle = 8 } },
            "process-age" => Frame with { Owner = Old with { Created = 10 } },
            "overlap" => Frame with { Nodes = Frame.Nodes + 1 },
            _ => null
        };
        if (changed != null)
        {
            var shifted = Wait with { WaitingFrame = changed };
            Assert.Equal(shifted, watch.Observe(shifted, 1_000));
            for (var i = 2; i <= 36; i++) Assert.Equal(Wait, watch.Observe(Wait, 1_000L * i));
            return;
        }
        for (int i = 1; i <= 30; i++) watch.Observe(Wait, i * 1_000L);
        if (change is "successor" or "new-client")
        {
            Assert.Throws<InvalidOperationException>(() =>
                watch.Observe(change == "successor" ? Start : new(Step.Ready, Client: Client), 31_000));
            return;
        }
        Assert.Null(watch.Observe(Launch, 31_000).Invoke);
        var open = watch.Observe(Launch with { Invoke = () => opened++ }, 32_000);
        if (change == "wrong-parent")
        {
            open.Invoke!();
            Assert.Throws<InvalidOperationException>(() => watch.Observe(Start, 33_000));
            Assert.Equal(1, opened);
            return;
        }
        Assert.Throws<InvalidOperationException>(open.Invoke!);
        Assert.Equal(0, opened);
    }

    [Fact]
    public void AFailedRequestAndATrayWindowNeverCauseASecondCloseOrReopen()
    {
        foreach (var sent in new[] { false, true })
        {
            var requests = 0;
            var watch = new SilverRecovery(Started, _ => 1, (_, _) => { requests++; return sent; },
                _ => false, (_, _) => throw new Exception("never exited"), _ => false, null);
            for (int i = 0; i < 180; i++)
                Assert.Null(watch.Observe(i > 60 ? SilverWaiting(Old) : Wait, i * 1_000L).Invoke);
            Assert.Equal(1, requests);
        }
    }
}

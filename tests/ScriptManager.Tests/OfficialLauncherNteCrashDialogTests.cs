using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;
using static ScriptManager.Core.Services.OfficialLauncher.NteCrashDialog;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherNteCrashDialogTests
{
    private static readonly Window Game = new(27, 12, 100, Path.GetFullPath("games/nte/HTGame.exe"));
    private static readonly StartupOrigin Origin = new(new(16, 10, 75, Path.GetFullPath("launcher/NTEGame.exe")), 90);
    private static readonly Snapshot Sample = new(Game, new(45, 0, 110,
        Path.GetFullPath("games/nte/support/CrashCapture.exe")), Game.Pid, 1, 1, 1, 8, 30, 31, 32,
        "CrashCapture.exe - Application Error", "应用程序无法正常启动(0xc0000142)。请单击“确定”关闭应用程序。", "确定", 2, 90);

    private static NteCrashDialog New() => new(Origin, Game, 1);
    private static Task Tick(int _, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task TheSameTitleScreenFailureNeedsAManagedLaunchAndALiveHelper()
    {
        var profile = new OfficialLauncherProfile(Path.GetFullPath("launcher/NTELauncher.exe"),
            Game.Image, Origin.Host.Image, UiLauncherSha256: new string('a', 64))
            { CloseStartedClient = true, CloseVerifiedNteClient = true };
        var progress = new NteProgress { CleanStart = true };
        Assert.False(CanBindNte(profile, true, false, progress, null, Game));
        Assert.True(CanBindNte(profile, true, true, progress, Origin, Game));
        var release = new NteRelease(profile, Origin, Game, 1);
        Assert.Null(release.CrashRecovery(null));
        var helper = new System.Diagnostics.ProcessStartInfo("python.exe");
        foreach (var (key, value) in ClientEnvironment("ok-nte", Game)) helper.Environment[key] = value;
        var capture = new RunCapture
        {
            FramesDirectory = Path.GetFullPath("report/frames"),
            GameWindow = new() { Process = "HTGame.exe" }, OnFrame = _ => { }
        };
        var claim = release.Bind(helper, capture, "account", () => true);
        var recovery = Assert.IsType<NteCrashDialog>(release.CrashRecovery(claim));
        Assert.Null(await recovery.ObserveAsync(Task.CompletedTask, default));
        Assert.False(recovery.Attempted);
        var live = new TaskCompletionSource();
        var first = await FirstAsync(live.Task, () => true, () => Sample, Tick, default);
        var clicks = 0;
        Assert.Equal(Confirmed, await recovery.TryOnceAsync(() => first, _ => { clicks++; return true; },
            _ => true, Tick, default));
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void RequiresBothOptInsAndTheCurrentRunClaim()
    {
        var profile = new OfficialLauncherProfile("launcher", Game.Image);
        var claim = new NteClaim("one", "report");
        Assert.Null(new NteRelease(profile, Origin, Game, 1).CrashRecovery(claim));
        Assert.Null(new NteRelease(profile with { CloseStartedClient = true }, Origin, Game, 1).CrashRecovery(claim));
        Assert.Null(new NteRelease(profile with { CloseVerifiedNteClient = true }, Origin, Game, 1).CrashRecovery(claim));
        var bound = new NteRelease(profile with { CloseStartedClient = true, CloseVerifiedNteClient = true },
            Origin, Game, 1);
        Assert.Null(bound.CrashRecovery(null));
        Assert.NotNull(bound.CrashRecovery(claim));
        Assert.Same(bound.CrashRecovery(claim), bound.CrashRecovery(claim));
        Assert.False(SupportsFailureRelease("ok-nte"));
    }

    [Fact]
    public void RejectsMissingOrUnrelatedIdentityEvenWithCorrectCaption()
    {
        var child = Sample.Child;
        Assert.True(Matches(Game, Sample));
        foreach (var other in new[]
        {
            Sample with { Parent = 12 }, Sample with { Session = 0 }, Sample with { ChildSession = 0 },
            Sample with { DialogSession = 2 }, Sample with { SystemPid = Game.Pid }, Sample with { SystemPid = 0 },
            Sample with { Game = Game with { Created = 11 } }, Sample with { Game = Game with { Handle = 11 } },
            Sample with { Child = child with { Created = Game.Created } },
            Sample with { Child = child with { Handle = 123 } }, Sample with { Child = child with { Image = "" } },
            Sample with { Child = child with { Image = "CrashCapture.exe" } },
            Sample with { Child = child with { Image = Path.GetFullPath("games/nte-other/CrashCapture.exe") } },
            Sample with { Child = child with { Image = Path.GetFullPath("games/nte/Other.exe") } },
            Sample with { ButtonId = 1 }, Sample with { Button = 0 }, Sample with { Body = Sample.Button },
            Sample with { Label = "发送" }, Sample with { Label = "确定并上传" },
            Sample with { Title = "CrashCapture.exe - Error Report" },
            Sample with { Title = "SomeCrashCapture.exe - Application Error" },
            Sample with { Message = Sample.Message.Replace("0142", "0143") },
            Sample with { Message = "0xc0000142" }, Sample with { Message = Sample.Message + "发送报告" }
        }) Assert.False(Matches(Game, other));
    }

    [Fact]
    public void RecordsTheSpecificMissingEvidenceWithoutLeakingPrivatePaths()
    {
        Assert.Contains("创建时间", Rejection(Game, Sample with { Parent = 0 }));
        Assert.Contains("会话", Rejection(Game, Sample with { ChildSession = 0 }));
        Assert.Contains("路径", Rejection(Game, Sample with { Child = Sample.Child with { Image = "" } }));
        Assert.Contains("确定按钮", Rejection(Game, Sample with { Button = 0 }));
        Assert.Contains("错误号", Rejection(Game, Sample with { Message = "0xc0000005" }));
    }

    [Fact]
    public async Task AnyChangeBeforeTheOnlyClickAbandonsRecovery()
    {
        foreach (var changed in new Snapshot?[]
        {
            null, Sample with { Child = Sample.Child with { Created = 111 } },
            Sample with { Child = Sample.Child with { Pid = 49 } }, Sample with { Body = 15 },
            Sample with { Dialog = 12 }, Sample with { Input = 91 }, Sample with { Button = 14 },
            Sample with { Title = "CrashCapture.exe - 应用程序错误" }, Sample with { SystemPid = 34 }
        })
        {
            var reads = 0;
            var recovery = New();
            Assert.Equal(Skipped, await recovery.TryOnceAsync(() => ++reads < 3 ? Sample : changed,
                _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), Tick, default));
            Assert.False(recovery.Attempted);
            Assert.Equal(Skipped, await recovery.TryOnceAsync(() => Sample,
                _ => throw new InvalidOperationException(), _ => false, Tick, default));
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task OnlyExitReadbackConfirmsCleanupAndTimeoutNeverResends(bool ack, bool exited)
    {
        var recovery = New();
        var reads = 0;
        var sent = 0;
        var checkedExit = 0;
        var message = await recovery.TryOnceAsync(() => { reads++; return Sample; },
            p => { Assert.Equal(Sample, p); sent++; return ack; },
            p => { Assert.Equal(Sample, p); return ++checkedExit >= 2 && exited; }, Tick, default);
        Assert.Equal(exited ? Confirmed : Unconfirmed, message);
        Assert.Equal(3, reads);
        Assert.Equal(exited ? 2 : 15, checkedExit);
        Assert.True(recovery.Attempted);
        Assert.Equal(Skipped, await recovery.TryOnceAsync(() => Sample, _ => { sent++; return true; },
            _ => true, Tick, default));
        Assert.Equal(1, sent);
        Assert.Equal(RunHistoryItemStatus.Failed, new ScriptRunResult("ok-nte", 0, false, message).GetHistoryStatus());
    }

    [Fact]
    public async Task InitialMetadataWaitOnlyFollowsTheSameLivePromptAndIsBounded()
    {
        var lifetime = new TaskCompletionSource();
        var reads = 0;
        Assert.Equal(Sample, await FirstAsync(lifetime.Task, () => true,
            () => ++reads == 3 ? Sample : null, Tick, default));
        Assert.Equal(3, reads);
        reads = 0;
        Assert.Null(await FirstAsync(lifetime.Task, () => reads == 0,
            () => { reads++; return null; }, Tick, default));
        Assert.Equal(1, reads);
        reads = 0;
        Assert.Null(await FirstAsync(lifetime.Task, () => true,
            () => { reads++; return null; }, Tick, default));
        Assert.Equal(7, reads);
        Assert.Null(await FirstAsync(lifetime.Task, () => true, () => null,
            (_, _) => { lifetime.SetResult(); return Task.CompletedTask; }, default));
        Assert.Null(await FirstAsync(lifetime.Task, () => throw new InvalidOperationException(),
            () => throw new InvalidOperationException(), Tick, default));
    }

    [Fact]
    public async Task LostInputOrCancellationCannotSend()
    {
        var recovery = New();
        Assert.Equal(Skipped, await recovery.TryOnceAsync(() => Sample, _ => null,
            _ => throw new InvalidOperationException(), Tick, default));
        Assert.False(recovery.Attempted);
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => New().TryOnceAsync(() => Sample,
            _ => throw new InvalidOperationException(), _ => false,
            (_, _) => { stop.Cancel(); return Task.CompletedTask; }, stop.Token));
    }
}

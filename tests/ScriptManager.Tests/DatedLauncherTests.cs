using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class DatedLauncherTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(new DateTime(2027, 1, 2, 3, 50, 0, DateTimeKind.Local));
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    [Theory]
    [InlineData(true, 4, 0)]
    [InlineData(false, 4, 0)]
    [InlineData(true, 5, 1)]
    [InlineData(false, 5, 1)]
    public async Task AClockJumpWhileReadingTheLauncherSkipsOnlyExpiredRequests(bool hyp, int resetHour, int expected)
    {
        var clock = new Clock();
        var day = new ProjectGameDay(new(2027, 1, 1), resetHour, clock);
        using var queue = new CancellationTokenSource();
        var host = new Window(1, 2, 3, "launcher.exe");
        var client = new Window(10, 20, 30, "client.exe");
        var focus = new ApFocus();
        int calls = 0, n = 0;
        var progress = hyp ? new HoyoProgress
        {
            BoundClientRunning = () => { clock.Now = clock.Now.AddMinutes(11); return false; }
        } : null;
        Observation Poll()
        {
            if (++n > 2 || hyp && n > 1) return new(Step.Ready, Client: client);
            if (hyp) return HoyoPageCommand(new(Step.Launch, () => calls++), true);
            var state = focus.Observe(new(Step.Wait, LauncherOwner: host) { BlankApShell = true },
                h => new(h, 4, 5), _ => calls++);
            if (n == 2) clock.Now = clock.Now.AddMinutes(11);
            return state;
        }
        Task<Window> Run() => day.PrepareAsync(t => WaitForClientAsync(Poll, _ => Task.CompletedTask,
            _ => { }, t, hoyo: progress, requestedDay: day), queue.Token);
        if (expected == 0)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(Run);
            Assert.Contains("2027-01-01", error.Message);
            if (hyp) Assert.Equal(HoyoAction.NotAttempted, progress!.Receipt!.Launcher);
        }
        else Assert.Equal(client, await Run());
        Assert.Equal(expected, calls);
        Assert.False(queue.IsCancellationRequested);
    }

    [Theory]
    [InlineData("zzz-od", "绝区零", "--game=nap_cn", "ZenlessZoneZero.exe")]
    [InlineData("m7a", "崩坏：星穹铁道", "--game=hkrpg_cn", "StarRail.exe")]
    public void RejectTheOtherGameEvenWhenTheLauncherIsShared(string id, string title, string argument, string client)
    {
        var profile = new OfficialLauncherProfile(@"C:\Games\launcher.exe", @"C:\Games\" + client,
            @"C:\Games\HYP.exe", [argument], SelectedGame: title, MatchHoyoButtonPair: true);
        var other = id == "m7a" ? "zzz-od" : "m7a";
        Assert.Null(Validate(id, profile));
        Assert.NotNull(Validate(other, profile));
        Assert.NotNull(Validate(id, profile with { SelectedGame = id == "m7a" ? "绝区零" : "崩坏：星穹铁道" }));
        Assert.NotNull(Validate(id, profile with { Arguments = [id == "m7a" ? "--game=nap_cn" : "--game=hkrpg_cn"] }));
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(5, 1)]
    public async Task ASecondInspectionInheritsTheDayThroughTheWorker(int reset, int expected)
    {
        var clock = new Clock();
        var day = new ProjectGameDay(new(2027, 1, 1), reset, clock);
        var button = new SilverButton(new("launcher", "client"), new(1, 2, 3, "launcher"), 20, 30, 80, 40);
        var client = new Window(4, 5, 6, "client");
        int inspections = 0, presses = 0;
        Observation Inspect()
        {
            if (++inspections > 1) return new(Step.Ready, Client: client);
            clock.Now = clock.Now.AddMinutes(11);
            return new(Step.Start, Silver: button);
        }
        Task<Window> Run() => day.PrepareAsync(t => Task.Run(() => WaitForClientAsync(Inspect,
            _ => Task.CompletedTask, _ => { }, t, press: (_, _) => { presses++; return true; }), t), default);
        if (expected == 0) await Assert.ThrowsAsync<InvalidOperationException>(Run);
        else Assert.Equal(client, await Run());
        Assert.Equal(expected, presses);
        Assert.Null(ProjectGameDay.Preparing);
    }

    [Theory]
    [InlineData(530, false, 0, 0)]
    [InlineData(180, false, 1, 0)]
    [InlineData(90, false, 1, 1)]
    [InlineData(180, true, 1, 0)]
    [InlineData(90, true, 1, 1)]
    public async Task AStopDuringHoverNeverLeavesTheButtonDown(int delay, bool cancel, int moves, int clicks)
    {
        var clock = new Clock();
        clock.Now = clock.Now.AddHours(1);
        using var queue = new CancellationTokenSource();
        var day = new ProjectGameDay(new(2027, 1, 1), 5, clock);
        var button = new SilverButton(new("launcher", "client"), new(1, 2, 3, "launcher"), 20, 30, 80, 40);
        int moved = 0, down = 0, up = 0;
        void Pause(int ms)
        {
            if (ms != delay) return;
            if (cancel) queue.Cancel();
            else clock.Now = clock.Now.AddMinutes(11);
        }
        Task<int> Run() => day.PrepareAsync(t =>
        {
            ClickVerifiedSilver(button, () => button, Pause, (_, _) => moved++, () => button.Center,
                () => down++, () => up++, t);
            return Task.FromResult(1);
        }, queue.Token);
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(Run);
        else await Assert.ThrowsAsync<InvalidOperationException>(Run);
        Assert.Equal((moves, clicks, clicks), (moved, down, up));
        Assert.Equal(cancel, queue.IsCancellationRequested);
        Assert.Null(ProjectGameDay.Preparing);
    }

    [Fact]
    public async Task ExpiredRecoveryRestoresWithoutAnotherForegroundRequest()
    {
        var clock = new Clock();
        var day = new ProjectGameDay(new(2027, 1, 1), 4, clock);
        int hidden = 0, restored = 0, raised = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => day.PrepareAsync(t =>
        {
            RecoverSilverForeground(() => false, () => { }, () => { }, () => { hidden++; return true; },
                () => restored++, () => raised++, ms => { if (ms == 500) clock.Now = clock.Now.AddMinutes(11); }, t);
            return Task.FromResult(1);
        }, default));
        Assert.Equal((1, 1, 0), (hidden, restored, raised));
    }

    [Theory]
    [InlineData("hyp")]
    [InlineData("endfield")]
    [InlineData("ww")]
    public async Task ALongValidationCannotAuthorizeANewLaunchAfterReset(string route)
    {
        var clock = new Clock();
        var day = new ProjectGameDay(new(2027, 1, 1), 4, clock);
        var file = typeof(ProjectGameDay).Assembly.Location;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
        var profile = new OfficialLauncherProfile(file, file, file, UiLauncherSha256: hash);
        bool Changed() { clock.Now = clock.Now.AddMinutes(11); return false; }
        var actions = 0;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => day.PrepareAsync(t =>
        {
            if (route == "hyp") CheckHoyoOpen(profile, new(96, "fixture", hash, hash, hash, hash),
                _ => Changed(), () => false, t, null);
            else if (route == "endfield") Assert.True(CanOpenEndfield(profile, new(1920, 1080, 96, hash, hash, hash, []),
                EndfieldEntry.Cold, (_, _) => Changed(), t, null));
            else
            {
                using var startup = new StartupWait(70, t, () => 1UL);
                Changed();
                startup.Check();
            }
            return Task.FromResult(++actions);
        }, default));
        Assert.Contains("2027-01-01", error.Message);
        Assert.Equal(0, actions);
    }

    [Fact]
    public async Task NestedPreparationsRestoreTheOuterDateWithoutConstrainingUndatedWork()
    {
        var clock = new Clock();
        var earlier = new ProjectGameDay(new(2027, 1, 1), 4, clock);
        var later = new ProjectGameDay(new(2027, 1, 1), 5, clock);
        var actions = new List<int>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => earlier.PrepareAsync(async t =>
        {
            await later.PrepareAsync(async inner =>
            {
                clock.Now = clock.Now.AddMinutes(11);
                await Task.Run(() => CheckLaunchDeadline(inner, null, 0), inner);
                actions.Add(5);
                return 0;
            }, t);
            CheckLaunchDeadline(t, null, 0);
            actions.Add(4);
            return 0;
        }, default));
        Assert.Equal([5], actions);
        Assert.Null(ProjectGameDay.Preparing);
        CheckLaunchDeadline(default, null, 0);
    }

    [Fact]
    public async Task WallClockCorrectionEndsAStalledProviderWithoutCancellingTheQueue()
    {
        var clock = new Clock();
        var day = new ProjectGameDay(new(2027, 1, 1), 4, clock);
        using var queue = new CancellationTokenSource();
        await Assert.ThrowsAsync<InvalidOperationException>(() => day.PrepareAsync(async t =>
        {
            clock.Now = clock.Now.AddMinutes(11);
            await Task.Delay(Timeout.InfiniteTimeSpan, t);
            return 0;
        }, queue.Token).WaitAsync(TimeSpan.FromSeconds(8)));
        Assert.False(queue.IsCancellationRequested);
    }
}

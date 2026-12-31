using ScriptManager.Core.Localization;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherApTests
{
    private static readonly Window Host = new(1, 10, 100, "launcher.exe");
    private static readonly Window Game = new(2, 20, 200, "AzurPromilia.exe");

    [Fact]
    public async Task AcceptedStartWithNoClientNeverPressesAgainOrReturnsToTheLauncher()
    {
        var ap = new ApProgress();
        using var timeout = new CancellationTokenSource();
        int reads = 0, actions = 0, tick = 0;
        Observation Inspect()
        {
            reads++;
            return ChooseAction(true, false, [], [], [() => actions++]) with { LauncherOwner = Host };
        }
        Observation Poll() => ap.Track(null, false, null, _ => false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(
            () => ap.Observe(Inspect, Poll, timeout.Token, null), _ =>
            {
                if (++tick == 180) timeout.Cancel();
                return Task.CompletedTask;
            }, _ => { }, timeout.Token));
        Assert.Equal((1, 1, 180), (reads, actions, tick));
        Assert.Equal(ApProgress.Phase.Returned, ap.Stage);
        Assert.Contains("未观察到游戏进程", ap.Timeout("", AppLanguage.ZhHans));
    }

    [Fact]
    public async Task StalledProviderCannotExtendDeadlineOrStartAgainAfterCancellation()
    {
        var ap = new ApProgress();
        using var timeout = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var released = new ManualResetEventSlim();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actions = 0;
        async Task<Window> Run()
        {
            try
            {
                return await WaitForClientAsync(() => ap.Observe(
                    () => new(Step.Start, () =>
                    {
                        actions++;
                        entered.TrySetResult();
                        if (!released.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                    }, LauncherOwner: Host),
                    () => new(Step.Wait), timeout.Token, null),
                    _ => Task.CompletedTask, _ => { }, timeout.Token);
            }
            finally { finished.TrySetResult(); }
        }
        var original = ObserveWithDeadlineAsync(Run, timeout.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            timeout.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => original.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.False(finished.Task.IsCompleted);
            Assert.Contains("尚未返回", ap.Timeout("", AppLanguage.ZhHans));
        }
        finally { released.Set(); }
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ApProgress.Phase.Calling, ap.Stage);
        Assert.Equal(1, actions);
    }

    [Fact]
    public async Task AnExistingClientDuringUiaOrALateNewClientNeedsTwoStableWindows()
    {
        foreach (var alreadyInFlight in new[] { true, false })
        {
            var ap = new ApProgress();
            int tick = 0, actions = 0, scans = 0;
            Observation Inspect()
            {
                scans++;
                return new(Step.Start, () => actions++, LauncherOwner: Host);
            }
            Observation Poll()
            {
                var seen = alreadyInFlight || tick >= 175;
                var client = tick switch { 177 => Game with { Handle = 21 }, >= 178 => Game, _ => null };
                return ap.Track(client, seen, seen ? Game : null, _ => false);
            }
            var result = await WaitForClientAsync(() => ap.Observe(Inspect, Poll, default, null),
                _ => { Assert.True(++tick < 180); return Task.CompletedTask; }, _ => { }, default);
            Assert.Equal(Game, result);
            Assert.Equal((1, alreadyInFlight ? 0 : 1, 179), (scans, actions, tick));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LosingTheObservedProcessDoesNotPermitAnotherLaunch(bool exited)
    {
        var ap = new ApProgress();
        ap.Track(null, true, Game, _ => false);
        Assert.Equal(ApProgress.Phase.Running, ap.Stage);
        var result = ap.Observe(() => throw new InvalidOperationException(),
            () => ap.Track(null, false, null, p => p == Game && exited), default, null);
        Assert.Equal(Step.Wait, result.Step);
        Assert.Equal(exited ? ApProgress.Phase.Exited : ApProgress.Phase.Missing, ap.Stage);
        Assert.Contains(exited ? "已退出" : "待核", ap.Timeout("", AppLanguage.ZhHans));
        Assert.True(ap.ObserveOnly);
    }

    [Fact]
    public void UpdateAndHiddenLauncherDoNotAuthorizeReopening()
    {
        var ap = new ApProgress();
        int updates = 0;
        Observation Read(Step step) => ap.Observe(() => new(step, () => updates++),
            () => throw new InvalidOperationException(), default, null);
        Read(Step.Update).Invoke!();
        foreach (var step in new[] { Step.Launch, Step.Restore, Step.Update, Step.Select })
        {
            var held = Read(step);
            Assert.Equal(Step.Wait, held.Step);
            Assert.Null(held.Invoke);
        }
        Assert.Equal(1, updates);
        Assert.Equal("update", ap.Timeout("update", AppLanguage.En));
    }

    [Fact]
    public void CoverRequiresPositiveEvidenceFromTheActionCenter()
    {
        var bounds = new System.Windows.Rect(15, 20, 100, 51);
        Assert.False(ApProgress.Covered(Host, null, (_, _) => throw new InvalidOperationException()));
        Assert.False(ApProgress.Covered(Host, bounds, (_, _) => 0));
        Assert.False(ApProgress.Covered(Host, bounds, (_, _) => Host.Handle));
        Assert.True(ApProgress.Covered(Host, bounds, (x, y) => (x, y) == (65, 45) ? 11 : 0));
    }

    [Fact]
    public void DeadlineBeforeStartAndCoverAtInvocationAreIndependent()
    {
        var ap = new ApProgress();
        var actions = 0;
        Assert.Throws<OperationCanceledException>(() => ap.Invoke(() => actions++, true, default, 0));
        Assert.Equal(0, actions);
        Assert.Equal(ApProgress.Phase.Looking, ap.Stage);
        ap.Invoke(() => actions++, true, default, null);
        Assert.Equal(1, actions);
        foreach (var language in Enum.GetValues<AppLanguage>())
        {
            var message = ap.Timeout("fallback", language);
            Assert.DoesNotContain("AP_", message);
            Assert.DoesNotContain("launcher.exe", message);
            Assert.DoesNotContain("{", message);
        }
        Assert.Contains("遮挡", ap.Timeout("", AppLanguage.ZhHans));
    }
}

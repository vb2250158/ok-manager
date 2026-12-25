using System.Diagnostics;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherUpdateTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "ok-manager-test");
    private static readonly string Digest = new('1', 64);
    private static readonly OfficialLauncherProfile Profile = new(
        Path.Combine(Root, "launcher.exe"), Path.Combine(Root, "Client-Win64-Shipping.exe"),
        Path.Combine(Root, "3.2.0.2", "launcher_main.exe"), ["--game", "Aki"], StartButton: "进入游戏");
    private static readonly Window Launcher = new(10, 400, 100, Profile.UiLauncherPath!);
    private static readonly StartupRelay Relay = new(11, 120, "Wuthering Waves.exe");
    private static readonly Window Original = new(12, 410, 130, Profile.ClientPath);
    private static readonly Window Updated = new(13, 420, 170, Profile.ClientPath);
    private const string Restart = "OK_MANAGER_RESTART 160 13 170 420";

    [Fact]
    public async Task OnlyTheOptedInProbeGetsAnInitialLimit()
    {
        using var total = new CancellationTokenSource();
        Assert.Null(StartupWait.For(Profile, total.Token));
        var other = new OfficialLauncherProfile(Profile.LauncherPath, Path.Combine(Root, "AzurPromilia.exe"), TimeoutSeconds: 1200);
        Assert.Null(Validate("ok-ap", other));
        Assert.Null(StartupWait.For(other, total.Token));
        var enabled = Profile with { TimeoutSeconds = 1200, UiLauncherSha256 = Digest, StartupUpdateProbeSha256 = Digest };
        using var wait = StartupWait.For(enabled, total.Token);
        Assert.NotNull(wait);
        wait.Check();
        var pending = new TaskCompletionSource<Window>(TaskCreationOptions.RunContinuationsAsynchronously);
        var observe = ObserveWithDeadlineAsync(() => pending.Task, wait.Token);
        total.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => observe);
        pending.SetResult(Original);
    }

    private static string Notice(StartupWait wait) =>
        FormattableString.Invariant($"OK_MANAGER_UPDATE_OBSERVED {wait.Tag} {Original.Pid} {Original.Created}");

    [Fact]
    public async Task NoSignalClosesTheInitialWindowEvenWhenTheProbeIsHung()
    {
        using var wait = new StartupWait(1, default, () => 10);
        Assert.Equal(1010UL, wait.Deadline);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Task.Delay(Timeout.Infinite, wait.Token).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(wait.Consume(Notice(wait), Original));
    }

    [Fact]
    public void AnUpdateKeepsTheOriginalBudgetAndUserStop()
    {
        using var total = new CancellationTokenSource();
        ulong now = 100;
        using var wait = new StartupWait(1200, total.Token, () => now);
        Assert.Equal(180100UL, wait.Deadline);
        now = wait.Deadline - 1;
        Assert.True(wait.Consume(Notice(wait), Original));
        Assert.False(wait.Consume(Notice(wait), Original));
        now = 1200099;
        wait.Check();
        now++;
        Assert.Throws<OperationCanceledException>(wait.Check);
        total.Cancel();
        Assert.True(wait.Token.IsCancellationRequested);
    }

    [Fact]
    public void NoOldOrMalformedNoticeCanExtendTheWait()
    {
        using var other = new StartupWait(1200, default, () => 0);
        foreach (var value in new[] { Notice(other), "OK_MANAGER_UPDATE_OBSERVED", "", "OK_MANAGER_READY" })
        {
            ulong now = 0;
            using var wait = new StartupWait(1200, default, () => now);
            Assert.False(wait.Consume(value, Original));
            Assert.False(wait.Consume(Notice(wait), Original));
            now = wait.Deadline;
            Assert.Throws<OperationCanceledException>(wait.Check);
        }
        using var changed = new StartupWait(1200, default, () => 0);
        Assert.False(changed.Consume(Notice(changed), Original with { Created = Original.Created + 1 }));
        using var stopped = new CancellationTokenSource();
        using var cancelled = new StartupWait(1200, stopped.Token, () => 0);
        stopped.Cancel();
        Assert.False(cancelled.Consume(Notice(cancelled), Original));
        other.Dispose();
        Assert.False(other.Consume(Notice(other), Original));
    }

    [Fact]
    public void ASignalCrossingTheDeadlineCannotDisableTheWatchdog()
    {
        var ticks = new Queue<ulong>([0, 179999, 180000]);
        using var wait = new StartupWait(1200, default, ticks.Dequeue);
        Assert.False(wait.Consume(Notice(wait), Original));
        Assert.True(wait.Token.IsCancellationRequested);
    }

    [Fact]
    public async Task OnlyStandardOutputCarriesTheAcknowledgement()
    {
        var lines = new List<string>();
        var result = await ProcessRunner.RunFilteredAsync(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            ["/d", "/c", "(echo notice)&(echo notice 1>&2)&(echo ready)"], Path.GetTempPath(),
            line => { lines.Add(line); return line == "notice"; });
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["notice", "ready"], lines);
        Assert.Equal("ready", result.StdOut);
        Assert.Equal("notice", result.StdErr);
    }

    [Fact]
    public async Task ExpiredProbeCannotHandOffEvenWithReadyOutput()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            VerifyStartupAsync(Original, Relay, new(27, "OK_MANAGER_READY", ""), 200,
                () => throw new Exception(), (_, _) => throw new Exception(), _ => Task.CompletedTask, default));
    }

    [Fact]
    public void OnlyTheVersionedKuroPageCanOptIn()
    {
        Assert.Null(Validate("okww", Profile));
        var enabled = Profile with { UiLauncherSha256 = Digest, StartupUpdateProbeSha256 = Digest };
        Assert.Null(Validate("okww", enabled));
        Assert.NotNull(Validate("okww", enabled with { UiLauncherPath = null }));
        Assert.NotNull(Validate("okww", enabled with { Arguments = null }));
        Assert.NotNull(Validate("okww", enabled with { UiLauncherSha256 = null }));
        Assert.NotNull(Validate("okww", enabled with { StartupUpdateProbeSha256 = new('Z', 64) }));
        Assert.NotNull(Validate("ok-ap", enabled with
        {
            ClientPath = Path.Combine(Root, "AzurPromilia.exe"), UiLauncherPath = null, Arguments = null
        }));
    }

    [Fact]
    public void ProbeIsOnlyASiblingOfTheBoundSourceEntry()
    {
        var folder = Path.Combine(Root, "custom", "attach-only");
        var helper = new ProcessStartInfo(Path.Combine(Root, "python.exe"),
            $"-I -B -X utf8 -u \"{Path.Combine(folder, "okww.py")}\" -t 1");
        Assert.Equal(Path.Combine(folder, "ww_patch.py"), StartupProbePath(helper));
        Assert.Throws<InvalidOperationException>(() => StartupProbePath(new(Profile.ClientPath, helper.Arguments)));
        foreach (var args in new[] { "-t 1", helper.Arguments.Replace("okww.py", "ok-ap.py"),
                     helper.Arguments.Replace("attach-only", "other"), helper.Arguments.Replace("-I", "-c") })
            Assert.Throws<InvalidOperationException>(() => StartupProbePath(new(helper.FileName, args)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyAnActualStartBindsTheCurrentHost(bool existing)
    {
        var calls = new List<string>();
        var inputs = new Queue<Observation>();
        if (!existing)
        {
            inputs.Enqueue(new(Step.Update, () => calls.Add("update"), LauncherOwner: Launcher));
            var launch = new Observation(Step.Start, () => calls.Add("invoked"), LauncherOwner: Launcher);
            inputs.Enqueue(launch);
            inputs.Enqueue(launch);
        }
        inputs.Enqueue(new(Step.Ready, Client: Original));
        inputs.Enqueue(new(Step.Ready, Client: Original));
        var window = await WaitForClientAsync(inputs.Dequeue, _ => Task.CompletedTask, _ => { }, default,
            () => calls.Add("started"), starting: host => { Assert.Equal(Launcher, host); calls.Add("stamp"); });
        Assert.Equal(Original, window);
        if (existing) Assert.Empty(calls);
        else Assert.Equal(["update", "stamp", "invoked", "started"], calls);
    }

    [Fact]
    public async Task ReadyWithoutRestartUsesOriginalWithNoAddedDelay()
    {
        var result = await VerifyStartupAsync(Original, Relay, new(0, "OK_MANAGER_READY", ""), 200,
            () => Original, (window, exited) => { Assert.Null(exited); Assert.Equal(Original, window); return Relay; },
            _ => throw new InvalidOperationException(), default);
        Assert.Equal(Original, result);
    }

    [Fact]
    public async Task ReplacementIsVerifiedTwiceAndOnlyItsIdentityReachesTheHelper()
    {
        var checks = 0;
        var delays = 0;
        var result = await VerifyStartupAsync(Original, Relay, new(0, Restart, ""), 200, () => Updated,
            (window, exited) =>
            {
                Assert.Equal(Updated, window);
                Assert.Equal(Original.Pid, exited);
                checks++;
                return Relay;
            }, _ => { delays++; return Task.CompletedTask; }, default);
        Assert.Equal(2, checks);
        Assert.Equal(1, delays);
        Assert.Equal(Updated, result);
        var env = ClientEnvironment("okww", result);
        Assert.Equal(5, env.Count);
        Assert.Equal("okww", env["OK_MANAGER_SCRIPT_ID"]);
        Assert.Equal("13", env["OK_MANAGER_CLIENT_PID"]);
        Assert.Equal("420", env["OK_MANAGER_CLIENT_HWND"]);
        Assert.Equal("170", env["OK_MANAGER_CLIENT_CREATED"]);
        Assert.Equal(Updated.Image, env["OK_MANAGER_CLIENT_IMAGE"]);
        var helper = new ProcessStartInfo();
        foreach (var pair in env) helper.Environment[pair.Key] = pair.Value;
        var capture = CaptureWindowIdentity.FromHelper(helper);
        Assert.True(capture.Matches(Updated.Pid, Updated.Handle, Updated.Created, Updated.Image));
        Assert.False(capture.Matches(Original.Pid, Original.Handle, Original.Created, Original.Image));
    }

    [Theory]
    [InlineData(1, Restart)]
    [InlineData(0, "OK_MANAGER_RESTART 160 12 170 420")]
    [InlineData(0, "OK_MANAGER_RESTART 160 13 170 410")]
    [InlineData(0, "OK_MANAGER_RESTART 160 13 160 420")]
    [InlineData(0, "OK_MANAGER_RESTART 160 13 201 420")]
    [InlineData(0, "OK_MANAGER_RESTART 129 13 170 420")]
    [InlineData(0, "OK_MANAGER_RESTART 160 +13 170 420")]
    [InlineData(0, "OK_MANAGER_RESTART 160 13 170 420\nOK_MANAGER_READY")]
    [InlineData(0, "OK_MANAGER_RESTART")]
    [InlineData(0, "")]
    [InlineData(0, "OK_MANAGER_READY")]
    public async Task UnverifiedOrUnrequestedReplacementIsNotAdopted(int exitCode, string receipt)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            VerifyStartupAsync(Original, Relay, new(exitCode, receipt, ""), 200,
                () => Updated, (_, _) => Relay, _ => Task.CompletedTask, default));
    }

    [Fact]
    public async Task OriginalCannotBeReusedAfterConfirmedRestart()
    {
        foreach (var replacement in new Window?[] { null, Original, Updated with { Pid = 44 },
                     Updated with { Handle = 430 }, Updated with { Created = 172 }, Updated with { Image = "wrong" } })
        {
            var reads = new Queue<Window?>([Updated, replacement]);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                VerifyStartupAsync(Original, Relay, new(0, Restart, ""), 200,
                    reads.Dequeue, (_, _) => Relay, _ => Task.CompletedTask, default));
        }
        foreach (var other in new[] { Relay with { Pid = 66 }, Relay with { Created = 158 }, Relay with { Image = "other" } })
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                VerifyStartupAsync(Original, Relay, new(0, Restart, ""), 200,
                    () => Updated, (_, _) => other, _ => Task.CompletedTask, default));
    }

    [Theory]
    [InlineData(21, "模板")]
    [InlineData(22, "更新重启")]
    [InlineData(23, "未再次确认")]
    [InlineData(24, "其他输入")]
    [InlineData(25, "角色")]
    [InlineData(26, "绑定")]
    public async Task FailuresRevealTheCauseWithoutRepeatingPrivateOutput(int exit, string expected)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            VerifyStartupAsync(Original, Relay, new(exit, "private", "private"), 200,
                () => throw new InvalidOperationException(), (_, _) => Relay, _ => Task.CompletedTask, default));
        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("private", error.Message);
    }

    [Fact]
    public async Task StopDuringRecheckDoesNotHandOffTheReplacement()
    {
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            VerifyStartupAsync(Original, Relay, new(0, Restart, ""), 200,
                () => Updated, (_, _) => Relay, _ => { cancel.Cancel(); return Task.CompletedTask; }, cancel.Token));
    }

    [Fact]
    public void JobTrackingAndStartupUseTheSameParentPidSnapshot()
    {
        Assert.True(ProcessAncestry.SnapshotParentIds().GetValueOrDefault(Environment.ProcessId) > 0);
    }
}

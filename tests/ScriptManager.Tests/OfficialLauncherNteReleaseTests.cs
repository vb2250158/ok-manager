using System.Diagnostics;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherNteReleaseTests
{
    private static readonly OfficialLauncherProfile Profile = new(
        Path.GetFullPath("game/NTELauncher.exe"), Path.GetFullPath("game/client/HTGame.exe"),
        Path.GetFullPath("game/launcher/NTEGame.exe"), UiLauncherSha256: new string('a', 64));
    private static readonly OfficialLauncherProfile Enabled = Profile with
        { CloseStartedClient = true, CloseVerifiedNteClient = true };
    private static readonly StartupOrigin Origin = new(new(17, 18, 19, Profile.UiLauncherPath!), 100);
    private static readonly Window Client = new(51, 65, 130, Profile.ClientPath);
    private const string Returned = "OK_MANAGER_WORKER_RETURNED ok-nte";
    private const string Proof = "OK_MANAGER_RELEASE_IDLE_V1 17 1000 finished";

    [Fact]
    public void RequiresTheOriginalPinnedDesktopStartWithoutUpdate()
    {
        static NteProgress Start() => new() { CleanStart = true };
        Assert.False(Profile.CloseVerifiedNteClient);
        Assert.False(CanBindNte(Profile, true, true, new(), Origin, Client));
        Assert.True(CanBindNte(Profile, true, true, Start(), Origin, Client));
        Assert.False(CanBindNte(Profile, false, true, Start(), Origin, Client));
        Assert.False(CanBindNte(Profile, true, false, Start(), Origin, Client));
        Assert.False(CanBindNte(Profile, true, true, null, Origin, Client));
        Assert.False(CanBindNte(Profile, true, true, new() { CleanStart = true, UpdateSent = true }, Origin, Client));
        Assert.False(CanBindNte(Profile, true, true, Start(), null, Client));
        Assert.False(CanBindNte(Profile, true, true, Start(), Origin, Client with { Created = 100 }));
        Assert.False(CanBindNte(Profile, true, true, Start(), Origin, Client with { Created = 99 }));
        Assert.False(CanBindNte(Profile, true, true, Start(), Origin, Client with { Image = Profile.LauncherPath }));
        Assert.False(CanBindNte(Profile with { UiLauncherSha256 = null }, true, true, Start(), Origin, Client));
        Assert.False(CanBindNte(Profile, true, true, Start(), new(Origin.Host with { Image = Profile.LauncherPath }, 100), Client));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task TheActualClickMustUseThePinnedPairAndFollowNoUpdate(bool paired, bool updated, bool eligible)
    {
        var button = new NteControl(Origin.Host.Pid, 0, "B", 50000, new(100, 200, 300, 60), true, false, "开始游戏");
        var launch = new Observation(Step.Start, () => { }, LauncherOwner: Origin.Host)
        {
            Nte = paired ? new(button, button with { Type = 50020, Id = "T" }) : null
        };
        var sequence = new Queue<Observation>();
        if (updated) sequence.Enqueue(new(Step.Update, () => { }));
        sequence.Enqueue(launch);
        sequence.Enqueue(new(Step.Ready, Client: Client));
        sequence.Enqueue(new(Step.Ready, Client: Client));
        var progress = new NteProgress();
        var sent = false;
        var observed = await WaitForClientAsync(sequence.Dequeue, _ => Task.CompletedTask, _ => { },
            default, () => sent = true, nte: progress);
        Assert.True(sent);
        Assert.Equal(eligible, CanBindNte(Profile, true, sent, progress, Origin, observed));
    }

    [Fact]
    public async Task OpeningUnboundSettingsDoesNotMaterializeAnEnvironmentForRunAs()
    {
        var settings = new ProcessStartInfo("ok-nte.exe") { UseShellExecute = true, Verb = "runas" };
        // No process or UAC prompt is needed to detect this Windows launch regression.
        var field = typeof(ProcessStartInfo).GetField("_environmentVariables",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        Assert.Null(await PrepareHelperAsync("ok-nte", null, settings, default));
        Assert.Null(field.GetValue(settings));
        await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareHelperAsync("ok-nte", Profile, settings, default));
        Assert.Null(field.GetValue(settings));
    }

    [Fact]
    public async Task EnvironmentIsBoundAtStartAndNeverInherited()
    {
        var helper = new ProcessStartInfo("python.exe");
        void Poison()
        {
            helper.Environment[NteRelease.Launched] = "1";
            helper.Environment[NteRelease.Switch] = "1";
        }
        void AssertClear()
        {
            Assert.False(helper.Environment.ContainsKey(NteRelease.Launched));
            Assert.False(helper.Environment.ContainsKey(NteRelease.Switch));
        }
        Poison();
        await PrepareHelperAsync("ok-nte", null, helper, default);
        AssertClear();
        foreach (var (key, value) in ClientEnvironment("ok-nte", Client)) helper.Environment[key] = value;
        var release = new NteRelease(Enabled, Origin, Client, 1);
        Poison();
        Assert.Null(release.Bind(helper, null, null, () => true));
        AssertClear();
        Assert.Null(release.Bind(helper, null, "account", () => false));
        AssertClear();
        Assert.Null(release.Bind(helper, null, "account", () => true));
        Assert.Equal("1", helper.Environment[NteRelease.Launched]);
        Assert.False(helper.Environment.ContainsKey(NteRelease.Switch));
        var capture = new RunCapture
        {
            FramesDirectory = Path.GetFullPath("report/frames"), GameWindow = new() { Process = "HTGame.exe" }, OnFrame = _ => { }
        };
        foreach (var old in new[] { Profile, Enabled with { CloseStartedClient = false },
                                     Enabled with { CloseVerifiedNteClient = false } })
        {
            Poison();
            Assert.Null(new NteRelease(old, Origin, Client, 1).Bind(helper, capture, "account", () => true));
            Assert.Equal("1", helper.Environment[NteRelease.Launched]);
            Assert.False(helper.Environment.ContainsKey(NteRelease.Switch));
        }
        helper.Environment["OK_MANAGER_SCRIPT_ID"] = "other";
        Assert.Null(release.Bind(helper, capture, "account", () => true));
        AssertClear();
        helper.Environment["OK_MANAGER_SCRIPT_ID"] = "ok-nte";
        var claim = release.Bind(helper, capture, "account", () => true);
        Assert.Equal("1", helper.Environment[NteRelease.Switch]);
        Assert.Equal("account", claim?.Account);
        helper.Environment["OK_MANAGER_CLIENT_CREATED"] = "131";
        Assert.Null(release.Bind(helper, capture, "account", () => true));
        AssertClear();
    }

    private sealed class EmptyListJob(int? count) : IProcessJob
    {
        public int ActiveProcessCount => count ?? throw new System.ComponentModel.Win32Exception();
        public IReadOnlyList<int> GetProcessIds() => [];
        public IReadOnlyList<JobProcessInfo> GetProcesses() => [];
        public void AssignProcess(Process process) => throw new NotSupportedException();
        public void AssignProcessHandle(nint handle) => throw new NotSupportedException();
        public void KeepProcessesOnClose() => throw new NotSupportedException();
        public void Terminate(uint exitCode = 1) => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public void OnlyTheTerminalPairFromASuccessfulDrainedAndUnrecordedRunIsEligible()
    {
        CloseRequest Observe(params string[] lines)
        {
            var request = new CloseRequest(Client, true) { Nte = new(Enabled, Origin, Client, 1) };
            foreach (var line in lines) request.ObserveOutput(line);
            return request;
        }
        using var ended = new EmptyListJob(0);
        using var unknown = new EmptyListJob(null);
        using var busy = new EmptyListJob(1);
        Assert.True(Observe("ordinary", Returned, Proof, " ").AcceptNte(0, true, true, ended));
        Assert.False(Observe(Returned, Proof).TryAcceptFailureProof(2, true));
        Assert.False(Observe(Returned, Proof).AcceptNte(1, true, true, ended));
        Assert.False(Observe(Returned, Proof).AcceptNte(0, false, true, ended));
        Assert.False(Observe(Returned, Proof).AcceptNte(0, true, false, ended));
        Assert.False(Observe(Returned, Proof).AcceptNte(0, true, true, null));
        Assert.False(Observe(Returned, Proof).AcceptNte(0, true, true, busy));
        Assert.False(Observe(Returned, Proof).AcceptNte(0, true, true, unknown));
        Assert.False(Observe(Proof).AcceptNte(0, true, true, ended));
        Assert.False(Observe(Returned, Proof, "late").AcceptNte(0, true, true, ended));
        Assert.False(Observe(Returned, Proof, Proof).AcceptNte(0, true, true, ended));
        Assert.False(Observe(Proof, Returned, Proof).AcceptNte(0, true, true, ended));
        Assert.False(Observe("OK_MANAGER_RELEASE_IDLE_V1 malformed", Returned, Proof).AcceptNte(0, true, true, ended));
        Assert.False(Observe("OK_MANAGER_CLIENT_IDLE", Returned, Proof).AcceptNte(0, true, true, ended));
        Assert.False(Observe("OK_MANAGER_WORKER_RETURNED other", Returned, Proof).AcceptNte(0, true, true, ended));
        Assert.False(Observe(Returned, Returned, Proof).AcceptNte(0, true, true, ended));
        Assert.False(Observe(Returned, "OK_MANAGER_CLIENT_IDLE").AcceptNte(0, true, true, ended));
    }

    [Fact]
    public void InterveningDesktopRunInvalidatesTheOldWindow()
    {
        var inputs = new ResourceInputs(() => true);
        Assert.Null(inputs.SoleRun());
        long owner;
        var calls = 0;
        bool Post() => ++calls > 0;
        using (inputs.Enter(false))
        {
            owner = inputs.SoleRun()!.Value;
            Assert.False(inputs.PostIfIdle(owner, Post));
        }
        Assert.True(inputs.PostIfIdle(owner, Post));
        using (inputs.Enter(false))
        {
            Assert.False(inputs.PostIfIdle(owner, Post));
            using (inputs.Enter(false)) Assert.Null(inputs.SoleRun());
        }
        Assert.False(inputs.PostIfIdle(owner, Post));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task BothTheCurrentReceiptAndIndependentClaimAreRequired()
    {
        var end = DateTimeOffset.Now;
        var start = end.AddSeconds(-30);
        var reset = (end.Hour + 12) % 24;
        var calls = 0;
        var row = new RunHistoryItem
        {
            ScriptId = "ok-nte", Status = RunHistoryItemStatus.Succeeded, ExitCode = 0,
            AttemptId = Guid.NewGuid(), ReportId = Guid.NewGuid(), ReportPath = "current", RunCount = 1,
            AccountKey = Guid.NewGuid().ToString("N"), TargetKey = "desktop:MainDesktop", TaskName = "DailyRoutineTask",
            StartedAt = start.AddSeconds(-5), AssistantStartedAt = start, EndedAt = end,
            ResetHour = reset, GameDay = DailyResetSchedule.GetLogicalDate(start, reset),
            ClaimReason = "verified", Completed = true, ScreenshotMatched = true, PostClaimFile = "00002-game.jpg"
        };
        var run = new ScriptRunResult(row.ScriptId, 0, false)
        {
            ReportId = row.ReportId, ReportPath = row.ReportPath, AssistantStartedAt = start,
            NteClaim = new(row.AccountKey, row.ReportPath), RequestClose = _ => { calls++; return Task.FromResult("closed"); }
        };
        Assert.Null(await run.CloseClaimedClientAsync(row, new CancellationToken(true)));
        foreach (var other in new[]
        {
            run with { NteClaim = null, ClientIdle = true }, run with { PreflightFailed = true },
            run with { TimedOut = true }, run with { WasCancelled = true }, run with { ReportPath = "old" },
            run with { ReportId = Guid.NewGuid() }, run with { AssistantStartedAt = start.AddTicks(1) },
            run with { ExitCode = 2, IdleAfterFailure = true }
        }) Assert.Null(await other.CloseClaimedClientAsync(row, default));
        foreach (var mutate in new Action<RunHistoryItem>[]
        {
            r => r.AttemptId = Guid.Empty, r => r.AccountKey = "changed", r => r.TaskName = "other",
            r => r.Status = RunHistoryItemStatus.Failed, r => r.RunCount = 0, r => r.PostClaimFile = null,
            r => r.TargetKey = "desktop:ChildSession", r => r.Completed = false, r => r.ScreenshotMatched = false,
            r => r.GameDay = r.GameDay!.Value.AddDays(-1), r => r.ClaimReason = "post-claim-unverified"
        })
        {
            var bad = row.Snapshot();
            mutate(bad);
            Assert.Null(await run.CloseClaimedClientAsync(bad, default));
        }
        Assert.False(run.NteClaim.Matches(run, row, end.AddDays(1)));
        Assert.Equal("closed", await run.CloseClaimedClientAsync(row, default));
        Assert.Equal(1, calls);
    }
}

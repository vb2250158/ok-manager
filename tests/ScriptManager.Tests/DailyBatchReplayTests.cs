using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class DailyBatchReplayTests
{
    // Only observations, helper results and claim evidence are scripted. Nothing leaves this process.
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task FirstFreeDesktopAfterResetKeepsReceiptsAndRewardSkipsSeparate(int day, bool stopEarly)
    {
        const string failed = "ok-ap", late = "ok-nte", pending = "zzz-od", verified = "okww", tail = "ok-spa";
        var four = new DateTime(2040, 12, 31, 4, 0, 0, DateTimeKind.Local).AddDays(day);
        var five = four.AddHours(1);
        var now = four;
        static ScheduleGroup Group(string time, params string[] ids) => new()
        {
            Mode = PlanMode.Sequence, SkipCompleted = true, Times = [new() { Time = time }],
            Steps = ids.Select(id => new PlanTasks { Projects = { [id] = "sample" } }).ToList()
        };
        var state = new AppState { QueueAutoRunMode = QueueAutoRunMode.Scheduled, DailyResetHour = 4 };
        var settings = state.Scheduling;
        settings.AdvancedMode = true;
        settings.Groups = [Group("04:00", failed, pending, verified, verified, tail), Group("05:00", late)];
        var history = new RunHistoryEntry { IsQueueRun = true, StartedAt = four };
        var rows = history.Items;
        var target = ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop);
        static int Reset(string id) => id == late ? 5 : 4;
        DailyAttemptScope Scope(string id) => new(id, "sample", QueueAttempt.KeyFor(target), "A",
            DailyResetSchedule.GetLogicalDate(now, Reset(id)), Reset(id));
        HashSet<string> Successful() => GroupSchedulePlanner.SuccessfulProjects([history], now, state, Reset);
        static DailyClaimResult Replay(RunHistoryItem row) => row.ScriptId == verified
            ? new(true, true, "verified", "claimed.jpg") : new(false, false, "unverified");

        using var stop = new CancellationTokenSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var launches = new List<string>();
        var closed = new List<string>();
        async Task Run(PlannedProject project)
        {
            var id = project.Id;
            var start = now;
            Assert.Equal("sample", project.Option);
            var client = new Window(1, 2, 3, "client.exe");
            var observations = new Queue<Observation>([
                new(Step.Launch, () => launches.Add(id)),
                new(Step.Update, () => now = now.AddSeconds(1)),
                new(Step.Start, () => now = now.AddSeconds(1)),
                new(Step.Ready, Client: client), new(Step.Ready, Client: client)
            ]);
            Assert.Equal(client, await WaitForClientAsync(observations.Dequeue,
                _ => Task.CompletedTask, _ => { }, stop.Token));
            if (id == late) await release.Task;
            var result = new ScriptRunResult(id, id == failed ? 2 : id == late ? -1 : 0, false)
            {
                ReportId = Guid.NewGuid(), ReportPath = "report.html", PreflightFailed = id == late,
                AssistantStartedAt = id == late ? null : now,
                RequestClose = _ => { closed.Add(id); return Task.FromResult("closed"); }
            };
            if (id == failed) now = five.AddSeconds(1);
            var row = new QueueAttempt(start, 1).Record(target, new RunHistoryItem
            {
                ScriptId = id, TaskName = project.Option, StartedAt = start, EndedAt = now,
                Status = result.GetHistoryStatus(), ExitCode = result.ExitCode,
                ReportId = result.ReportId, ReportPath = result.ReportPath
            });
            if (DailyAttemptPolicy.RecordReceipt(row, Scope(id), result, rows, []) != null)
            {
                var claim = DailyAttemptPolicy.VerifySafely(row, Replay);
                row.Completed = claim.Completed;
                row.ScreenshotMatched = claim.ScreenshotMatched;
                row.PostClaimFile = claim.PostClaimFile;
            }
            rows.Add(row);
            await result.CloseClaimedClientAsync(row, stop.Token);
            if (stopEarly && id == verified) stop.Cancel();
        }

        var runs = new List<Task>();
        PlanDispatcher dispatcher = null!;
        dispatcher = new PlanDispatcher(id => Successful().Contains(id), stepFinished: Poll);
        void Poll()
        {
            var due = GroupSchedulePlanner.FindDue(settings, now);
            if (due == null) return;
            var flows = due.BuildFlows(Successful().Contains, Supports);
            due.MarkFired();
            runs.Add(dispatcher.RunAsync(flows, _ => [], Run, stop.Token, _ => ExecutionSessionMode.MainDesktop));
        }

        Assert.False(GroupSchedulePlanner.AllowPower(state, four, now));
        Poll();
        try { Assert.Equal([failed, late], launches); } // Late launch owns the desktop until release.
        finally { release.SetResult(); }
        await Task.WhenAll(runs).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, runs.Count);
        Assert.Null(GroupSchedulePlanner.FindDue(settings.Clone(), now));
        string[] expected = stopEarly ? [failed, late, pending, verified] : [failed, late, pending, verified, tail];
        Assert.Equal(expected, launches);
        Assert.Equal(expected, rows.Select(r => r.ScriptId));
        Assert.Equal(1, rows[0].RunCount);
        Assert.Null(rows[1].RunCount);
        Assert.Null(rows[1].AssistantStartedAt);
        Assert.Equal(verified, Assert.Single(closed));

        bool Skip(DailyAttemptScope scope) =>
            DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true), scope, rows, [], now, Replay);
        Assert.Contains(pending, Successful());
        Assert.False(Skip(Scope(pending)));
        Assert.False(Skip(Scope(failed)));
        Assert.False(Skip(Scope(late)));
        Assert.True(Skip(Scope(verified)));
        Assert.False(Skip(Scope(verified) with { AccountKey = "B" }));
        Assert.False(settings.ShouldStartPowerCountdown(true, stop.IsCancellationRequested, rows.Count));
        settings.PowerAction = PostQueuePowerAction.Sleep; // Policy only, no system or scheduler calls.
        Assert.True(GroupSchedulePlanner.AllowPower(state, five, now));
        Assert.Equal(!stopEarly, settings.ShouldStartPowerCountdown(true, stop.IsCancellationRequested, rows.Count));
        now = four.AddDays(1);
        Assert.Empty(Successful());
        Assert.False(Skip(Scope(verified)));
        Assert.NotNull(GroupSchedulePlanner.FindDue(settings, now));
    }
}

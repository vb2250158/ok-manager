using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public class ScheduledQueueReplayTests
{
    private static readonly DateTime Four = new(2026, 12, 21, 4, 0, 0, DateTimeKind.Local);
    private static ScheduledRunTime At(string time, string id) => new()
    {
        Time = time, Tasks = new PlanTasks { Projects = { [id] = null } }
    };

    [Fact]
    public async Task DisabledAndUnconfiguredPlansStayIdleAndFiredMinutesSurviveRestart()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new StateStoreService(new AppPaths(folder.FullName));
            var state = store.Load();
            Assert.Equal(QueueAutoRunMode.Never, state.QueueStartMode);
            Assert.Empty(state.ActiveSchedule());
            Assert.Null(GroupSchedulePlanner.FindDue(state.Scheduling, Four));
            state.Scheduling.Groups.Add(new ScheduleGroup
            {
                Mode = PlanMode.Timeline, Times = [At("04:00", "early"), At("05:00", "late")]
            });
            Assert.Empty(state.ActiveSchedule());
            state.QueueAutoRunMode = QueueAutoRunMode.Scheduled;
            Assert.Null(GroupSchedulePlanner.FindDue(state.Scheduling, Four.AddSeconds(-1)));
            var first = GroupSchedulePlanner.FindDue(state.Scheduling, Four)!;
            Assert.Equal("early", Assert.Single(first.SelectProjects(_ => false)));
            first.MarkFired();
            await store.SaveAsync(state);
            var settings = store.Load().Scheduling;
            Assert.Null(GroupSchedulePlanner.FindDue(settings, Four.AddSeconds(59)));
            Assert.Null(GroupSchedulePlanner.FindDue(settings, Four.AddMinutes(1)));
            var second = GroupSchedulePlanner.FindDue(settings, Four.AddHours(1))!;
            Assert.Equal("late", Assert.Single(second.SelectProjects(_ => false)));
            Assert.NotNull(GroupSchedulePlanner.FindDue(settings, Four.AddDays(1)));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void AnUnconfiguredOrDisabledWakeCannotStartAnUnrelatedQueue()
    {
        var state = new AppState();
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four));
        var plan = new ScheduleGroup { Mode = PlanMode.Timeline, Times = [At("04:00", "early")] };
        state.Scheduling.Groups.Add(plan);
        state.QueueAutoRunMode = QueueAutoRunMode.ImmediateOnStart;
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four));
        state.QueueAutoRunMode = QueueAutoRunMode.Scheduled;
        plan.Enabled = false;
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four));
        plan.Enabled = true;
        plan.Times[0].Enabled = false;
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four));
        plan.Times[0].Enabled = true;
        plan.Times[0].Tasks.Projects.Clear();
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void ExitOnThePreviousGameDayCannotSuppressTheMorningSlot(int reset)
    {
        var state = new AppState
        {
            QueueAutoRunMode = QueueAutoRunMode.Scheduled, DailyResetHour = reset,
            LastCompletedQueueLogicalDate = "2026-12-20", LastExitedAfterQueueLogicalDate = "2026-12-20",
            Scheduling = new SchedulingSettings
            {
                WakeLeadMinutes = 5, Groups = [new() { Mode = PlanMode.Timeline, Times = [At("04:00", "early")] }]
            }
        };
        var lead = new DateTimeOffset(Four.AddMinutes(-5));
        Assert.True(QueueAutoRunScheduler.ShouldSkipAutoStart(
            state.LastCompletedQueueLogicalDate, state.LastExitedAfterQueueLogicalDate, lead, reset));
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, lead.AddSeconds(-1)));
        Assert.False(QueueAutoRunScheduler.ShouldSkipWake(state, lead));
        Assert.False(QueueAutoRunScheduler.ShouldSkipWake(state, lead.ToUniversalTime()));
        Assert.False(QueueAutoRunScheduler.ShouldSkipWake(state, Four.AddSeconds(59)));
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four.AddMinutes(1)));
        var batch = GroupSchedulePlanner.FindDue(state.Scheduling, Four)!;
        batch.MarkFired(); // A stop after dispatch never authorizes a second start.
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four.AddSeconds(59)));
    }

    [Fact]
    public void ALeadAcrossMidnightChecksTheWeekdayOfTheSlotAndRespectsSameDayExit()
    {
        var slot = At("00:00", "project");
        slot.Days = [DayOfWeek.Monday];
        var state = new AppState
        {
            QueueAutoRunMode = QueueAutoRunMode.Scheduled, DailyResetHour = 5,
            LastCompletedQueueLogicalDate = "2026-12-20", LastExitedAfterQueueLogicalDate = "2026-12-20",
            Scheduling = new SchedulingSettings
            {
                WakeLeadMinutes = 2, Groups = [new() { Mode = PlanMode.Timeline, Times = [slot] }]
            }
        };
        var sunday = Four.Date.AddMinutes(-2);
        Assert.False(QueueAutoRunScheduler.ShouldSkipWake(state, sunday));
        slot.Days = [DayOfWeek.Sunday];
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, sunday));
        slot.Time = "23:59";
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, sunday));
        state.LastExitedAfterQueueLogicalDate = null;
        Assert.False(QueueAutoRunScheduler.ShouldSkipWake(state, sunday));
    }

    [Fact]
    public void ReadingALegacyWakeDoesNotMigrateOrModifyLiveState()
    {
        var state = new AppState { Scheduling = new() { Times = [new() { Time = "04:00" }] } };
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four));
        state.AddedProjectIds = ["project"];
        state.Scripts["project"] = new() { QueueTask = "daily" };
        Assert.False(QueueAutoRunScheduler.ShouldSkipWake(state, Four));
        Assert.Single(state.Scheduling.Times);
        Assert.Empty(state.Scheduling.Groups);
        state.Scheduling.LastFiredSlot = ScheduledRunPlanner.FormatSlot(Four);
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four));
        Assert.Null(Assert.Single(state.Scheduling.Times).LastFiredSlot);
    }

    [Fact]
    public void FiringMondayDoesNotOverwriteTuesdayAtTheSameTime()
    {
        var monday = At("04:00", "early");
        var tuesday = At("04:00", "other");
        tuesday.Days = [DayOfWeek.Tuesday];
        tuesday.LastFiredSlot = ScheduledRunPlanner.FormatSlot(Four.AddDays(-6));
        var settings = new SchedulingSettings
        {
            Groups = [new() { Mode = PlanMode.Timeline, Times = [monday, tuesday] }]
        };
        var batch = GroupSchedulePlanner.FindDue(settings, Four)!;
        Assert.Equal("early", Assert.Single(batch.SelectProjects(_ => false)));
        batch.MarkFired();
        Assert.Equal(ScheduledRunPlanner.FormatSlot(Four), monday.LastFiredSlot);
        Assert.Equal(ScheduledRunPlanner.FormatSlot(Four.AddDays(-6)), tuesday.LastFiredSlot);
    }

    [Fact]
    public async Task MissingProjectAtSelectionOrAtDispatchCannotCancelNeighbors()
    {
        var plan = new ScheduleGroup
        {
            Mode = PlanMode.Sequence,
            Steps = new[] { "missing", "removed", "ready" }.Select(id => new PlanTasks { Projects = { [id] = null } }).ToList()
        };
        var flows = new ScheduledBatch(Four, [plan]).BuildFlows(_ => false, id => id != "missing");
        Assert.Equal(new[] { "removed", "ready" }, Assert.Single(flows).Projects.Select(p => p.Id));
        var devices = new Dictionary<string, string[]> { ["ready"] = [] };
        var failures = new List<string>();
        var launches = new List<string>();
        var runner = new PlanDispatcher(projectFailed: (p, _) => failures.Add(p.Id));
        await runner.RunAsync(flows, p => devices[p.Id], p =>
        {
            launches.Add(p.Id);
            return Task.CompletedTask;
        }, default);
        Assert.Equal("removed", Assert.Single(failures));
        Assert.Equal("ready", Assert.Single(launches));
    }

    [Fact]
    public async Task ProjectFaultIsReportedAndTheNextStepStillUsesTheSameDevice()
    {
        var flow = new PlanFlow("sequence", [[new("first", null)], [new("second", null)]]);
        var starts = new List<string>();
        var error = new InvalidOperationException("project failed");
        var errors = new List<Exception>();
        var dispatcher = new PlanDispatcher(projectFailed: (_, ex) => errors.Add(ex));
        var run = dispatcher.RunAsync([flow], _ => ["device"], project =>
        {
            starts.Add(project.Id);
            return project.Id == "first" ? Task.FromException(error) : Task.CompletedTask;
        }, default);
        await run.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Same(error, Assert.Single(errors));
        Assert.Equal(new[] { "first", "second" }, starts);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new PlanDispatcher().RunAsync([flow], _ => [], _ => Task.FromException(error), default));
    }

    [Fact]
    public void UpdateCheckCanClearInTheSameMinuteWithoutConsumingOrReplayingTheSlot()
    {
        var settings = new SchedulingSettings
        {
            Groups = [new() { Mode = PlanMode.Timeline, Times = [At("04:00", "project")] }]
        };
        var batch = GroupSchedulePlanner.FindDue(settings, Four)!;
        Assert.Equal(ScheduledAvailability.CheckingUpdate, batch.Availability(Four, false, [ScriptRunState.CheckingUpdate]));
        var next = Four + GroupSchedulePlanner.PollInterval;
        batch = GroupSchedulePlanner.FindDue(settings.Clone(), next)!;
        Assert.Equal(ScheduledAvailability.Ready, batch.Availability(next, false, [ScriptRunState.Idle]));
        batch.MarkFired();
        Assert.Null(GroupSchedulePlanner.FindDue(new() { Groups = [batch.Groups[0].Clone()] }, Four.AddSeconds(50)));

        var busy = GroupSchedulePlanner.FindDue(settings, Four.AddSeconds(45))!;
        Assert.Equal(ScheduledAvailability.Busy,
            busy.Availability(Four.AddSeconds(45), false, [ScriptRunState.CheckingUpdate]));
        busy.MarkFired();
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Four.AddSeconds(59)));
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Four.AddMinutes(1)));
    }

    [Theory]
    [InlineData(true, ScriptRunState.CheckingUpdate)]
    [InlineData(false, ScriptRunState.Running)]
    [InlineData(false, ScriptRunState.Stopping)]
    [InlineData(false, ScriptRunState.Installing)]
    [InlineData(false, ScriptRunState.Uninstalling)]
    public void AManualQueueOrAnotherOperationAlwaysWins(bool queueBusy, ScriptRunState state)
    {
        var batch = new ScheduledBatch(Four, []);
        Assert.Equal(ScheduledAvailability.Busy,
            batch.Availability(Four, queueBusy, [ScriptRunState.CheckingUpdate, state]));
    }

    [Fact]
    public async Task ProjectResetFollowsItsProfileAcrossCleanupAndReload()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(folder.FullName);
            var profiles = Directory.CreateDirectory(Path.Combine(folder.FullName, "custom", "claim-profiles"));
            File.WriteAllText(Path.Combine(profiles.FullName, "early.json"), """{"ScriptId":"early","ResetHour":4}""");
            var state = new AppState { DailyResetHour = 5 };
            var store = new StateStoreService(paths);
            int Hour(string id) => DailyClaimVerifier.ResolveResetHour(paths, id, state.DailyResetHour);
            var before = new DateTimeOffset(Four.AddSeconds(-1));
            var history = new List<RunHistoryEntry>
            {
                new() { IsQueueRun = true, StartedAt = before, Items =
                [
                    new() { ScriptId = "early", Status = RunHistoryItemStatus.Succeeded, Completed = false },
                    new() { ScriptId = "late", Status = RunHistoryItemStatus.Succeeded, Completed = false }
                ] }
            };
            HashSet<string> Completed(DateTimeOffset time) => GroupSchedulePlanner.SuccessfulProjects(history, time, state, Hour);
            Assert.Equal(2, Completed(before).Count);
            Assert.Equal("late", Assert.Single(Completed(Four)));
            history.Add(new() { IsQueueRun = true, StartedAt = Four, Items =
                [new() { ScriptId = "early", Status = RunHistoryItemStatus.Succeeded, Completed = false }] });
            DailyResetSchedule.PreserveQueueProgress(history, Four.AddMinutes(1), state, Hour);
            history.Clear();
            await store.SaveAsync(state);
            state = store.Load();
            Assert.Equal(2, Completed(Four.AddMinutes(59)).Count);
            Assert.Equal("early", Assert.Single(Completed(Four.AddHours(1))));
            DailyResetSchedule.PreserveQueueProgress(history, Four.AddHours(1), state, Hour);
            Assert.Equal("early", Assert.Single(Completed(Four.AddHours(2))));
            Assert.Empty(Completed(Four.AddDays(1)));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task EightStepQueueIsolatesFaultsAndTimeoutsAndStartsFreshNextDay()
    {
        var ids = Enumerable.Range(1, 8).Select(i => $"game-{i}").ToArray();
        var plan = new ScheduleGroup
        {
            Mode = PlanMode.Sequence, SkipCompleted = true, Times = [new() { Time = "04:00" }],
            Steps = ids.Select(id => new PlanTasks { Projects = { [id] = null } }).ToList()
        };
        var state = new AppState { DailyResetHour = 4, QueueAutoRunMode = QueueAutoRunMode.Scheduled,
            Scheduling = new SchedulingSettings { Groups = [plan] } };
        var entry = new RunHistoryEntry { IsQueueRun = true, StartedAt = Four };
        bool Successful(string id, DateTime now) => GroupSchedulePlanner.SuccessfulProjects(
            [entry], now, state, _ => state.DailyResetHour).Contains(id);
        var batch = GroupSchedulePlanner.FindDue(state.Scheduling, Four)!;
        var flows = batch.BuildFlows(id => Successful(id, Four), _ => true);
        Assert.Equal(8, Assert.Single(flows).Steps.Count);
        batch.MarkFired();
        var starts = new List<string>();
        var errors = new List<Exception>();
        var dispatcher = new PlanDispatcher(id => Successful(id, Four), (p, error) =>
        {
            errors.Add(error);
            entry.Items.Add(new() { ScriptId = p.Id, Status = RunHistoryItemStatus.Failed });
        });
        await dispatcher.RunAsync(flows, _ => ["device"], p =>
        {
            starts.Add(p.Id);
            if (p.Id == ids[1]) throw new InvalidOperationException("failed");
            if (p.Id == ids[2]) return Task.FromException(new TimeoutException());
            entry.Items.Add(new() { ScriptId = p.Id, Status = RunHistoryItemStatus.Succeeded });
            return Task.CompletedTask;
        }, default).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(ids, starts);
        Assert.Collection(errors, ex => Assert.IsType<InvalidOperationException>(ex), ex => Assert.IsType<TimeoutException>(ex));
        Assert.Equal(6, ids.Count(id => Successful(id, Four)));
        Assert.Null(GroupSchedulePlanner.FindDue(state.Scheduling.Clone(), Four.AddSeconds(59)));
        var tomorrow = Four.AddDays(1);
        var next = GroupSchedulePlanner.FindDue(state.Scheduling, tomorrow)!;
        Assert.Equal(ids, next.BuildFlows(id => Successful(id, tomorrow), _ => true)
            .SelectMany(flow => flow.Projects).Select(p => p.Id));
    }

    [Fact]
    public async Task OverlappingPlansShareOfficialLauncherInputOnlyWithinOneSession()
    {
        var starts = new List<string>();
        var errors = new List<Exception>();
        var runner = new PlanDispatcher(projectFailed: (_, ex) => errors.Add(ex));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Launch(string id, ExecutionSessionMode session = ExecutionSessionMode.MainDesktop) =>
            runner.RunAsync([new PlanFlow(id, [[new(id, null)]])], _ => [], p =>
            {
                starts.Add(p.Id);
                return p.Id == "okww" ? release.Task : Task.CompletedTask;
            }, default, _ => session);
        var first = Launch("okww");
        var next = Launch("ok-nte");
        await Launch("ok-ap", ExecutionSessionMode.ChildSession);
        await Launch("background");
        Assert.False(next.IsCompleted);
        Assert.Equal(new[] { "okww", "ok-ap", "background" }, starts);
        release.SetException(new TimeoutException());
        await Task.WhenAll(first, next).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsType<TimeoutException>(Assert.Single(errors));
        Assert.Equal("ok-nte", starts.Last());
    }

    [Fact]
    public async Task CancellationReleasesInputAndNeverRunsTheWaitingProject()
    {
        var starts = new List<string>();
        var runner = new PlanDispatcher();
        using var stop = new CancellationTokenSource();
        var flows = new PlanFlow[]
        {
            new("one", [[new("okww", null)]]),
            new("two", [[new("ok-nte", null)]])
        };
        var run = runner.RunAsync(flows, _ => [], p =>
        {
            starts.Add(p.Id);
            return Task.Delay(Timeout.Infinite, stop.Token);
        }, stop.Token, _ => ExecutionSessionMode.MainDesktop);
        Assert.Equal("okww", Assert.Single(starts));
        stop.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("okww", Assert.Single(starts));
        await runner.RunAsync([flows[1]], _ => [], p =>
        {
            starts.Add(p.Id);
            return Task.CompletedTask;
        }, default, _ => ExecutionSessionMode.MainDesktop).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(new[] { "okww", "ok-nte" }, starts);
    }

    [Fact]
    public async Task ExplicitStopCancelsFollowingStepsWithoutReportingAFault()
    {
        using var stop = new CancellationTokenSource();
        var flow = new PlanFlow("test", [[new("first", null)], [new("second", null)]]);
        var starts = new List<string>();
        var errors = new List<Exception>();
        await new PlanDispatcher(projectFailed: (_, ex) => errors.Add(ex)).RunAsync([flow], _ => [], p =>
        {
            starts.Add(p.Id);
            stop.Cancel();
            return Task.FromCanceled(stop.Token);
        }, stop.Token);
        Assert.Equal("first", Assert.Single(starts));
        Assert.Empty(errors);
    }
}

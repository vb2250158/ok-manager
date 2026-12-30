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
            state.Scheduling.AdvancedMode = true;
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
        state.Scheduling.AdvancedMode = true;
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
                AdvancedMode = true,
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
                AdvancedMode = true,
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

    [Theory]
    [InlineData(59, true)]
    [InlineData(60, false)]
    [InlineData(61, false)]
    public void EnablingKeptPlansOnlySelectsFutureSlots(int minutes, bool laterExpected)
    {
        var state = new AppState { QueueAutoRunMode = QueueAutoRunMode.Scheduled,
            AddedProjectIds = ["early"], Scripts = { ["early"] = new() { QueueTask = "daily" } } };
        var settings = state.Scheduling;
        foreach (var (id, hour) in new[] { ("early", "04:00"), ("late", "05:00") })
            settings.Groups.Add(new() { Mode = PlanMode.Sequence, Times = [new() { Time = hour }],
                Steps = [new() { Projects = { [id] = "daily" } }] });
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four));
        Assert.Null(settings.SimpleTime);
        settings.InitializeSimpleTime(state.QueuedTasks(), Four.AddHours(-1));
        Assert.False(settings.AdvancedMode);
        Assert.Empty(state.ActiveSchedule());
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Four));
        Assert.Equal(2, settings.Groups.Count);
        var later = Four.AddHours(1);
        settings.SetAdvancedMode(true, Four.AddMinutes(minutes));
        var due = GroupSchedulePlanner.FindDue(settings, later.AddMinutes(1));
        Assert.Equal(laterExpected, due != null);
        if (due != null)
        {
            Assert.Equal(later, due.Slot);
            Assert.Equal("late", Assert.Single(due.SelectProjects(_ => false)));
            due.MarkFired();
        }
        Assert.Null(GroupSchedulePlanner.FindDue(settings.Clone(), later.AddMinutes(2)));
        Assert.Equal(["early", "late"], settings.Groups.SelectMany(g => g.Steps).SelectMany(t => t.Projects.Keys));
        Assert.Equal("early", Assert.Single(state.QueuedTasks()).Key);
    }

    [Theory]
    [InlineData(false, ScheduledAvailability.Ready, ScheduleDecision.NoProjects)]
    [InlineData(true, ScheduledAvailability.Busy, ScheduleDecision.Busy)]
    [InlineData(true, ScheduledAvailability.Ready, ScheduleDecision.Requested)]
    public void SimpleRunsUseTheLiveQueueWithoutPlanFiltersOrRepeatedWake(bool queued,
        ScheduledAvailability availability, ScheduleDecision expected)
    {
        var state = new AppState { QueueAutoRunMode = QueueAutoRunMode.Scheduled };
        state.AddedProjectIds.Add("live");
        state.Scripts["live"] = new() { QueueTask = queued ? "daily" : null };
        var settings = state.Scheduling;
        settings.SimpleTime = new() { Time = "04:00" };
        settings.Groups.Add(new() { Mode = PlanMode.Timeline, Times = [At("04:00", "hidden")] });
        Assert.Equal(!queued, QueueAutoRunScheduler.ShouldSkipWake(state, Four));
        var batch = GroupSchedulePlanner.FindDue(settings, Four)!;
        Assert.True(batch.UsesQueue);
        IReadOnlyList<ScheduledDispatch> Decide(ScheduledAvailability status) => batch.Decide(status,
            _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(),
            hasQueuedProjects: state.QueuedTasks().Count != 0);
        if (queued) Assert.Empty(Decide(ScheduledAvailability.CheckingUpdate));
        var decision = Assert.Single(Decide(availability));
        Assert.Equal(expected, decision.Decision);
        Assert.Equal(Four, decision.Slot);
        Assert.Empty(decision.Flows);
        batch.MarkFired();
        Assert.Null(settings.Groups[0].Times[0].LastFiredSlot);
        Assert.Null(GroupSchedulePlanner.FindDue(settings.Clone(), Four.AddSeconds(59)));
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four));
        // An intervening older version could have run a hidden plan instead.
        settings.SimpleTime.LastFiredSlot = null;
        settings.Groups[0].Times[0].LastFiredSlot = ScheduledRunPlanner.FormatSlot(Four);
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four));
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Four));
    }

    [Theory]
    [InlineData(720, 2)]
    [InlineData(721, 1)]
    [InlineData(780, 1)]
    [InlineData(781, 0)]
    public void CatchUpLimitAppliesIndependentlyAtEachOriginalMinute(int delay, int count)
    {
        var settings = CatchUpMorning();
        var now = Four.AddMinutes(delay);
        var batch = GroupSchedulePlanner.FindDue(settings, now);
        Assert.Equal(count, batch?.Groups.Count ?? 0);
        if (count == 1) Assert.Equal("late", Assert.Single(batch!.SelectProjects(_ => false)));
        batch?.MarkFired();
        Assert.Null(GroupSchedulePlanner.FindDue(settings.Clone(), now));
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
            AdvancedMode = true,
            Groups = [new() { Mode = PlanMode.Timeline, Times = [monday, tuesday] }]
        };
        var batch = GroupSchedulePlanner.FindDue(settings, Four)!;
        Assert.Equal("early", Assert.Single(batch.SelectProjects(_ => false)));
        batch.MarkFired();
        Assert.Equal(ScheduledRunPlanner.FormatSlot(Four), monday.LastFiredSlot);
        Assert.Equal(ScheduledRunPlanner.FormatSlot(Four.AddDays(-6)), tuesday.LastFiredSlot);
    }

    private static SchedulingSettings CatchUpMorning() => new()
    {
        CatchUpSince = ScheduledRunPlanner.FormatSlot(Four.AddDays(-1)),
        AdvancedMode = true,
        Groups =
        [
            new() { Mode = PlanMode.Timeline, Name = "later", Times = [At("05:00", "late")] },
            new() { Mode = PlanMode.Timeline, Name = "earlier", Times = [At("04:00", "early")] }
        ]
    };

    [Theory]
    [InlineData(60)]
    [InlineData(72)]
    [InlineData(720)]
    public void MixedSlotsKeepOriginalDispatchAndReceiptTimesAcrossRestart(int minutesLate)
    {
        var settings = CatchUpMorning();
        var now = Four.AddMinutes(minutesLate);
        var batch = GroupSchedulePlanner.FindDue(settings, now)!;
        var decisions = batch.Decide(ScheduledAvailability.Ready, _ => new HashSet<string>(), _ => true);
        Assert.Equal([Four, Four.AddHours(1)], decisions.Select(d => d.Slot));
        Assert.All(decisions, d =>
        {
            Assert.Equal(ScheduleDecision.Requested, d.Decision);
            Assert.Equal(d.Slot, Assert.Single(d.Flows).ScheduledSlot);
        });
        Assert.Equal(["early", "late"], decisions.SelectMany(d => d.Flows).SelectMany(f => f.Projects).Select(p => p.Id));
        batch.MarkFired();
        Assert.Null(GroupSchedulePlanner.FindDue(settings.Clone(), now.AddMinutes(1)));
        Assert.Null(Assert.Single(new ScheduledBatch(now, [new() { ProjectIds = ["manual"] }])
            .BuildFlows(_ => false, _ => true)).ScheduledSlot);
    }

    [Theory]
    [InlineData(44, false, ScheduledAvailability.CheckingUpdate)]
    [InlineData(45, false, ScheduledAvailability.Busy)]
    [InlineData(0, true, ScheduledAvailability.Busy)]
    public void CatchUpDefersOnlyMetadataChecksAndNeverReopensConsumedSlots(
        int seconds, bool stopped, ScheduledAvailability expected)
    {
        var now = Four.AddMinutes(72).AddSeconds(seconds);
        var settings = CatchUpMorning();
        var batch = GroupSchedulePlanner.FindDue(settings, now)!;
        var status = batch.Availability(now, stopped, [ScriptRunState.CheckingUpdate]);
        Assert.Equal(expected, status);
        var decisions = batch.Decide(status, _ => new HashSet<string>(), _ => true);
        if (expected == ScheduledAvailability.CheckingUpdate)
        {
            Assert.Empty(decisions);
            batch = GroupSchedulePlanner.FindDue(settings, now + GroupSchedulePlanner.PollInterval)!;
            decisions = batch.Decide(batch.Availability(now, false, []), _ => new HashSet<string>(), _ => true);
            Assert.All(decisions, d => Assert.Equal(ScheduleDecision.Requested, d.Decision));
        }
        else Assert.All(decisions, d => Assert.Equal(ScheduleDecision.Busy, d.Decision));
        Assert.Equal(2, decisions.Count);
        batch.MarkFired();
        Assert.Null(GroupSchedulePlanner.FindDue(settings.Clone(), now.AddMinutes(1)));
    }

    [Fact]
    public void LateWakeRequiresAnInitializedEnabledUnconsumedSlotAndHonorsAnExplicitExit()
    {
        var state = new AppState { QueueAutoRunMode = QueueAutoRunMode.Scheduled, DailyResetHour = 4,
            Scheduling = CatchUpMorning() };
        var at = new DateTimeOffset(Four.AddMinutes(1));
        Assert.False(QueueAutoRunScheduler.ShouldSkipWake(state, at));
        state.Scheduling.CatchUpMissed = false;
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, at));
        state.Scheduling.CatchUpMissed = true;
        state.LastCompletedQueueLogicalDate = state.LastExitedAfterQueueLogicalDate = "2026-12-21";
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, at));
        state.LastExitedAfterQueueLogicalDate = null;
        GroupSchedulePlanner.FindDue(state.Scheduling, at.LocalDateTime)!.MarkFired();
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, at));
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(state, Four.AddHours(14)));
    }

    [Fact]
    public void DelayedPlansUseTheProjectResetAndAssistantStartForEachOriginalMinute()
    {
        var state = new AppState { Scheduling = CatchUpMorning(), DailyResetHour = 4 };
        var now = new DateTimeOffset(Four.AddHours(2));
        RunHistoryItem Success(string id, DateTime at) => new()
        {
            ScriptId = id, StartedAt = at.AddMinutes(-2), AssistantStartedAt = at, EndedAt = at.AddMinutes(1),
            Status = RunHistoryItemStatus.Succeeded
        };
        RunHistoryEntry[] history = [new() { IsQueueRun = true, Items =
            [Success("early", Four), Success("late", Four.AddMinutes(59)), Success("future", Four.AddHours(3))] }];
        IReadOnlySet<string> Done(DateTime slot) => GroupSchedulePlanner.SuccessfulProjects(history, now, state,
            id => id == "late" ? 5 : 4, new DateTimeOffset(slot));
        var batch = GroupSchedulePlanner.FindDue(state.Scheduling, now.LocalDateTime)!;
        var decisions = batch.Decide(ScheduledAvailability.Ready, Done, _ => true);
        Assert.Equal([ScheduleDecision.SucceededToday, ScheduleDecision.Requested], decisions.Select(d => d.Decision));
        Assert.Equal("late", Assert.Single(Assert.Single(decisions[1].Flows).Projects).Id);
        Assert.DoesNotContain("future", Done(Four));
        Assert.Contains("late", Done(Four)); // also check the day before the 05:00 reset
        var prior = CatchUpMorning();
        prior.Groups[0].Times[0].Time = "04:30";
        var earlier = GroupSchedulePlanner.FindDue(prior, now.LocalDateTime)!;
        var today = GroupSchedulePlanner.SuccessfulProjects(history, now, state, id => id == "late" ? 5 : 4);
        var priorDecisions = earlier.Decide(ScheduledAvailability.Ready, Done, _ => true, today.Contains);
        Assert.Equal([ScheduleDecision.SucceededToday, ScheduleDecision.SucceededForPlan],
            priorDecisions.Select(d => d.Decision));
        state.ClearedProgressAt = Four.AddHours(1);
        state.ClearedSuccessfulProjects = ["late"];
        decisions = batch.Decide(ScheduledAvailability.Ready, Done, id => id != "early");
        Assert.Equal([ScheduleDecision.NoProjects, ScheduleDecision.SucceededToday], decisions.Select(d => d.Decision));
        state.Scheduling.Groups[0].SkipCompleted = false;
        Assert.Equal(ScheduleDecision.Requested, batch.Decide(ScheduledAvailability.Ready, Done, _ => true)[1].Decision);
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
            AdvancedMode = true,
            Groups = [new() { Mode = PlanMode.Timeline, Times = [At("04:00", "project")] }]
        };
        var batch = GroupSchedulePlanner.FindDue(settings, Four)!;
        Assert.Equal(ScheduledAvailability.CheckingUpdate, batch.Availability(Four, false, [ScriptRunState.CheckingUpdate]));
        var next = Four + GroupSchedulePlanner.PollInterval;
        batch = GroupSchedulePlanner.FindDue(settings.Clone(), next)!;
        Assert.Equal(ScheduledAvailability.Ready, batch.Availability(next, false, [ScriptRunState.Idle]));
        batch.MarkFired();
        Assert.Null(GroupSchedulePlanner.FindDue(new() { AdvancedMode = true, Groups = [batch.Groups[0].Clone()] }, Four.AddSeconds(50)));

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
            Scheduling = new SchedulingSettings { AdvancedMode = true, Groups = [plan] } };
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

    [Theory]
    [InlineData(1, true)]
    [InlineData(59, true)]
    [InlineData(60, false)]
    public async Task StepBoundaryGivesAnUnpolledSlotTheNextFreeInput(int seconds, bool due)
    {
        var later = Four.AddHours(1);
        var settings = new SchedulingSettings
        {
            AdvancedMode = true,
            Groups = [new() { Mode = PlanMode.Timeline, Times = [At("05:00", "ok-nte")] }]
        };
        var now = later.AddSeconds(-2);
        var starts = new List<string>();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? added = null;
        PlanDispatcher runner = null!;
        Task Start(IReadOnlyList<PlanFlow> flows) => runner.RunAsync(flows, _ => [], p =>
        {
            starts.Add(p.Id);
            if (p.Id == "okww") return first.Task;
            accepted.TrySetResult();
            return p.Id == "ok-nte" ? release.Task : Task.CompletedTask;
        }, default, _ => ExecutionSessionMode.MainDesktop);
        void Check()
        {
            var batch = GroupSchedulePlanner.FindDue(settings, now);
            if (batch is null) return;
            var flows = batch.BuildFlows(_ => false, _ => true);
            batch.MarkFired();
            added = Start(flows);
        }
        runner = new PlanDispatcher(stepFinished: Check);
        var active = Start([new("sequence", [[new("okww", null)], [new("zzz-od", null)]])]);
        Check();
        Assert.Equal("okww", Assert.Single(starts));
        now = later.AddSeconds(seconds);
        first.SetResult();
        await accepted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        if (due) Assert.Equal(new[] { "okww", "ok-nte" }, starts);
        release.SetResult();
        await active.WaitAsync(TimeSpan.FromSeconds(2));
        if (added is not null) await added.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(due, added is not null);
        Assert.Equal("zzz-od", starts.Last());
        Assert.Equal(due ? 3 : 2, starts.Count);
    }

    [Fact]
    public async Task SynchronousAppendCannotRecursivelyPollOrDispatchTwice()
    {
        int checks = 0, starts = 0;
        var tasks = new List<Task>();
        PlanDispatcher dispatcher = null!;
        Task Start(string id) => dispatcher.RunAsync([new("step", [[new(id, null)]])],
            _ => [], _ => { starts++; return Task.CompletedTask; }, default);
        dispatcher = new PlanDispatcher(stepFinished: () =>
        {
            if (++checks == 1) tasks.Add(Start("appended"));
        });
        await Start("original");
        await Assert.Single(tasks);
        Assert.Equal((1, 2), (checks, starts));
        await Start("later");
        Assert.Equal((2, 3), (checks, starts));
    }

    [Theory]
    [InlineData(true, false, false, 8, 1)]
    [InlineData(true, false, false, 59, 1)]
    [InlineData(true, false, false, 60, 0)]
    [InlineData(true, true, false, 8, 0)]
    [InlineData(true, false, true, 8, 0)]
    [InlineData(true, true, true, 8, 0)]
    [InlineData(false, false, false, 8, 0)]
    [InlineData(false, false, true, 8, 0)]
    [InlineData(false, true, true, 8, 0)]
    public async Task OnlySuccessfulAutomaticReleaseCanStartTheStillCurrentMinute(
        bool timed, bool stopped, bool disconnectFails, int seconds, int expected)
    {
        var state = new AppState { QueueAutoRunMode = QueueAutoRunMode.Scheduled };
        var settings = state.Scheduling;
        settings.AdvancedMode = true;
        settings.Groups.Add(new() { Mode = PlanMode.Timeline,
            Times = [At("04:00", "original"), At("05:00", "next"), At("05:02", "independent")] });
        var later = Four.AddHours(1);
        var now = later.AddSeconds(2);
        var disconnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var error = new IOException("disconnect");
        bool busy = true;
        int starts = 0, releases = 0;
        var checks = new List<bool>();
        var handoff = new ScheduledQueueHandoff(interrupted =>
        {
            if (!busy) checks.Add(interrupted);
            var batch = GroupSchedulePlanner.FindDue(settings, now);
            if (batch is not null)
            {
                var ready = batch.Availability(now, interrupted || busy, []) == ScheduledAvailability.Ready;
                batch.MarkFired();
                if (ready) starts++;
            }
            return Task.CompletedTask;
        });
        // Poll between clearing the append delegate and resuming the outer queue's finally.
        if (timed) handoff.BeginClosing();
        await Task.Yield();
        await handoff.PollAsync();
        Assert.Equal(timed, GroupSchedulePlanner.FindDue(settings, now) is not null);
        var closing = handoff.FinishAsync(timed ? Four : null, () => disconnect.Task, () =>
        {
            Assert.Equal(timed, handoff.IsClosing);
            _ = handoff.PollAsync();
            busy = false;
            releases++;
            return Task.FromResult(stopped);
        });
        await handoff.PollAsync();
        Assert.Equal(timed, handoff.IsClosing);
        Assert.Equal(timed, GroupSchedulePlanner.FindDue(settings, now) is not null);
        now = later.AddSeconds(seconds);
        if (disconnectFails)
        {
            disconnect.SetException(error);
            Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => closing));
        }
        else
        {
            disconnect.SetResult();
            Assert.Equal(stopped, await closing);
        }
        Assert.False(handoff.IsClosing);
        if (timed) Assert.Equal(disconnectFails || stopped, Assert.Single(checks));
        else Assert.Empty(checks);
        Assert.Equal(1, releases);
        Assert.False(busy);
        Assert.Equal(expected, starts);
        await handoff.PollAsync();
        Assert.Equal(expected, starts);
        Assert.Equal(!timed || seconds < 60, settings.Groups[0].Times[1].LastFiredSlot is not null);
        Assert.False(GroupSchedulePlanner.AllowPower(state, Four, now));
        now = later.AddMinutes(2);
        await handoff.PollAsync();
        Assert.Equal(expected + 1, starts);
        Assert.True(GroupSchedulePlanner.AllowPower(state, now, now));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task EarlyDisconnectFailureIsDeferredUntilFinalRelease(bool idleAtEnd, bool failAgain)
    {
        var first = new IOException("early");
        var calls = 0;
        var session = new QueueChildSessionRelease(() =>
            ++calls == 1 ? Task.FromException(first) :
            failAgain ? Task.FromException(new IOException("late")) : Task.CompletedTask);

        // The remaining desktop work can proceed without reusing the broken child session.
        Assert.False(await session.DisconnectAsync(idle: true));
        Assert.Same(first, session.Error);
        Assert.False(await session.DisconnectAsync(idle: true));
        Assert.Equal(1, calls);
        var released = false;
        var handoff = new ScheduledQueueHandoff(_ =>
            throw new InvalidOperationException("Manual queues must not start a scheduled plan."));
        var result = handoff.FinishAsync(null,
            () => session.DisconnectAsync(idleAtEnd, final: true),
            () => { released = true; return Task.FromResult(false); });
        Assert.Same(first, await Assert.ThrowsAsync<IOException>(() => result));
        Assert.True(released);
        Assert.Equal(idleAtEnd ? 2 : 1, calls);
    }

    [Fact]
    public async Task HealthyChildSessionDisconnectsOnlyWhenIdle()
    {
        var calls = 0;
        var session = new QueueChildSessionRelease(() => { calls++; return Task.CompletedTask; });
        Assert.False(await session.DisconnectAsync(idle: false));
        Assert.True(await session.DisconnectAsync(idle: true));
        Assert.False(await session.DisconnectAsync(idle: false, final: true));
        Assert.Null(session.Error);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AnIncompleteAttemptCannotBeSkippedDuringAHistoryWrite()
    {
        var state = new AppState { QueueAutoRunMode = QueueAutoRunMode.Scheduled };
        state.Scheduling.AdvancedMode = true;
        state.Scheduling.Groups.Add(new() { Mode = PlanMode.Timeline, SkipCompleted = true,
            Times = [At("05:00", "partial"), At("05:00", "complete")] });
        var now = Four.AddHours(1);
        var pending = new RunHistoryEntry { IsQueueRun = true, IsIncomplete = true, StartedAt = Four };
        foreach (var id in new[] { "partial", "complete" })
            pending.Items.Add(new() { ScriptId = id, StartedAt = Four, EndedAt = now,
                AttemptId = Guid.NewGuid(), AttemptStartedAt = Four, ExpectedTargetCount = id == "partial" ? 2 : 1,
                TargetKey = "desktop", Status = RunHistoryItemStatus.Succeeded });
        var starts = new List<string>();
        var handoff = new ScheduledQueueHandoff(stopped =>
        {
            Assert.False(stopped);
            var completed = GroupSchedulePlanner.SuccessfulProjects([pending], now, state, _ => 4);
            var batch = GroupSchedulePlanner.FindDue(state.Scheduling, now);
            if (batch is null) return Task.CompletedTask;
            starts.AddRange(batch.SelectProjects(completed.Contains));
            batch.MarkFired();
            return Task.CompletedTask;
        });
        await handoff.FinishAsync(Four, () => Task.CompletedTask, () => Task.FromResult(false));
        Assert.Equal("partial", Assert.Single(starts));
        pending.IsIncomplete = false;
        await handoff.PollAsync();
        Assert.Single(starts);
        Assert.Null(GroupSchedulePlanner.FindDue(state.Scheduling, now.AddSeconds(59)));
    }

    [Fact]
    public async Task FailedReleaseUnblocksLaterPollingWithoutStartingTheNextQueue()
    {
        var calls = new List<bool>();
        var handoff = new ScheduledQueueHandoff(stopped =>
        {
            calls.Add(stopped);
            return Task.CompletedTask;
        });
        var error = new IOException("release");
        var failed = handoff.FinishAsync(Four, () => Task.CompletedTask, () => Task.FromException<bool>(error));
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => failed));
        Assert.Empty(calls);
        await handoff.PollAsync();
        Assert.False(Assert.Single(calls));
    }

    [Fact]
    public async Task StopCannotEnterTheNextStepOrItsTimeCheck()
    {
        using var stop = new CancellationTokenSource();
        int starts = 0, checks = 0;
        var runner = new PlanDispatcher(stepFinished: () => checks++);
        await runner.RunAsync([new("sequence", [[new("a", null)], [new("b", null)]])], _ => [], _ =>
        {
            starts++;
            stop.Cancel();
            return Task.CompletedTask;
        }, stop.Token);
        Assert.Equal(1, starts);
        Assert.Equal(0, checks);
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

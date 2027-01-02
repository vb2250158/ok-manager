using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Models.RunHistoryItemStatus;

namespace ScriptManager.Tests;

public sealed class QueueAttemptTests
{
    private static readonly DateTimeOffset Start = new(new DateTime(2026, 12, 22, 8, 0, 0, DateTimeKind.Local));
    private static readonly DateOnly Day = DailyResetSchedule.GetLogicalDate(Start);
    private static ExecutionTarget Emulator(string index) => ExecutionTarget.Emulator(
        new EmulatorInstanceInfo("mumu", EmulatorType.MuMu, "MuMu", "", index, "same name",
            EmulatorInstanceStatus.Offline, ""));

    private static RunHistoryItem Result(QueueAttempt attempt, string index, RunHistoryItemStatus status,
        DateTimeOffset? time = null) => attempt.Record(Emulator(index), new RunHistoryItem
    {
        ScriptId = "maa", StartedAt = time ?? Start, EndedAt = (time ?? Start).AddSeconds(1),
        Status = status, TaskName = "daily"
    });

    [Theory]
    [InlineData(Failed, Succeeded, false)]
    [InlineData(Cancelled, Succeeded, false)]
    [InlineData(Succeeded, Failed, false)]
    [InlineData(Failed, Failed, true)]
    public async Task OverlappingSlotsReloadOneQueueEntryBeforeThirdSlot(
        RunHistoryItemStatus firstStatus, RunHistoryItemStatus retryStatus, bool runThird)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(root.FullName);
            paths.EnsureDirectoriesExist();
            var plan = new ScheduleGroup { Mode = PlanMode.Timeline, SkipCompleted = true };
            foreach (var time in new[] { "08:00", "08:01", "08:02" })
                plan.Times.Add(new ScheduledRunTime { Time = time, Tasks = new() { Projects = { ["maa"] = null } } });
            var settings = new SchedulingSettings { AdvancedMode = true, Groups = [plan] };
            var entry = new RunHistoryEntry { IsQueueRun = true, StartedAt = Start };
            var state = new AppState();
            bool Done(string id) => GroupSchedulePlanner.SuccessfulProjects([entry], Day, state).Contains(id);
            var dispatcher = new PlanDispatcher(Done);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var starts = 0;
            Task Trigger(int minute)
            {
                var batch = GroupSchedulePlanner.FindDue(settings, Start.AddMinutes(minute).LocalDateTime)!;
                var flows = batch.BuildFlows(Done, _ => true);
                Assert.Single(flows);
                batch.MarkFired();
                return dispatcher.RunAsync(flows, _ => ["mumu::0", "mumu::1"], async _ =>
                {
                    var first = ++starts == 1;
                    var time = Start.AddMinutes(minute);
                    var attempt = new QueueAttempt(time, 2);
                    entry.Items.Add(Result(attempt, "0", Succeeded, time));
                    if (first) await release.Task;
                    entry.Items.Add(Result(attempt, "1", first ? firstStatus : retryStatus, time));
                }, default);
            }

            var firstRun = Trigger(0);
            Assert.False(Done("maa")); // One target has finished, the other is still running.
            var secondRun = Trigger(1);
            Assert.False(secondRun.IsCompleted);
            release.SetResult();
            await Task.WhenAll(firstRun, secondRun).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(firstStatus == Succeeded ? 1 : 2, starts);
            Assert.Equal(!runThird, Done("maa"));

            var now = Start.AddMinutes(2);
            entry.EndedAt = now;
            var store = new RunHistoryStoreService(paths);
            await store.AddAsync(entry, now);
            await store.IndexReady;
            var history = new RunHistoryStoreService(paths).Load(now);
            var stored = Assert.Single(history);
            Assert.Equal(starts, stored.Items.Select(i => i.AttemptId).Distinct().Count());
            var completed = GroupSchedulePlanner.SuccessfulProjects(history, Day, state);
            var third = GroupSchedulePlanner.FindDue(settings.Clone(), now.LocalDateTime)!;
            Assert.Equal(runThird, third.SelectProjects(completed.Contains).Contains("maa"));
            plan.SkipCompleted = false;
            Assert.Contains("maa", GroupSchedulePlanner.FindDue(settings, now.LocalDateTime)!
                .SelectProjects(completed.Contains));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("duplicate")]
    [InlineData("missing")]
    [InlineData("cancelled")]
    [InlineData("inconsistent")]
    [InlineData("different attempts")]
    public void IncompleteTargetsCannotCombineIntoASuccess(string scenario)
    {
        var attempt = new QueueAttempt(Start, 2);
        var items = new List<RunHistoryItem> { Result(attempt, "0", scenario == "partial" ? Failed : Succeeded) };
        if (scenario != "missing")
        {
            var other = scenario == "different attempts" ? new QueueAttempt(Start, 2) : attempt;
            items.Add(Result(other, scenario == "duplicate" ? "0" : "1", scenario == "cancelled" ? Cancelled : Succeeded));
        }
        if (scenario == "inconsistent") items[1].ExpectedTargetCount = 1;
        var entry = new RunHistoryEntry { StartedAt = Start, IsQueueRun = true, Items = items };
        var state = new AppState();
        Assert.Empty(GroupSchedulePlanner.SuccessfulProjects([entry], Day, state));
        Assert.NotEqual(Succeeded, DailyResetSchedule.GetQueueProgress([entry], Start, state)["maa"].Status);
        DailyResetSchedule.PreserveQueueProgress([entry], Start.AddMinutes(5), state);
        Assert.Empty(GroupSchedulePlanner.SuccessfulProjects([], Day, state));
    }

    [Fact]
    public void DesktopAndChildSessionHaveDistinctKeysAndCardShowsFailureDespiteLastTargetSuccess()
    {
        var attempt = new QueueAttempt(Start, 2);
        var main = attempt.Record(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop),
            new RunHistoryItem { ScriptId = "demo", Status = Failed, ErrorMessage = "failed", EndedAt = Start });
        var child = attempt.Record(ExecutionTarget.Desktop(ExecutionSessionMode.ChildSession),
            new RunHistoryItem { ScriptId = "demo", Status = Succeeded, EndedAt = Start.AddMinutes(1) });
        var entry = new RunHistoryEntry { IsQueueRun = true, Items = [main, child] };
        Assert.NotEqual(main.TargetKey, child.TargetKey);
        var card = DailyResetSchedule.GetLatestItemPerScriptForDay([entry], Start, new AppState())["demo"];
        Assert.Equal(Failed, card.Status);
        Assert.Equal("failed", card.ErrorMessage);
        Assert.Equal(Succeeded, child.Status);
        Assert.Empty(GroupSchedulePlanner.SuccessfulProjects([entry], Day, new AppState()));
    }

    [Fact]
    public void AllTargetsBelongToTheAttemptStartDayAcrossReset()
    {
        var start = Start.AddHours(-3).AddMinutes(-1);
        var attempt = new QueueAttempt(start, 2);
        var entry = new RunHistoryEntry
        {
            IsQueueRun = true, StartedAt = start,
            Items = [Result(attempt, "0", Succeeded, start), Result(attempt, "1", Succeeded, start.AddMinutes(2))]
        };
        Assert.Contains("maa", GroupSchedulePlanner.SuccessfulProjects([entry], Day.AddDays(-1), new AppState()));
        Assert.Empty(GroupSchedulePlanner.SuccessfulProjects([entry], Day, new AppState()));
    }

    [Fact]
    public async Task CleanupAndRestartKeepEarlierCompleteSuccessSeparateFromLatestFailure()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(root.FullName);
            paths.EnsureDirectoriesExist();
            var store = new RunHistoryStoreService(paths);
            var state = new AppState();
            var first = new QueueAttempt(Start, 2);
            var next = new QueueAttempt(Start.AddMinutes(1), 1);
            var now = Start.AddMinutes(3);
            await store.AddAsync(new RunHistoryEntry
            {
                IsQueueRun = true, StartedAt = Start, EndedAt = now,
                Items = [Result(first, "0", Succeeded), Result(first, "1", Succeeded),
                    Result(next, "0", Failed, Start.AddMinutes(1))]
            }, now);
            var history = store.ReadCleanupHistory();
            Assert.Equal(Failed, DailyResetSchedule.GetQueueProgress(history, now, state)["maa"].Status);
            DailyResetSchedule.PreserveQueueProgress(history, now, state);
            Assert.Empty(state.ClearedQueueTasks);
            await new StateStoreService(paths).SaveAsync(state);
            Assert.Equal(1, (await store.CleanAsync(ReportRange.All, now)).Entries);
            await store.IndexReady;
            var loaded = new StateStoreService(paths).Load();
            Assert.Empty(new RunHistoryStoreService(paths).Load(now));
            Assert.Contains("maa", GroupSchedulePlanner.SuccessfulProjects([], Day, loaded));
            DailyResetSchedule.PreserveQueueProgress([], now.AddMinutes(1), loaded);
            Assert.Contains("maa", GroupSchedulePlanner.SuccessfulProjects([], Day, loaded));
            Assert.Empty(GroupSchedulePlanner.SuccessfulProjects([], Day.AddDays(1), loaded));
            DailyResetSchedule.PreserveQueueProgress([], now.AddDays(1), loaded);
            Assert.Empty(loaded.ClearedSuccessfulProjects);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void LegacyMixedTargetsRemainRetryableAndStandaloneSuccessDoesNotCount()
    {
        var entry = new RunHistoryEntry
        {
            StartedAt = Start, IsQueueRun = true,
            Items = [new() { ScriptId = "maa", Status = Failed }, new() { ScriptId = "maa", Status = Succeeded }]
        };
        var single = new RunHistoryEntry
        {
            StartedAt = Start, IsQueueRun = false,
            Items = [Result(new QueueAttempt(Start, 1), "0", Succeeded)]
        };
        Assert.Empty(GroupSchedulePlanner.SuccessfulProjects([entry, single], Day, new AppState()));
        entry.Items.RemoveAt(0);
        Assert.Contains("maa", GroupSchedulePlanner.SuccessfulProjects([entry], Day, new AppState()));
    }
}

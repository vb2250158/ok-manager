using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public class GroupScheduleTests
{
    private static readonly DateTime Day = new(2026, 12, 15);
    private static ScheduledRunTime At(int hour, bool enabled = true) => new()
    {
        Time = $"{hour:D2}:00", Enabled = enabled, LastFiredSlot = ScheduledRunPlanner.FormatSlot(Day)
    };

    private static SchedulingSettings Example() => new()
    {
        AdvancedMode = true,
        Groups =
        [
            new() { Name = "Daily", ProjectIds = ["A"], Times = [At(8)] },
            new() { Name = "Event", ProjectIds = ["B"], SkipCompleted = false, Times = [At(12), At(18), At(23)] }
        ]
    };

    [Fact]
    public async Task LegacyGroupsKeepAutomaticStartsOnlyUntilExplicitlyDisabled()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(dir.FullName);
            var store = new StateStoreService(paths);
            File.WriteAllText(paths.StateFilePath, """
                {"queueAutoRunMode":"Never","scheduling":{"groups":[
                  {"name":"Daily","projectIds":["A","B"],"times":[{"time":"08:00"}]},
                  {"name":"Event","projectIds":["C"],"skipCompleted":false,"times":[{"time":"18:00"}]}
                ]}}
                """);
            var state = store.Load();
            var vm = new SchedulingViewModel(store, state, new PowerCountdownViewModel());
            Assert.True(vm.DailyRunEnabled);
            Assert.Empty(state.ActiveSchedule());
            vm.AdvancedMode = true;
            await store.SaveAsync(state);
            var loaded = store.Load();
            Assert.Equal(2, loaded.ActiveSchedule().Count());
            Assert.Equal(new[] { "A", "B" }, loaded.Scheduling.Groups[0].Steps.SelectMany(s => s.Projects.Keys));
            Assert.False(loaded.Scheduling.Groups[1].SkipCompleted);
            loaded.QueueAutoRunMode = QueueAutoRunMode.Never;
            await store.SaveAsync(loaded);
            Assert.Empty(store.Load().ActiveSchedule());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void GroupsFireIndependentlyAndSurviveReload()
    {
        var settings = Example();
        foreach (var hour in new[] { 8, 12, 18, 23 })
        {
            var now = Day.AddHours(hour);
            var batch = GroupSchedulePlanner.FindDue(settings, now)!;
            Assert.Equal(now, batch.Slot);
            Assert.Equal(hour == 8 ? "A" : "B", Assert.Single(batch.SelectProjects(_ => hour != 8)));
            batch.MarkFired();
            settings = settings.Clone();
            Assert.Null(GroupSchedulePlanner.FindDue(settings, now));
        }
    }

    [Fact]
    public void MissedTimesNeverStartLater()
    {
        var settings = Example();
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(20)));
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(18).AddMinutes(1)));
        var due = GroupSchedulePlanner.FindDue(settings, Day.AddHours(18).AddSeconds(59))!;
        Assert.Equal(18, due.Slot.Hour);
        due.MarkFired();
        Assert.Null(GroupSchedulePlanner.FindDue(settings.Clone(), Day.AddHours(18).AddSeconds(59)));
    }

    [Theory]
    [InlineData(59, false, 1)]
    [InlineData(59, true, 0)]
    [InlineData(60, false, 0)]
    public async Task ClosingAutomaticQueueRechecksOnlyTheLiveMinute(int seconds, bool stopped, int expected)
    {
        var settings = Example();
        var slot = Day.AddHours(12);
        var now = slot.AddSeconds(1);
        var starts = new List<DateTime>();
        var busy = true;
        var handoff = new ScheduledQueueHandoff(interrupted =>
        {
            if (GroupSchedulePlanner.FindDue(settings, now) is { } batch)
            {
                batch.MarkFired();
                if (!busy && !interrupted) starts.Add(batch.Slot);
            }
            return Task.CompletedTask;
        });

        handoff.BeginClosing();
        await handoff.PollAsync();
        await handoff.PollAsync();
        Assert.NotNull(GroupSchedulePlanner.FindDue(settings, now));
        busy = false;
        now = slot.AddSeconds(seconds);
        await handoff.FinishAsync(stopped);
        Assert.Equal(expected, starts.Count);
        await handoff.PollAsync();
        Assert.Equal(expected, starts.Count);
        now = Day.AddHours(18);
        await handoff.FinishAsync(false);
        Assert.Equal(expected, starts.Count);
        await handoff.PollAsync();
        Assert.Equal(now, starts.Last());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingSaveDoesNotHideTheHandoffOrLoseAStop(bool stopped)
    {
        var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<bool>();
        ScheduledQueueHandoff? handoff = null;
        handoff = new ScheduledQueueHandoff(interrupted =>
        {
            calls.Add(interrupted);
            if (calls.Count > 1) return Task.CompletedTask;
            _ = handoff!.PollAsync(); // No recursive dispatch inside the same check.
            return save.Task;
        });
        var pending = handoff.PollAsync();
        Assert.False(pending.IsCompleted);
        Assert.Single(calls);
        handoff.BeginClosing();
        await handoff.PollAsync();
        await handoff.FinishAsync(stopped);
        Assert.Equal([false, stopped], calls);
        save.SetResult();
        await pending;
    }

    [Fact]
    public void SimultaneousGroupsCombineOnceAndRepeatOverridesDailySkip()
    {
        var settings = Example();
        settings.Groups[0].ProjectIds.Add("B");
        settings.Groups[0].Times = [At(12), At(12)];
        var batch = GroupSchedulePlanner.FindDue(settings, Day.AddHours(12))!;
        Assert.Equal(2, batch.Groups.Count);
        Assert.Equal(2, batch.SelectProjects(_ => false).Count);
        Assert.Equal("B", Assert.Single(batch.SelectProjects(_ => true)));
        batch.MarkFired();
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(12)));
    }

    [Fact]
    public void PowerOnlyAfterFinalEnabledSlotAndWakeTriggersIgnoreEmptyGroups()
    {
        var settings = Example();
        settings.Groups[1].Times.Last().Enabled = false;
        settings.Groups.Add(new() { Times = [At(22)] });
        settings.Groups[0].Times.Add(At(12));
        Assert.Equal(3, ScheduledRunPlanner.BuildWakeTriggers(settings.ActiveTimes(), 2).Count);
        foreach (var group in settings.Groups) group.Upgrade();
        var state = new AppState { Scheduling = settings, QueueAutoRunMode = QueueAutoRunMode.Scheduled };
        Assert.False(GroupSchedulePlanner.AllowPower(state, null, Day));
        Assert.False(GroupSchedulePlanner.AllowPower(state, Day.AddHours(8), Day.AddHours(19)));
        Assert.True(GroupSchedulePlanner.AllowPower(state, Day.AddHours(18), Day.AddHours(19)));
        Assert.False(GroupSchedulePlanner.AllowPower(state, Day.AddHours(18), Day.AddDays(1)));
        settings.Groups[1].Times[1].Enabled = false;
        Assert.False(GroupSchedulePlanner.AllowPower(state, Day.AddHours(18), Day.AddHours(19)));
        state.QueueAutoRunMode = QueueAutoRunMode.Never;
        Assert.False(GroupSchedulePlanner.AllowPower(state, Day.AddHours(12), Day.AddHours(13)));
        Assert.True(GroupSchedulePlanner.AllowPower(state, null, Day));
    }

    [Fact]
    public void EveryTargetMustSucceedAndManualLaunchDoesNotCount()
    {
        var time = new DateTimeOffset(Day.AddHours(10));
        RunHistoryItem Result(string id, RunHistoryItemStatus status) => new() { ScriptId = id, StartedAt = time, Status = status };
        var entries = new RunHistoryEntry[]
        {
            new() { IsQueueRun = true, Items = [Result("A", RunHistoryItemStatus.Succeeded),
                Result("B", RunHistoryItemStatus.Succeeded), Result("B", RunHistoryItemStatus.Failed)] },
            new() { IsQueueRun = false, Items = [Result("C", RunHistoryItemStatus.Succeeded)] }
        };
        Assert.Equal("A", Assert.Single(GroupSchedulePlanner.SuccessfulProjects(entries, DateOnly.FromDateTime(Day), new AppState())));
        Assert.Empty(GroupSchedulePlanner.SuccessfulProjects(entries, DateOnly.FromDateTime(Day.AddDays(1)), new AppState()));
    }

    [Fact]
    public void LegacyMigrationPreservesAllTimesAndMembership()
    {
        var settings = new SchedulingSettings { AdvancedMode = true, Times = [new() { Time = "06:00" }, new() { Time = "18:30" }],
            LastFiredSlot = ScheduledRunPlanner.FormatSlot(Day.AddHours(6)) };
        settings.MigrateLegacyTimes(["A"], "daily");
        settings.MigrateLegacyTimes([], "other");
        var group = Assert.Single(settings.Groups);
        Assert.Equal(2, group.Times.Count);
        Assert.Equal("A", Assert.Single(group.ProjectIds));
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(12)));
    }

    [Fact]
    public async Task SuccessfulQueueRemovalIsOptInAndSurvivesReload()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new StateStoreService(new AppPaths(dir.FullName));
            var state = new AppState();
            Assert.False(state.Scheduling.RemoveSuccessfulQueueEntries);
            state.Scheduling.RemoveSuccessfulQueueEntries = true;
            await store.SaveAsync(state);
            var vm = new SchedulingViewModel(store, store.Load(), new PowerCountdownViewModel());
            Assert.True(vm.RemoveSuccessfulQueueEntries);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task EditorPersistsIndependentTimesAndMembers()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(dir.FullName);
            var store = new StateStoreService(paths);
            var state = new AppState();
            var item = new ScriptItemViewModel(new ScriptManifest { Id = "A", Name = "A", Executable = "a.exe" }, null, paths);
            var vm = new SchedulingViewModel(store, state, new PowerCountdownViewModel()) { Projects = () => [item] };
            vm.AdvancedMode = true;
            vm.AddGroupCommand.Execute(null);
            var group = Assert.Single(vm.Groups);
            group.Times[0].Members.Single().Selected = true;
            group.Name = "Events";
            group.Frequency = 1;
            group.Times[0].Enabled = true;
            group.AddTimeCommand.Execute(null);
            group.Times[1].Time = new TimeSpan(18, 26, 0);
            await vm.SaveNowAsync();
            var saved = Assert.Single(store.Load().Scheduling.Groups);
            Assert.Equal("Events", saved.Name);
            Assert.Equal("A", Assert.Single(saved.Times[0].Tasks.Projects.Keys));
            Assert.False(saved.SkipCompleted);
            Assert.Equal("18:26", saved.Times[1].Time);
            Assert.True(saved.Times[0].Enabled);
            Assert.False(saved.Times[1].Enabled);
            Assert.Null(GroupSchedulePlanner.FindDue(state.Scheduling, DateTime.Now));
            group.Times[1].RemoveCommand.Execute(null);
            vm.ForgetProject("A");
            await vm.SaveNowAsync();
            Assert.Empty(store.Load().Scheduling.ActiveTimes());
            Assert.Single(state.Scheduling.Groups.Single().Times);
        }
        finally { dir.Delete(true); }
    }
}

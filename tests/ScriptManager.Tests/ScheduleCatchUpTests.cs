using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public class ScheduleCatchUpTests
{
    private static readonly DateTime Day = new(2026, 12, 15);
    private static string Slot(DateTime time) => ScheduledRunPlanner.FormatSlot(time);

    private static ScheduleGroup Plan(string name, string project, params string[] times) => new()
    {
        Name = name, Mode = PlanMode.Timeline, SkipCompleted = false,
        Times = times.Select(t => new ScheduledRunTime { Time = t, Tasks = new() { Projects = { [project] = null } } }).ToList()
    };

    private static SchedulingSettings Settings(params ScheduleGroup[] plans) => new()
    {
        AdvancedMode = true, CatchUpSince = Slot(Day.AddDays(-7)), Groups = [.. plans]
    };

    private static DateTime? Due(SchedulingSettings settings, DateTime now) =>
        GroupSchedulePlanner.FindDue(settings, now)?.Slot;

    [Theory]
    [InlineData(12, 8 * 60 + 1, true)]
    [InlineData(12, 20 * 60 - 1, true)]
    [InlineData(12, 20 * 60, true)] // exactly at the limit
    [InlineData(12, 20 * 60 + 1, false)]
    [InlineData(1, 9 * 60, true)]
    [InlineData(1, 9 * 60 + 1, false)]
    public void MissedTimeStartsOnlyWithinTheLimit(int hours, int minuteOfDay, bool expected)
    {
        var settings = Settings(Plan("P", "A", "08:00"));
        settings.CatchUpHours = hours;
        var batch = GroupSchedulePlanner.FindDue(settings, Day.AddMinutes(minuteOfDay).AddSeconds(59));
        Assert.Equal(expected, batch is not null);
        if (batch is null) return;
        Assert.Equal(Day.AddHours(8), batch.Slot);
        Assert.True(batch.IsCatchUp);
        Assert.Equal("A", Assert.Single(Assert.Single(batch.BuildFlows(_ => false, _ => true)).Projects).Id);
    }

    [Fact]
    public void DefaultsAreOnWithTwelveHoursAndAtMostOneDay()
    {
        var settings = new SchedulingSettings();
        Assert.Equal(TimeSpan.FromHours(12), settings.CatchUpLimit);
        settings.CatchUpHours = 100;
        Assert.Equal(TimeSpan.FromHours(24), settings.CatchUpLimit);
        settings.CatchUpHours = 0;
        Assert.Equal(TimeSpan.FromHours(1), settings.CatchUpLimit);
    }

    [Fact]
    public void LimitReachesIntoThePreviousDayAndRespectsItsWeekday()
    {
        var settings = Settings(Plan("P", "A", "23:00"));
        Assert.Equal(Day.AddHours(-1), Due(settings, Day.AddHours(8)));
        Assert.Null(Due(settings, Day.AddHours(11).AddMinutes(1)));
        settings.CatchUpHours = 24;
        Assert.Equal(Day.AddHours(-1), Due(settings, Day.AddHours(22).AddMinutes(59)));
        Assert.Equal(Day.AddHours(23), Due(settings, Day.AddHours(23)));
        settings.Groups[0].Times[0].Days = [Day.DayOfWeek];
        Assert.Null(Due(settings, Day.AddHours(8)));
        settings.Groups[0].Times[0].Days = [Day.AddDays(-1).DayOfWeek];
        Assert.Equal(Day.AddHours(-1), Due(settings, Day.AddHours(8)));
    }

    [Fact]
    public void SwitchedOffRunsOnlyInTheExactMinute()
    {
        var settings = Settings(Plan("P", "A", "08:00"));
        settings.CatchUpMissed = false;
        Assert.Null(Due(settings, Day.AddHours(8).AddMinutes(1)));
        var live = GroupSchedulePlanner.FindDue(settings, Day.AddHours(8).AddSeconds(30))!;
        Assert.False(live.IsCatchUp);
    }

    [Fact]
    public void OnlyTheLatestMissedTimeRunsAndOnlyOnceAfterRestart()
    {
        var settings = Settings(Plan("P", "A", "08:00", "12:00", "10:00", "18:00"));
        var batch = GroupSchedulePlanner.FindDue(settings, Day.AddHours(13))!;
        Assert.Equal(Day.AddHours(12), batch.Slot);
        batch.MarkFired();
        Assert.Null(Due(settings, Day.AddHours(13).AddSeconds(15)));

        var json = System.Text.Json.JsonSerializer.Serialize(settings, ManifestService.JsonOptions);
        var restarted = System.Text.Json.JsonSerializer.Deserialize<SchedulingSettings>(json, ManifestService.JsonOptions)!;
        Assert.Null(Due(restarted, Day.AddHours(13).AddMinutes(5)));
        Assert.Null(Due(settings.Clone(), Day.AddHours(17)));
        Assert.Equal(Day.AddHours(18), Due(restarted, Day.AddHours(18)));
        Assert.Equal(Day.AddHours(18), Due(restarted, Day.AddHours(19)));
    }

    [Fact]
    public void ARunOnTimeReplacesEarlierMissedOnes()
    {
        var settings = Settings(Plan("P", "A", "08:00", "12:00"));
        var batch = GroupSchedulePlanner.FindDue(settings, Day.AddHours(12))!;
        Assert.False(batch.IsCatchUp);
        batch.MarkFired();
        Assert.Null(Due(settings, Day.AddHours(12).AddMinutes(1)));
    }

    [Fact]
    public void EachPlanCatchesUpItsOwnTimeInOneBatch()
    {
        var settings = Settings(Plan("X", "A", "08:00"), Plan("Y", "A", "12:00"), Plan("Z", "B", "13:00"));
        var batch = GroupSchedulePlanner.FindDue(settings, Day.AddHours(13))!;
        Assert.Equal(Day.AddHours(13), batch.Slot);
        Assert.Equal([Day.AddHours(8), Day.AddHours(12), Day.AddHours(13)], batch.Groups.Select(batch.SlotOf));
        // The same task planned for two different times still runs for both.
        Assert.Equal(["A", "A", "B"], batch.BuildFlows(_ => false, _ => true).SelectMany(f => f.Projects).Select(p => p.Id));
        Assert.Equal("X · 12-15 08:00 / Y · 12-15 12:00 / Z · 12-15 13:00", batch.Label);
        batch.MarkFired();
        Assert.Null(Due(settings, Day.AddHours(13)));
    }

    [Fact]
    public void FirstStartAfterTheUpdateNeverReplaysEarlierTimes()
    {
        var settings = Settings(Plan("P", "A", "08:00", "18:00"));
        settings.CatchUpSince = null;
        Assert.Null(Due(settings, Day.AddHours(9)));
        Assert.True(GroupSchedulePlanner.InitializeCatchUp(settings, Day.AddHours(9)));
        Assert.Null(Due(settings, Day.AddHours(9)));
        settings = settings.Clone();
        Assert.False(GroupSchedulePlanner.InitializeCatchUp(settings, Day.AddHours(19)));
        Assert.Equal(Day.AddHours(18), Due(settings, Day.AddHours(19)));
    }

    [Fact]
    public async Task NewEnabledMovedAndWidenedTimesDoNotStartAtOnce()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var now = DateTime.Now;
            string Ago(int minutes) => ScheduledRunTime.FormatTime(now.AddMinutes(-minutes).TimeOfDay);
            var store = new StateStoreService(new AppPaths(dir.FullName));
            var plan = Plan("P", "A", Ago(30));
            var state = new AppState { QueueAutoRunMode = QueueAutoRunMode.Scheduled, Scheduling = Settings(plan) };
            state.Scheduling.CatchUpSince = Slot(now.AddDays(-7));
            var vm = new SchedulingViewModel(store, state, new PowerCountdownViewModel());
            var time = vm.Groups[0].Times[0];
            Assert.NotNull(Due(state.Scheduling, now));

            time.Time = now.AddMinutes(-20).TimeOfDay; // moved into the past
            Assert.Null(Due(state.Scheduling, now));
            plan.Times[0].LastFiredSlot = null;
            time.Enabled = false;
            time.Enabled = true;
            Assert.Null(Due(state.Scheduling, now));
            plan.Times[0].LastFiredSlot = null;
            vm.Groups[0].Enabled = false;
            vm.Groups[0].Enabled = true;
            Assert.Null(Due(state.Scheduling, now));

            // A missed time must not start because the option was switched on or the limit raised.
            plan.Times[0].LastFiredSlot = null;
            state.Scheduling.CatchUpSince = Slot(now.AddDays(-7));
            vm.CatchUpMissed = false;
            vm.CatchUpMissed = true;
            Assert.Null(Due(state.Scheduling, now));
            state.Scheduling.CatchUpSince = Slot(now.AddDays(-7));
            vm.SelectedCatchUp = vm.CatchUpOptions.Last();
            Assert.Null(Due(state.Scheduling, now));
            await vm.SaveNowAsync();
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task OptionIsSavedAndLoaded()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new StateStoreService(new AppPaths(dir.FullName));
            var state = new AppState();
            var vm = new SchedulingViewModel(store, state, new PowerCountdownViewModel());
            Assert.True(vm.CatchUpMissed);
            Assert.Equal(12, vm.SelectedCatchUp.Value);
            Assert.Equal(Enumerable.Range(1, 24), vm.CatchUpOptions.Select(o => o.Value));
            vm.SelectedCatchUp = vm.CatchUpOptions[6];
            vm.CatchUpMissed = false;
            await store.SaveAsync(state);
            vm = new SchedulingViewModel(store, store.Load(), new PowerCountdownViewModel());
            Assert.False(vm.CatchUpMissed);
            Assert.Equal(7, vm.SelectedCatchUp.Value);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(-4, false)] // succeeded on the planned day, before the reset
    [InlineData(6, false)]  // already succeeded today
    [InlineData(-30, true)] // an older success does not count
    public void OncePerDaySkipsSuccessOnThePlannedDayAndToday(int successHour, bool runs)
    {
        var plan = Plan("P", "A", "23:00");
        plan.SkipCompleted = true;
        var settings = Settings(plan);
        var now = Day.AddHours(8);
        var batch = GroupSchedulePlanner.FindDue(settings, now)!;
        var at = new DateTimeOffset(Day.AddHours(successHour));
        RunHistoryEntry[] history = [new() { IsQueueRun = true, StartedAt = at,
            Items = [new() { ScriptId = "A", StartedAt = at, Status = RunHistoryItemStatus.Succeeded }] }];
        var done = batch.DoneBy(day => GroupSchedulePlanner.SuccessfulProjects(history, day, 5), new DateTimeOffset(now), 5);
        Assert.Equal(runs, batch.BuildFlows(done, _ => true).Count > 0);
        plan.SkipCompleted = false;
        Assert.NotEmpty(batch.BuildFlows(done, _ => true));
    }

    [Fact]
    public void PowerFollowsOnlyTheLastTimeOfTheSameDay()
    {
        var settings = Settings(Plan("P", "A", "08:00", "12:00"), Plan("Q", "B", "23:00"));
        var state = new AppState { Scheduling = settings, QueueAutoRunMode = QueueAutoRunMode.Scheduled };
        var now = Day.AddHours(13);
        var slot = GroupSchedulePlanner.FindDue(settings, now)!.Slot;
        Assert.Equal(Day.AddHours(12), slot);
        Assert.False(GroupSchedulePlanner.AllowPower(state, slot, now));
        settings.Groups[1].Enabled = false;
        Assert.True(GroupSchedulePlanner.AllowPower(state, slot, now));
        // Yesterday's last time, caught up this morning: today's times are still ahead.
        Assert.False(GroupSchedulePlanner.AllowPower(state, Day.AddHours(-1), Day.AddHours(7)));
    }

    [Fact]
    public async Task TimePassedWhileAnAutomaticQueueClosesIsCaughtUpUnlessStopped()
    {
        foreach (var stopped in new[] { false, true })
        {
            var settings = Settings(Plan("P", "A", "12:00"));
            var now = Day.AddHours(12);
            var starts = 0;
            var handoff = new ScheduledQueueHandoff(interrupted =>
            {
                if (GroupSchedulePlanner.FindDue(settings, now) is { } batch)
                {
                    batch.MarkFired();
                    if (!interrupted) starts++;
                }
                return Task.CompletedTask;
            });
            handoff.BeginClosing();
            await handoff.PollAsync();
            now = now.AddMinutes(3);
            await handoff.FinishAsync(stopped);
            await handoff.PollAsync();
            Assert.Equal(stopped ? 0 : 1, starts);
        }
    }
}

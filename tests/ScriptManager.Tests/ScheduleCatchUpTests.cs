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
    [InlineData(false)]
    [InlineData(true)]
    public void LateSuccessExpiresAtEachProjectResetEvenAfterCleanup(bool clearReports)
    {
        var state = new AppState { DailyResetHour = 5 };
        var plans = new List<ScheduleGroup>();
        foreach (var hour in new[] { 0, 4, 5 })
        {
            var id = $"game{hour}";
            state.Scripts[id] = new InstalledScriptState { ScriptId = id, DailyResetHour = hour };
            var plan = Plan(id, id, $"{hour:D2}:00", "06:00");
            plan.SkipCompleted = true;
            plans.Add(plan);
        }
        var settings = Settings([.. plans]);
        var history = new List<RunHistoryEntry>();

        string[] Dispatch(DateTime at, bool catchUp = false)
        {
            var batch = GroupSchedulePlanner.FindDue(settings, at)!;
            Assert.Equal(catchUp, batch.IsCatchUp);
            var done = batch.DoneBy(day => GroupSchedulePlanner.SuccessfulProjects(history, day, state), at, state);
            var ids = batch.BuildFlows(done, _ => true).SelectMany(f => f.Projects).Select(p => p.Id).ToArray();
            batch.MarkFired();
            if (ids.Length > 0)
                history.Add(new RunHistoryEntry
                {
                    IsQueueRun = true, StartedAt = at,
                    Items = ids.Select(id => new RunHistoryItem
                    {
                        ScriptId = id, StartedAt = at, Status = RunHistoryItemStatus.Succeeded
                    }).ToList()
                });
            return ids;
        }

        // All three times were missed. The 04:00 game starts after the global reset.
        Assert.Equal(["game0", "game4", "game5"], Dispatch(Day.AddHours(5).AddMinutes(10), true));
        if (clearReports)
        {
            DailyResetSchedule.PreserveQueueProgress(history, Day.AddHours(5.5), state);
            history.Clear();
        }
        Assert.Empty(Dispatch(Day.AddHours(6)));
        var tomorrow = Day.AddDays(1);
        foreach (var hour in new[] { 0, 4, 5 })
        {
            var at = tomorrow.AddHours(hour);
            var id = $"game{hour}";
            Assert.Equal(3, DailyResetSchedule.GetQueueProgress(history, at.AddSeconds(-1), state).Count);
            var progress = DailyResetSchedule.GetQueueProgress(history, at, state);
            Assert.Equal(2, progress.Count);
            Assert.DoesNotContain(id, progress.Keys);
            if (!clearReports)
                Assert.Equal(progress.Keys.Order(), DailyResetSchedule.GetLatestItemPerScriptForDay(history, at, state).Keys.Order());
            Assert.Equal([id], Dispatch(at));
            if (clearReports) DailyResetSchedule.PreserveQueueProgress(history, at.AddMinutes(1), state);
        }
        Assert.Empty(Dispatch(tomorrow.AddHours(6)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(5)]
    public void CatchUpAcrossOwnResetCountsOnActualStartDay(int hour)
    {
        var state = new AppState { DailyResetHour = 8 };
        state.Scripts["game"] = new() { DailyResetHour = hour };
        var reset = Day.AddHours(hour);
        var plan = Plan("daily", "game", reset.AddMinutes(-10).ToString("HH:mm"), reset.AddMinutes(20).ToString("HH:mm"));
        plan.SkipCompleted = true;
        var settings = Settings(plan);
        var late = reset.AddMinutes(10);
        var batch = GroupSchedulePlanner.FindDue(settings, late)!;
        Assert.True(batch.IsCatchUp);
        Assert.Equal(reset.AddMinutes(-10), batch.Slot);
        var history = new List<RunHistoryEntry>();
        IReadOnlySet<string> Successes(DateOnly day) => GroupSchedulePlanner.SuccessfulProjects(history, day, state);
        Assert.Single(batch.BuildFlows(batch.DoneBy(Successes, late, state), _ => true));
        batch.MarkFired();
        history.Add(new RunHistoryEntry
        {
            IsQueueRun = true, StartedAt = late,
            Items = [new() { ScriptId = "game", Status = RunHistoryItemStatus.Succeeded }]
        });
        var retry = reset.AddMinutes(20);
        var next = GroupSchedulePlanner.FindDue(settings, retry)!;
        Assert.Empty(next.BuildFlows(next.DoneBy(Successes, retry, state), _ => true));
        var tomorrow = retry.AddDays(1);
        next = GroupSchedulePlanner.FindDue(settings, tomorrow)!;
        Assert.Single(next.BuildFlows(next.DoneBy(Successes, tomorrow, state), _ => true));
    }

    [Fact]
    public void CatchUpChecksBothDaysUsingEachProjectsResetWithinOneSlot()
    {
        var state = new AppState { DailyResetHour = 5 };
        var plan = Plan("shared", "midnight", "03:50");
        plan.SkipCompleted = true;
        var ids = new[] { "midnight", "four", "five", "inherited" };
        foreach (var id in ids) plan.Times[0].Tasks.Projects[id] = null;
        state.Scripts["midnight"] = new() { DailyResetHour = 0 };
        state.Scripts["four"] = new() { DailyResetHour = 4 };
        state.Scripts["five"] = new() { DailyResetHour = 5 };
        var now = Day.AddHours(5.5);
        var history = new RunHistoryEntry
        {
            IsQueueRun = true, StartedAt = Day.AddHours(-1),
            Items = ids.Select(id => new RunHistoryItem
            {
                ScriptId = id, Status = RunHistoryItemStatus.Succeeded
            }).ToList()
        };
        var batch = GroupSchedulePlanner.FindDue(Settings(plan), now)!;
        var done = batch.DoneBy(day => GroupSchedulePlanner.SuccessfulProjects([history], day, state), now, state);
        // At 03:50 only the midnight project had entered a new game day since 23:00.
        Assert.Equal("midnight", Assert.Single(Assert.Single(batch.BuildFlows(done, _ => true)).Projects).Id);
        Assert.Empty(GroupSchedulePlanner.SuccessfulProjects([history], new DateTimeOffset(now), state));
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
        var state = new AppState { DailyResetHour = 5 };
        var done = batch.DoneBy(day => GroupSchedulePlanner.SuccessfulProjects(history, day, state), new DateTimeOffset(now), state);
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

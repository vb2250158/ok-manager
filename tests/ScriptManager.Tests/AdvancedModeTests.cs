using System.Text.Json;
using System.Text.Json.Nodes;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

/// <summary>The advanced mode switch: off after every update, decides what is shown, run and woken for.</summary>
public sealed class AdvancedModeTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("AdvancedMode-");
    private readonly AppPaths _paths;
    private readonly StateStoreService _store;

    public AdvancedModeTests()
    {
        _paths = new AppPaths(_dir.FullName);
        _store = new StateStoreService(_paths);
    }

    public void Dispose()
    {
        FinishSaves();
        _dir.Delete(true);
    }

    /// <summary>The page saves in the background. Saves run one after another, so wait for one more.</summary>
    private void FinishSaves() => _store.SaveAsync(new AppState()).GetAwaiter().GetResult();

    private const string Plan0930 = """
        {"Name":"P","Mode":"sequence","Steps":[{"Projects":{"A":null}},{"Projects":{"B":"weekly"}}],
         "Times":[{"Time":"09:30","LastFiredSlot":"2026-12-27T09:30"}]}
        """;
    private const string Plan1800 = """
        {"Name":"Q","Mode":"timeline","Times":[{"Time":"18:00","Tasks":{"Projects":{"C":null}}}],
         "InactiveTimes":[{"Time":"07:00"}]}
        """;

    private static string Slot(DateTime time) => ScheduledRunPlanner.FormatSlot(time);

    /// <summary>Starts the page on a saved file, like the app does.</summary>
    private (AppState State, SchedulingViewModel Vm) Start(string? scheduling = null, string mode = "scheduled",
        params (string Id, string? Task)[] projects)
    {
        if (scheduling is not null)
        {
            var scripts = new JsonObject(projects.Select(p =>
                KeyValuePair.Create(p.Id, (JsonNode?)new JsonObject { ["QueueTask"] = p.Task })));
            var ids = new JsonArray(projects.Select(p => (JsonNode?)p.Id).ToArray());
            File.WriteAllText(_paths.StateFilePath,
                $$"""{"QueueAutoRunMode":"{{mode}}","AddedProjectIds":{{ids.ToJsonString()}},"Scripts":{{scripts.ToJsonString()}},"Scheduling":{{scheduling}}}""");
        }
        var state = new AppState();
        state.CopyFrom(_store.Load());
        return (state, new SchedulingViewModel(_store, state, new PowerCountdownViewModel()));
    }

    private static (string, string?)[] Queue(params string[] ids) => ids.Select(id => (id, (string?)"")).ToArray();

    [Fact]
    public async Task UpgradingANeverQueueWithoutTimesLeavesItManualAfterRestart()
    {
        var (state, vm) = Start("""{"Groups":[],"Times":[]}""", "never", Queue("A", "B"));
        Assert.True(vm.StateMigrated);
        Assert.False(vm.DailyRunEnabled);
        Assert.False(vm.AdvancedMode);
        Assert.Null(vm.SimpleTime);
        Assert.Equal(QueueAutoRunMode.Never, state.QueueStartMode);
        await _store.SaveAsync(state);
        var (saved, again) = Start();
        Assert.False(again.HasNextRun);
        Assert.False(again.StateMigrated);
        Assert.Empty(saved.ActiveSchedule());
        Assert.Equal(2, saved.QueuedTasks().Count);
        Assert.Equal(QueueAutoRunMode.Never, saved.QueueStartMode);
        Assert.True(QueueAutoRunScheduler.ShouldSkipWake(saved, Day.AddHours(4.5)));
        Assert.Null(GroupSchedulePlanner.FindDue(saved.Scheduling, Day.AddHours(4.5)));
    }

    [Fact]
    public async Task SavedPlansNeverSwitchItOnAndAreKeptWithoutRunning()
    {
        var (state, vm) = Start($$"""{"WakeToRun":true,"Groups":[{{Plan0930}},{{Plan1800}}]}""", projects: Queue("A", "C"));
        Assert.False(vm.AdvancedMode);
        Assert.True(vm.StateMigrated);
        Assert.True(vm.ShowSimpleSchedule);
        Assert.True(vm.HasKeptPlans);
        Assert.Null(vm.SimpleTime);
        Assert.False(vm.HasNextRun);
        Assert.NotEmpty(vm.OverviewWarning);
        Assert.Equal(QueueAutoRunMode.Scheduled, state.QueueStartMode);

        // Nothing of the hidden plans starts, wakes the PC or holds back the power action.
        Assert.Empty(ScheduledRunPlanner.BuildWakeTriggers(state.ActiveSchedule(), 2));
        state.Scheduling.CatchUpSince = Slot(DateTime.Today.AddDays(-3));
        for (var minute = 0; minute < 24 * 60; minute++)
            Assert.Null(GroupSchedulePlanner.FindDue(state.Scheduling, DateTime.Today.AddMinutes(minute)));

        // Choosing a time in simple mode leaves them alone too.
        vm.SimpleTime = new TimeSpan(10, 15, 0);
        await vm.SaveNowAsync();
        var (saved, again) = Start();
        Assert.False(again.AdvancedMode);
        Assert.Equal(new TimeSpan(10, 15, 0), again.SimpleTime);
        Assert.Equal("10:15", Assert.Single(saved.ActiveSchedule()).Time);
        Assert.Equal(["P", "Q"], saved.Scheduling.Groups.Select(g => g.Name));
        Assert.Equal("weekly", saved.Scheduling.Groups[0].Steps[1].Projects["B"]);
        Assert.Equal("09:30", Assert.Single(saved.Scheduling.Groups[0].Times).Time);
        Assert.Equal("2026-12-27T09:30", saved.Scheduling.Groups[0].Times[0].LastFiredSlot);
        Assert.Equal("07:00", Assert.Single(saved.Scheduling.Groups[1].InactiveTimes).Time);
    }

    [Fact]
    public async Task ExplicitChoiceSurvivesRestartsAndBothSchedulesSurviveSwitching()
    {
        var (state, vm) = Start($$"""{"Groups":[{{Plan0930}},{{Plan1800}}]}""", projects: Queue("A"));
        vm.SimpleTime = new TimeSpan(10, 15, 0);
        vm.AdvancedMode = true;
        await _store.SaveAsync(state);

        var (on, onVm) = Start();
        Assert.True(onVm.AdvancedMode);
        Assert.False(onVm.StateMigrated);
        Assert.False(onVm.ShowSimpleSchedule);
        Assert.False(onVm.HasKeptPlans);
        Assert.Equal(["09:30", "18:00"], on.ActiveSchedule().Select(t => t.Time));
        Assert.Equal(2, ScheduledRunPlanner.BuildWakeTriggers(on.ActiveSchedule(), 2).Count);
        Assert.False(GroupSchedulePlanner.FindDue(on.Scheduling, DateTime.Today.AddDays(1).AddHours(18))!.UsesQueue);

        onVm.AdvancedMode = false;
        await _store.SaveAsync(on);
        var (off, offVm) = Start();
        Assert.False(offVm.AdvancedMode);
        Assert.Equal("10:15", Assert.Single(off.ActiveSchedule()).Time);
        Assert.Equal(2, off.Scheduling.Groups.Count);
        offVm.AdvancedMode = true;
        Assert.Equal(["09:30", "18:00"], off.ActiveSchedule().Select(t => t.Time));
    }

    public static TheoryData<string, string, string[], string, bool> Migrations => new()
    {
        // The flat schedule of older versions ran the queue, whatever it holds.
        { """{"Times":[{"Time":"09:30"}]}""", "never", ["X"], "09:30", true },
        { """{"Times":[{"Time":"09:30"}]}""", "never", [], "09:30", true },
        { """{"Times":[{"Time":"09:30","Enabled":false}]}""", "never", ["X"], "09:30", false },
        { """{"Times":[{"Time":"09:30"},{"Time":"18:00"}]}""", "never", ["X"], "", false },
        { """{"Times":[{"Time":"09:30"},{"Time":"18:00","Enabled":false}]}""", "never", ["X"], "09:30", true },
        // A plan: same queue or part of it, more than it, another task, empty queue.
        { $$"""{"Groups":[{{Plan0930}}]}""", "scheduled", ["A"], "09:30", true },
        { $$"""{"Groups":[{{Plan0930}}]}""", "scheduled", ["A", "X"], "09:30", false },
        { $$"""{"Groups":[{{Plan0930}}]}""", "scheduled", ["A", "B"], "09:30", false },
        { $$"""{"Groups":[{{Plan0930}}]}""", "scheduled", [], "09:30", false },
        // Old groups, a paused plan, a plan without tasks, several times, a flat time next to a plan.
        { """{"Groups":[{"ProjectIds":["A"],"Times":[{"Time":"09:30"}]}]}""", "never", ["A"], "09:30", true },
        { """{"Groups":[{"Enabled":false,"ProjectIds":["A"],"Times":[{"Time":"09:30"}]}]}""", "scheduled", ["A"], "09:30", false },
        { """{"Groups":[{"Mode":"timeline","Times":[{"Time":"09:30"}]}]}""", "scheduled", ["A"], "09:30", false },
        { $$"""{"Groups":[{{Plan0930}},{{Plan1800}}]}""", "scheduled", ["A"], "", false },
        { $$"""{"Times":[{"Time":"08:00"}],"Groups":[{{Plan0930}}]}""", "never", ["A"], "", false },
        { """{"Groups":[{"ProjectIds":["A"],"Times":[{"Time":"09:30","Days":["monday"]},{"Time":"09:30","Days":["friday"]}]}]}""", "never", ["A"], "", false },
        { """{"Groups":[{"ProjectIds":["A"],"Times":[{"Time":"99:99"}]}]}""", "never", ["A"], "", false },
        { "{}", "never", ["A"], "", false },
    };

    [Theory]
    [MemberData(nameof(Migrations))]
    public void OnlyOneClearTimeIsTakenOver(string scheduling, string mode, string[] queue, string time, bool enabled)
    {
        var (state, vm) = Start(scheduling, mode, Queue(queue));
        Assert.False(state.Scheduling.AdvancedMode);
        Assert.Equal(time, state.Scheduling.SimpleTime!.Time);
        Assert.Equal(enabled, state.Scheduling.SimpleTime.Enabled);
        Assert.Equal(enabled && state.QueueStartMode == QueueAutoRunMode.Scheduled, state.ActiveSchedule().Any());
        Assert.Equal(time.Length > 0 && !enabled && vm.DailyRunEnabled, vm.IsSimpleTimePaused);
        // Later plan edits never change the time that was taken over.
        state.Scheduling.Groups.Clear();
        Assert.False(state.Scheduling.InitializeSimpleTime(new Dictionary<string, string>(), DateTime.Now));
        Assert.Equal(time, state.Scheduling.SimpleTime.Time);
    }

    [Fact]
    public void MatchingTaskAndWeekdaysAreKept()
    {
        var (state, _) = Start("""
            {"Groups":[{"Mode":"timeline","Times":[{"Time":"09:30","Days":["monday","friday"],"Tasks":{"Projects":{"B":"weekly"}}}]}]}
            """, projects: ("B", "weekly"));
        Assert.True(state.Scheduling.SimpleTime!.Enabled);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Friday], state.Scheduling.SimpleTime.Days);
    }

    [Fact]
    public async Task PausedTimeStartsOnlyAfterTheUserEnablesIt()
    {
        var (state, vm) = Start($$"""{"Groups":[{{Plan0930}}]}""", projects: Queue("A", "X"));
        Assert.True(vm.IsSimpleTimePaused);
        Assert.Contains("09:30", vm.EnableSimpleTimeText);
        Assert.Empty(state.ActiveSchedule());
        await vm.EnableSimpleTimeCommand.ExecuteAsync(null);
        Assert.False(vm.IsSimpleTimePaused);
        Assert.True(vm.HasNextRun);
        Assert.Null(GroupSchedulePlanner.FindDue(state.Scheduling, DateTime.Now));
        Assert.Equal("09:30", Assert.Single(Start().State.ActiveSchedule()).Time);
    }

    [Fact]
    public void ChoosingTheStartRuleNeverPicksOneOfSeveralSavedTimes()
    {
        void Choose(SchedulingViewModel vm) =>
            vm.SelectedAutoRunOption = vm.AutoRunOptions.Single(o => o.Mode == QueueAutoRunMode.Scheduled);
        var (state, vm) = Start($$"""{"Groups":[{{Plan0930}},{{Plan1800}}]}""", "never", Queue("A"));
        Assert.False(vm.ShowSimpleSchedule);
        Choose(vm);
        Assert.True(vm.ShowSimpleSchedule);
        Assert.Null(vm.SimpleTime);
        Assert.Empty(state.ActiveSchedule());

        // A new user gets the usual default, but only on that choice.
        FinishSaves();
        (state, vm) = Start("{}", "never", Queue("A"));
        Assert.Null(vm.SimpleTime);
        Assert.False(vm.AdvancedMode);
        Choose(vm);
        Assert.Equal(new TimeSpan(4, 30, 0), vm.SimpleTime);
        Assert.Single(state.ActiveSchedule());
        Assert.Null(GroupSchedulePlanner.FindDue(state.Scheduling, DateTime.Now));
    }

    private static readonly DateTime Day = new(2026, 12, 29);

    private static SchedulingSettings Simple(string time = "09:30") => new()
    {
        CatchUpSince = Slot(Day.AddDays(-7)), SimpleTime = new() { Time = time },
        Groups = [new() { Name = "P", Mode = PlanMode.Timeline, Times = [new() { Time = "09:00", Tasks = new() { Projects = { ["A"] = null } } }] }]
    };

    [Fact]
    public void MissedRunIsCaughtUpOnceWithinTheLimit()
    {
        var settings = Simple();
        var onTime = GroupSchedulePlanner.FindDue(settings, Day.AddHours(9.5).AddSeconds(20))!;
        Assert.True(onTime is { UsesQueue: true, IsCatchUp: false });
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(21.5).AddMinutes(1)));
        var late = GroupSchedulePlanner.FindDue(settings, Day.AddHours(14))!;
        Assert.True(late is { UsesQueue: true, IsCatchUp: true });
        Assert.Equal(Day.AddHours(9.5), late.Slot);
        late.MarkFired();
        settings = JsonSerializer.Deserialize<SchedulingSettings>(
            JsonSerializer.Serialize(settings, ManifestService.JsonOptions), ManifestService.JsonOptions)!.Clone();
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(14)));
        Assert.Equal(Day.AddDays(1).AddHours(9.5), GroupSchedulePlanner.FindDue(settings, Day.AddDays(1).AddHours(10))?.Slot);

        settings = Simple();
        settings.CatchUpHours = 2;
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(12)));
        settings.CatchUpMissed = false;
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(10)));
    }

    [Fact]
    public void UpdatingNeverStartsAnEarlierTimeButKeepsTheNextOne()
    {
        var settings = new SchedulingSettings { CatchUpSince = Slot(Day.AddDays(-7)), Times = [new() { Time = "09:30" }] };
        settings.InitializeSimpleTime(new Dictionary<string, string> { ["A"] = "" }, Day.AddHours(10));
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(10)));
        Assert.NotNull(GroupSchedulePlanner.FindDue(settings, Day.AddDays(1).AddHours(9.5)));

        // Already started by the previous version in this very minute.
        settings = new SchedulingSettings { LastFiredSlot = Slot(Day.AddHours(9.5)), Times = [new() { Time = "09:30" }] };
        settings.InitializeSimpleTime(new Dictionary<string, string>(), Day.AddHours(9.5));
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(9.5).AddSeconds(30)));
    }

    [Fact]
    public void SwitchingModesNeverStartsAPassedTime()
    {
        var settings = Simple();
        var now = Day.AddHours(11);
        settings.SetAdvancedMode(true, now);
        Assert.Null(GroupSchedulePlanner.FindDue(settings, now.AddMinutes(1)));
        settings.SetAdvancedMode(false, now);
        Assert.Null(GroupSchedulePlanner.FindDue(settings, now.AddMinutes(1)));
        // Both modes at the same minute: only the one that was active runs.
        settings.Groups[0].Times[0].Time = "09:30";
        now = Day.AddDays(1).AddHours(9.5);
        GroupSchedulePlanner.FindDue(settings, now)!.MarkFired();
        settings.SetAdvancedMode(true, now);
        Assert.Null(GroupSchedulePlanner.FindDue(settings, now));
    }

    [Fact]
    public void RunsOfAnOlderBuildInBetweenAreNotRepeated()
    {
        var settings = Simple();
        settings.SimpleTime!.LastFiredSlot = Slot(Day.AddDays(-1).AddHours(9.5));
        settings.Groups[0].Times[0].LastFiredSlot = Slot(Day.AddHours(9.5));
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(9.5)));
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(11)));
    }

    [Fact]
    public void PowerActionFollowsTheTimeOfTheActiveModeOnly()
    {
        var settings = Simple();
        settings.Groups[0].Times[0].Time = "23:00";
        var state = new AppState { QueueAutoRunMode = QueueAutoRunMode.Scheduled, Scheduling = settings };
        Assert.True(GroupSchedulePlanner.AllowPower(state, Day.AddHours(9.5), Day.AddHours(10)));
        settings.AdvancedMode = true;
        Assert.False(GroupSchedulePlanner.AllowPower(state, Day.AddHours(9.5), Day.AddHours(10)));
    }

    [Fact]
    public void AnUnknownFutureFieldAndTheSwitchBothSurviveCopying()
    {
        var loaded = JsonSerializer.Deserialize<AppState>("""
            {"Scheduling":{"AdvancedMode":true,"SimpleTime":{"Time":"07:45","Enabled":false},"Newer":1}}
            """, ManifestService.JsonOptions)!;
        var state = new AppState();
        state.CopyFrom(loaded);
        Assert.True(state.Scheduling.AdvancedMode);
        Assert.Equal("07:45", state.Scheduling.SimpleTime!.Time);
        Assert.Equal(["Newer"], state.Scheduling.UnknownFields!.Keys);
        Assert.DoesNotContain("UsesQueue", JsonSerializer.Serialize(state, ManifestService.JsonOptions));
    }
}

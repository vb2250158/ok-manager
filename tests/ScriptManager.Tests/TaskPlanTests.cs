using System.Text.Json;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public class TaskPlanTests
{
    private static readonly DateTime Day = new(2026, 12, 22);
    private static PlanTasks Tasks(params string[] ids) => new()
    {
        Projects = ids.ToDictionary(id => id, _ => (string?)null)
    };

    private static ScheduledRunTime At(string time, params string[] ids) => new()
    {
        Time = time, Tasks = Tasks(ids)
    };

    private static ScheduleGroup Timeline() => new()
    {
        Name = "Timeline", Mode = PlanMode.Timeline, SkipCompleted = false,
        Times = [At("09:01", "WW"), At("10:00", "Nikki"), At("11:00", "AP", "NTE"),
            At("12:00", "MAA", "ALAS"), At("18:00", "MAA", "ALAS"), At("19:00", "AP")]
    };

    private static ScheduleGroup Sequence() => new()
    {
        Name = "Sequence", Mode = PlanMode.Sequence, Times = [At("08:00")],
        Steps = [Tasks("WW"), Tasks("Nikki"), Tasks("AP", "NTE"), Tasks("MAA", "ALAS")]
    };

    [Fact]
    public void OnlyTheCurrentMinuteFiresAndTaskOverridesSurviveReload()
    {
        var plan = Timeline();
        plan.Times[2].Tasks.Projects["AP"] = "daily";
        var settings = new SchedulingSettings { AdvancedMode = true, Groups = [plan] };
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(9)));
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(9).AddMinutes(2)));
        var now = Day.AddHours(11).AddSeconds(31);
        var batch = GroupSchedulePlanner.FindDue(settings, now)!;
        var flow = Assert.Single(batch.BuildFlows(_ => true, _ => true));
        Assert.Equal(new[] { new PlannedProject("AP", "daily"), new PlannedProject("NTE", null) },
            Assert.Single(flow.Steps));
        batch.MarkFired();
        Assert.Null(GroupSchedulePlanner.FindDue(settings.Clone(), now));
        var restored = JsonSerializer.Deserialize<SchedulingSettings>(JsonSerializer.Serialize(settings))!;
        Assert.Equal("daily", restored.Groups[0].Times[2].Tasks.Projects["ap"]);
        Assert.Null(GroupSchedulePlanner.FindDue(restored, now));
        foreach (int hour in new[] { 12, 18 })
            Assert.Equal(2, GroupSchedulePlanner.FindDue(settings, Day.AddHours(hour))!.SelectProjects(_ => true).Count);
    }

    [Fact]
    public void EmptyDisabledAndPausedRowsDoNotWakeOrPostponePower()
    {
        var plan = Timeline();
        plan.Times[5].Enabled = false;
        plan.Times.Add(At("22:00"));
        var other = Sequence();
        other.Enabled = false;
        var settings = new SchedulingSettings { AdvancedMode = true, Groups = [plan, other] };
        Assert.Equal(5, ScheduledRunPlanner.BuildWakeTriggers(settings.ActiveTimes(), 2).Count);
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(8)));
        Assert.Null(GroupSchedulePlanner.FindDue(settings, Day.AddHours(22)));
        Assert.True(GroupSchedulePlanner.IsFinalSlot(settings, Day.AddHours(18)));
    }

    [Fact]
    public async Task EachStepWaitsForAllOfItsProjects()
    {
        var flow = Assert.Single(new ScheduledBatch(Day, [Sequence()]).BuildFlows(_ => false, _ => true));
        var launched = new List<string>();
        var left = new TaskCompletionSource();
        var right = new TaskCompletionSource();
        var task = new PlanDispatcher().RunAsync([flow], _ => [], p =>
        {
            launched.Add(p.Id);
            return p.Id switch { "AP" => left.Task, "NTE" => right.Task, _ => Task.CompletedTask };
        }, default);
        Assert.Equal(new[] { "WW", "Nikki", "AP", "NTE" }, launched);
        left.SetResult();
        Assert.DoesNotContain("MAA", launched);
        right.SetResult();
        await task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(new[] { "WW", "Nikki", "AP", "NTE", "MAA", "ALAS" }, launched);
    }

    [Fact]
    public async Task LaterSlotCanStartDuringAnEarlierRunButSharedDevicesWait()
    {
        var runner = new PlanDispatcher();
        var first = new TaskCompletionSource();
        var launched = new List<string>();
        Task Start(string id, string device) =>
            runner.RunAsync([new PlanFlow(id, [[new(id, null)]])], _ => [device], p =>
            {
                launched.Add(p.Id);
                return p.Id == "A" ? first.Task : Task.CompletedTask;
            }, default);
        var a = Start("A", "MuMu#0");
        var b = Start("B", "MuMu#0");
        var c = Start("C", "MuMu#3");
        Assert.Equal(new[] { "A", "C" }, launched);
        first.SetResult();
        await Task.WhenAll(a, b, c).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(new[] { "A", "C", "B" }, launched);
    }

    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(true, false, 2)]
    [InlineData(false, true, 2)]
    public async Task OverlappingSlotsRecheckDailySuccessAfterAcquiringProjectLock(
        bool skipCompleted, bool firstSucceeded, int expectedStarts)
    {
        var plan = Timeline();
        plan.SkipCompleted = skipCompleted;
        plan.Times = [At("08:00", "AP"), At("08:01", "AP")];
        var settings = new SchedulingSettings { AdvancedMode = true, Groups = [plan] };
        var completed = new HashSet<string>();
        var dispatcher = new PlanDispatcher(completed.Contains);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = 0;
        Task Trigger(int minute)
        {
            var batch = GroupSchedulePlanner.FindDue(settings, Day.AddHours(8).AddMinutes(minute))!;
            var flows = batch.BuildFlows(completed.Contains, _ => true);
            Assert.Single(flows);
            batch.MarkFired();
            return dispatcher.RunAsync(flows, _ => [], async p =>
            {
                if (++starts != 1) return;
                await release.Task;
                if (firstSucceeded) completed.Add(p.Id);
            }, default);
        }

        var first = Trigger(0);
        var second = Trigger(1);
        Assert.False(second.IsCompleted);
        Assert.Equal(1, starts);
        release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(expectedStarts, starts);
    }

    [Fact]
    public async Task SimultaneousEveryTimePlanStillRunsWhenEarlierSlotSucceedsWhileWaiting()
    {
        var daily = Timeline();
        daily.SkipCompleted = true;
        var batch = new ScheduledBatch(Day.AddHours(12), [daily, Timeline()]);
        var flows = batch.BuildFlows(_ => false, _ => true);
        var launched = new List<string>();
        await new PlanDispatcher(_ => true).RunAsync(flows, _ => [], p =>
        {
            launched.Add(p.Id);
            return Task.CompletedTask;
        }, default);
        Assert.Equal(new[] { "MAA", "ALAS" }, launched);
    }

    [Fact]
    public async Task StopDoesNotStartNextStep()
    {
        using var stop = new CancellationTokenSource();
        var flow = Assert.Single(new ScheduledBatch(Day, [Sequence()]).BuildFlows(_ => false, _ => true));
        var launched = new List<string>();
        await new PlanDispatcher().RunAsync([flow], _ => [], p =>
        {
            launched.Add(p.Id);
            stop.Cancel();
            return Task.CompletedTask;
        }, stop.Token);
        Assert.Equal("WW", Assert.Single(launched));
    }

    [Fact]
    public void EditorPreservesBothModesAndStepOrderAcrossSwitches()
    {
        var model = Timeline();
        var vm = new ScheduleGroupViewModel(model, () => { });
        vm.ModeIndex = 1;
        Assert.False(Assert.Single(vm.Times).Enabled);
        vm.AddRowCommand.Execute(null);
        model.Steps[0].Projects["A"] = "task";
        model.Steps[1].Projects["B"] = null;
        vm.Steps[1].MoveUpCommand.Execute(null);
        Assert.True(model.Steps[0].Projects.ContainsKey("B"));
        vm.ModeIndex = 0;
        Assert.Equal(6, vm.Times.Count);
        vm = new ScheduleGroupViewModel(model.Clone(), () => { }) { ModeIndex = 1 };
        Assert.Equal(2, vm.Steps.Count);
        Assert.True(vm.Steps[0].First);
        Assert.True(vm.Steps[1].Last);
    }

    [Fact]
    public void QueueCanRunASingleTimeOrEnabledTimesInOrderWithoutChangingTheSchedule()
    {
        var plan = Timeline();
        plan.Enabled = false;
        plan.SkipCompleted = true;
        plan.Times.Reverse();
        plan.Times[0].Enabled = false;
        plan.Times[0].Tasks.Projects["AP"] = "daily";
        plan.Times[0].LastFiredSlot = "already fired";
        plan.Times.Add(At("11:00", "AP", "WW"));
        var vm = new ScheduleGroupViewModel(plan, () => { });
        var all = vm.ManualRun();
        Assert.Equal(PlanMode.Sequence, all.Mode);
        Assert.False(all.SkipCompleted);
        Assert.Equal(5, all.Steps.Count);
        Assert.Equal("WW", Assert.Single(all.Steps[0].Projects).Key);
        Assert.Equal(3, all.Steps[2].Projects.Count);
        var selected = vm.ManualRun(TimeSpan.FromHours(19));
        Assert.Equal("daily", Assert.Single(selected.Steps).Projects["AP"]);
        selected.Steps[0].Projects.Clear();
        Assert.Equal("daily", plan.Times[0].Tasks.Projects["AP"]);
        Assert.Equal("already fired", plan.Times[0].LastFiredSlot);
        Assert.False(plan.Enabled);
        Assert.True(plan.SkipCompleted);
    }

    [Fact]
    public void QueueCanRunASequenceWithoutAnEnabledStartTime()
    {
        var plan = Sequence();
        plan.Times.Clear();
        var run = new ScheduleGroupViewModel(plan, () => { }).ManualRun();
        var flow = Assert.Single(new ScheduledBatch(Day, [run]).BuildFlows(_ => true, _ => true));
        Assert.Equal(new[] { 1, 1, 2, 2 }, flow.Steps.Select(step => step.Count));
        Assert.True(plan.SkipCompleted);
    }

    [Fact]
    public void OldGroupBecomesOrderedStepsAndKeepsEnabledTimes()
    {
        var plan = new ScheduleGroup { ProjectIds = ["A", "B"], Times = [At("10:00")] };
        plan.Upgrade();
        plan.Upgrade();
        Assert.Equal(PlanMode.Sequence, plan.Mode);
        Assert.Equal(new[] { "A", "B" }, plan.Steps.SelectMany(step => step.Projects.Keys));
        Assert.Equal("10:00", Assert.Single(plan.ActiveTimes()).Time);
    }
}

using System.Text.Json;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

/// <summary>A task plan can run a project somewhere else than its card says (#139).</summary>
public sealed class PlanTargetTests : IDisposable
{
    private static readonly DateTime Day = new(2026, 12, 22);
    private static readonly EmulatorInstanceInfo MuMu = new("mumu", EmulatorType.MuMu, "MuMu", "", "0", "A",
        EmulatorInstanceStatus.Offline, "127.0.0.1:16384");
    private static readonly EmulatorInstanceInfo Second = MuMu with { Index = "1", Name = "B" };
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ok-plan-target-{Guid.NewGuid():N}");

    public PlanTargetTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);

    private ScriptItemViewModel Project(bool emulator = false, ExecutionSessionMode card = ExecutionSessionMode.MainDesktop,
        bool child = true, GameResolution? childMax = null, string? resize = null)
    {
        var item = new ScriptItemViewModel(new ScriptManifest
        {
            Id = "ok-ww", Name = "OK-WW", Executable = "ok-ww.exe", SupportsChildSession = child, SupportsEmulator = emulator
        }, new InstalledScriptState { PreferredSessionMode = card, DesktopTargetEnabled = true, QueueResize = resize },
            new AppPaths(_root), childSessionMaxResolution: childMax);
        item.SyncEmulatorInstances([MuMu, Second]);
        return item;
    }

    private static ScheduleGroup Plan(params PlanTasks[] steps) =>
        new() { Name = "Plan", Mode = PlanMode.Sequence, SkipCompleted = false, Steps = [.. steps] };

    private static PlanTasks Step(string? target, string? task = null)
    {
        var step = new PlanTasks { Projects = { ["ok-ww"] = task } };
        if (target is not null) step.Targets["ok-ww"] = target;
        return step;
    }

    private static PlannedProject[] Planned(ScheduleGroup plan) =>
        new ScheduledBatch(Day, [plan]).BuildFlows(_ => false, _ => true).SelectMany(f => f.Projects).ToArray();

    [Fact]
    public async Task PlansSavedBeforeThisSettingFollowTheCard()
    {
        File.WriteAllText(Path.Combine(_root, "state.json"), """
            {"Scheduling":{"AdvancedMode":true,"Groups":[{"Mode":1,"Times":[{"Time":"08:00","Tasks":{"Projects":{"ok-ww":"daily"}}}],
            "Steps":[{"Projects":{"ok-ww":null}}]}]}}
            """);
        var store = new StateStoreService(new AppPaths(_root));
        var state = store.Load();
        var plan = Assert.Single(state.Scheduling.Groups);
        Assert.Empty(plan.Times[0].Tasks.Targets);
        Assert.Empty(plan.Steps[0].Targets);
        var batch = GroupSchedulePlanner.FindDue(state.Scheduling, Day.AddHours(8))!;
        var planned = Assert.Single(Assert.Single(batch.BuildFlows(_ => false, _ => true)).Projects);
        Assert.Equal(new PlannedProject("ok-ww", "daily"), planned);

        // Inheriting means using whatever the card says at that moment.
        var item = Project(card: ExecutionSessionMode.ChildSession);
        Assert.Equal(ExecutionSessionMode.ChildSession, Assert.Single(item.ResolveExecutionTargets(planned.Target)).SessionMode);
        item.IsMainDesktopSelected = true;
        Assert.Equal(ExecutionSessionMode.MainDesktop, Assert.Single(item.ResolveExecutionTargets(planned.Target)).SessionMode);

        plan.Times[0].Tasks.Targets["ok-ww"] = PlanTarget.ChildSession;
        await store.SaveAsync(state);
        var reloaded = store.Load().Scheduling.Groups[0];
        Assert.Equal(PlanTarget.ChildSession, reloaded.Times[0].Tasks.Targets["OK-WW"]);
        Assert.Empty(reloaded.Steps[0].Targets);
    }

    [Fact]
    public void EditorStoresTheTargetPerEntryWithoutTouchingTheCard()
    {
        var item = Project();
        var plan = Plan(Step(null), Step(null));
        var saves = 0;
        var vm = new ScheduleGroupViewModel(plan, () => saves++);
        vm.RefreshMembers([item]);
        var member = Assert.Single(vm.Steps[0].Chosen);
        Assert.True(member.ShowTargets);
        Assert.True(member.FollowsCardTarget);
        Assert.Equal(new string?[] { null, PlanTarget.MainDesktop, PlanTarget.ChildSession }, member.TargetOptions.Select(o => o.Key));

        member.Target = member.TargetOptions[2];
        Assert.Equal(1, saves);
        Assert.False(member.FollowsCardTarget);
        Assert.Equal(PlanTarget.ChildSession, plan.Steps[0].Targets["ok-ww"]);
        Assert.Empty(plan.Steps[1].Targets);
        Assert.Equal(ExecutionSessionMode.MainDesktop, item.SelectedSessionMode);
        Assert.Equal(PlanTarget.ChildSession, plan.Clone().Steps[0].Targets["ok-ww"]);

        var restored = JsonSerializer.Deserialize<ScheduleGroup>(JsonSerializer.Serialize(plan))!;
        vm = new ScheduleGroupViewModel(restored, () => { });
        vm.RefreshMembers([item]);
        member = Assert.Single(vm.Steps[0].Chosen);
        Assert.Equal(PlanTarget.ChildSession, member.Target.Key);
        Assert.True(Assert.Single(vm.Steps[1].Chosen).FollowsCardTarget);

        // The choice comes back with the project, and "follow" removes the entry again.
        member.Selected = false;
        Assert.Empty(restored.Steps[0].Targets);
        member.Selected = true;
        Assert.Equal(PlanTarget.ChildSession, restored.Steps[0].Targets["ok-ww"]);
        member.Target = member.TargetOptions[0];
        Assert.Empty(restored.Steps[0].Targets);
    }

    [Fact]
    public void MainDesktopOnlyProjectHasNothingToChoose()
    {
        var vm = new ScheduleGroupViewModel(Plan(Step(null)), () => { });
        vm.RefreshMembers([Project(child: false)]);
        Assert.False(Assert.Single(vm.Steps[0].Chosen).ShowTargets);
    }

    [Theory]
    [InlineData(ExecutionSessionMode.MainDesktop, PlanTarget.ChildSession, ExecutionSessionMode.ChildSession)]
    [InlineData(ExecutionSessionMode.ChildSession, PlanTarget.MainDesktop, ExecutionSessionMode.MainDesktop)]
    [InlineData(ExecutionSessionMode.ChildSession, null, ExecutionSessionMode.ChildSession)]
    public async Task ThePlannedPlaceReachesTheRunner(ExecutionSessionMode card, string? target, ExecutionSessionMode expected)
    {
        var item = Project(card: card);
        var plan = new ScheduleGroup
        {
            Mode = PlanMode.Timeline, SkipCompleted = false, Times = [new() { Time = "08:00", Tasks = Step(target) }]
        };
        var settings = new SchedulingSettings { AdvancedMode = true, Groups = [plan] };
        settings = JsonSerializer.Deserialize<SchedulingSettings>(JsonSerializer.Serialize(settings))!;
        var flows = GroupSchedulePlanner.FindDue(settings, Day.AddHours(8))!.BuildFlows(_ => false, _ => true);

        using var logs = new LogHubService(new AppPaths(_root));
        var main = new RecordingRunner(ExecutionSessionMode.MainDesktop);
        var child = new RecordingRunner(ExecutionSessionMode.ChildSession);
        var coordinator = new ScriptExecutionCoordinator([main, child], logs);
        await new PlanDispatcher().RunAsync(flows, p => item.EmulatorKeysFor(p.Target), async p =>
        {
            foreach (var place in item.ResolveExecutionTargets(p.Target))
                await coordinator.RunAsync(item.Manifest, place.SessionMode);
        }, default);
        Assert.Equal(expected == ExecutionSessionMode.MainDesktop ? 1 : 0, main.Runs);
        Assert.Equal(expected == ExecutionSessionMode.ChildSession ? 1 : 0, child.Runs);
        Assert.Equal(card, item.SelectedSessionMode);
    }

    [Fact]
    public void PlannedEmulatorReplacesTheCardSelectionAndIsReserved()
    {
        var item = Project(emulator: true);
        item.EmulatorTargetOptions[0].IsSelected = true;
        Assert.Equal(2, item.ResolveExecutionTargets().Count);

        var target = PlanTarget.Emulator(Second.InstanceKey);
        var resolved = item.ResolveExecutionTargets(target);
        Assert.Equal(Second, Assert.Single(resolved).EmulatorInstance);
        Assert.Equal([Second.InstanceKey], item.EmulatorKeysFor(target));
        Assert.True(item.HasCompleteEmulatorSelection(resolved, item.EmulatorKeysFor(target), target));
        Assert.False(item.HasCompleteEmulatorSelection(resolved, [MuMu.InstanceKey], target));

        var desktop = item.ResolveExecutionTargets(PlanTarget.MainDesktop);
        Assert.Equal(ExecutionTargetKind.Desktop, Assert.Single(desktop).Kind);
        Assert.Empty(item.EmulatorKeysFor(PlanTarget.MainDesktop));
        Assert.True(item.HasCompleteEmulatorSelection(desktop, [], PlanTarget.MainDesktop));
        Assert.Equal([MuMu.InstanceKey], item.SelectedEmulatorInstanceKeys);
    }

    [Fact]
    public void UnavailablePlaceNeverFallsBackAndStaysVisible()
    {
        Assert.Empty(Project(child: false).ResolveExecutionTargets(PlanTarget.ChildSession));
        Assert.Empty(Project().ResolveExecutionTargets(PlanTarget.Emulator(MuMu.InstanceKey)));
        Assert.Empty(Project().ResolveExecutionTargets("from-a-newer-version"));

        var item = Project(emulator: true);
        var target = PlanTarget.Emulator(Second.InstanceKey);
        item.SyncEmulatorInstances([MuMu]);
        Assert.Empty(item.ResolveExecutionTargets(target));
        Assert.Contains(Second.InstanceKey, item.TargetSummaryFor(target));
        var plan = Plan(Step(target));
        var vm = new ScheduleGroupViewModel(plan, () => { });
        vm.RefreshMembers([item]);
        Assert.Equal(target, Assert.Single(vm.Steps[0].Chosen).Target.Key);
        Assert.Equal(target, plan.Steps[0].Targets["ok-ww"]);
    }

    [Fact]
    public void ManualRunKeepsTargetsAndSplitsDifferentOnesOfTheSameTime()
    {
        var plan = new ScheduleGroup
        {
            Mode = PlanMode.Timeline,
            Times =
            [
                new() { Time = "08:00", Tasks = Step(PlanTarget.ChildSession) },
                new() { Time = "08:00", Tasks = Step(PlanTarget.MainDesktop) }
            ]
        };
        var run = new ScheduleGroupViewModel(plan, () => { }).ManualRun();
        Assert.Equal(new string?[] { PlanTarget.ChildSession, PlanTarget.MainDesktop }, Planned(run).Select(p => p.Target));

        plan.Mode = PlanMode.Sequence;
        plan.Steps = [Step(PlanTarget.MainDesktop), Step(null)];
        run = new ScheduleGroupViewModel(plan, () => { }).ManualRun();
        Assert.Equal(new string?[] { PlanTarget.MainDesktop, null }, Planned(run).Select(p => p.Target));
    }

    [Fact]
    public void ResizeIsLimitedByTheChildSessionOnlyWhenPlannedThere()
    {
        var manifest = Project().Manifest;
        var install = Directory.CreateDirectory(new AppPaths(_root).ResolveInstallDirectory(manifest)).FullName;
        File.WriteAllText(Path.Combine(install, manifest.Executable), "");
        File.WriteAllText(Path.Combine(install, "config.py"), "config = {'onetime_tasks': [['src.tasks.DailyTask', 'DailyTask']]}");
        Assert.True(GameResolution.TryParse("1920x1080", out var max));
        var item = Project(childMax: max, resize: "2560x1440");
        item.SelectedQueueTaskOption = item.QueueTaskOptions.Last();
        Assert.NotNull(item.QueueTask);
        Assert.Equal("2560x1440", item.QueueResizeFor(null)!.ToString());
        Assert.Equal("2560x1440", item.QueueResizeFor(PlanTarget.MainDesktop)!.ToString());
        Assert.Equal("1920x1080", item.QueueResizeFor(PlanTarget.ChildSession)!.ToString());
        Assert.Equal("2560x1440", item.QueueResizeStateValue);
    }

    private sealed class RecordingRunner(ExecutionSessionMode mode) : IScriptSessionRunner
    {
        public int Runs { get; private set; }
        public ExecutionSessionMode SessionMode => mode;
        public bool IsRunning(string scriptId) => false;
        public Task<ScriptRunResult> RunAsync(ScriptManifest manifest, string? argumentsOverride = null,
            CancellationToken cancellationToken = default, RunCapture? capture = null)
        {
            Runs++;
            return Task.FromResult(new ScriptRunResult(manifest.Id, 0, false));
        }
        public Task StopAsync(string scriptId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

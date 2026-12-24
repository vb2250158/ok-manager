using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Models.QueueEnvironment;

namespace ScriptManager.Tests;

public sealed class ParallelQueueTests
{
    private sealed class Project(QueueEnvironment environments)
    {
        public QueueEnvironment Environments { get; } = environments;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly List<Project> _waiting = [];
    private readonly List<Project> _started = [];
    private bool _connected = true;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualQueueIsolatesMalformedTaskAndOtherFailuresAndContinuesOnce(bool parallel)
    {
        var visited = new HashSet<string>();
        var failures = new List<string>();
        var started = new List<string>();
        var completed = new List<string>();
        string[] ids = ["m7a", "broken", "timeout", "next"];
        string[] Pending() => ids.Where(id => !visited.Contains(id)).ToArray();
        Task Run(string id) => ParallelQueue.RunManualProjectAsync(new(id, "daily"), visited, async () =>
        {
            started.Add(id);
            if (id == "m7a")
            {
                var list = March7thTaskService.ParseTasks("""[{"id":"daily","name":"\ud800"}]""");
                if (list.Count == 0) throw new InvalidOperationException("missing task");
            }
            await Task.Yield();
            if (id == "broken") throw new IOException("bad helper");
            if (id == "timeout") throw new OperationCanceledException("local timeout");
            completed.Add(id);
        }, (project, _) => failures.Add(project.Id), CancellationToken.None);

        if (parallel)
            await ParallelQueue.RunAsync(MainDesktop | Emulator, Pending,
                id => id == "broken" ? Emulator : MainDesktop, Run, () => true,
                _ => Task.FromResult(true), CancellationToken.None);
        else
            foreach (var id in ids) await Run(id);
        await Run("m7a"); // A repeated selection in this run may not count a second failure.
        Assert.Empty(Pending());
        Assert.Equal(ids.Order(), started.Order());
        Assert.Equal(new[] { "broken", "m7a", "timeout" }, failures.Order());
        Assert.Equal(new[] { "next" }, completed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManualStopLeavesPendingProjectsForTheCancellationPass(bool parallel)
    {
        using var stop = new CancellationTokenSource();
        var visited = new HashSet<string>();
        var started = new List<string>();
        string[] ids = ["m7a", "next"];
        Task Run(string id) => ParallelQueue.RunManualProjectAsync(new(id, null), visited, () =>
        {
            started.Add(id);
            stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, (_, _) => Assert.Fail("User stop is not a project failure"), stop.Token);
        if (parallel)
            await ParallelQueue.RunAsync(MainDesktop | Emulator, () => ids, _ => MainDesktop, Run, () => true,
                _ => Task.FromResult(true), stop.Token);
        else
            foreach (var id in ids) await Run(id);
        Assert.Equal(new[] { "m7a" }, started);
        Assert.Empty(visited);
    }

    private Task Dispatch(QueueEnvironment selection, CancellationToken ct = default, Func<Task<bool>>? connect = null)
        => ParallelQueue.RunAsync(selection, () => _waiting, p => p.Environments,
            p =>
            {
                Assert.True(_waiting.Remove(p));
                _started.Add(p);
                p.Started.SetResult();
                return p.Finished.Task;
            }, () => _connected, _ => connect?.Invoke() ?? throw new InvalidOperationException("Unexpected login"), ct);

    [Fact]
    public void Settings_DefaultToSequentialAndRejectInvalidCombinations()
    {
        var settings = new SchedulingSettings();
        Assert.Equal(None, settings.ActiveParallelEnvironments);
        settings.ParallelExecution = true;
        Assert.Equal(All, settings.ActiveParallelEnvironments);
        foreach (var invalid in new[] { None, MainDesktop, Emulator, ChildSession, (QueueEnvironment)15 })
        {
            settings.ParallelEnvironments = invalid;
            Assert.Equal(None, settings.ActiveParallelEnvironments);
        }
    }

    [Fact]
    public async Task SchedulingPagePreservesSelectionWhenDisabledAndRequiresTwoEnvironments()
    {
        var root = Directory.CreateTempSubdirectory("ParallelQueueTests-");
        try
        {
            var store = new StateStoreService(new AppPaths(root.FullName));
            var state = new AppState();
            var vm = new SchedulingViewModel(store, state, new PowerCountdownViewModel());
            Assert.False(vm.ParallelExecution);
            vm.ParallelExecution = true;
            vm.ParallelEmulator = false;
            Assert.True(vm.CanToggleEmulator);
            Assert.False(vm.CanToggleChildSession);
            Assert.False(vm.CanToggleMainDesktop);
            vm.ParallelChildSession = false;
            Assert.True(vm.ParallelChildSession);
            Assert.Equal(MainDesktop | ChildSession, state.Scheduling.ActiveParallelEnvironments);
            vm.ParallelExecution = false;
            await store.SaveAsync(state);
            var restored = store.Load().Scheduling;
            Assert.Equal(None, restored.ActiveParallelEnvironments);
            Assert.Equal(MainDesktop | ChildSession, restored.ParallelEnvironments);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void EmulatorUsesItsOwnEnvironmentEvenThoughItsRunnerUsesTheMainDesktop()
    {
        var emulator = ExecutionTarget.Emulator(new EmulatorInstanceInfo("mumu", EmulatorType.MuMu, "MuMu",
            "manager.exe", "1", "Test", EmulatorInstanceStatus.Offline, "localhost:16416"));
        Assert.Equal(Emulator, ParallelQueue.RequiredEnvironments([emulator, emulator]));
        Assert.Equal(ChildSession | Emulator, ParallelQueue.RequiredEnvironments(
            [ExecutionTarget.Desktop(ExecutionSessionMode.ChildSession), emulator]));
        Assert.Equal(MainDesktop, ParallelQueue.RequiredEnvironments(
            [ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop)]));
    }

    [Fact]
    public async Task LoginPrecedesEmulatorAndChildQueueAdvancesWhileOtherProjectsAreBusy()
    {
        var alas = new Project(Emulator);
        var ww = new Project(ChildSession);
        var ap = new Project(ChildSession);
        var desktop = new Project(MainDesktop);
        _waiting.AddRange([alas, ww, ap, desktop]);
        _connected = false;
        var login = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = Dispatch(All, connect: () => login.Task);
        Assert.Empty(_started);
        _connected = true;
        login.SetResult(true);
        await desktop.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([alas, ww, desktop], _started);
        ww.Finished.SetResult();
        await ap.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([alas, ww, desktop, ap], _started);
        desktop.Finished.SetResult();
        ap.Finished.SetResult();
        Assert.False(run.IsCompleted);
        alas.Finished.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(_waiting);
    }

    [Theory]
    [InlineData(MainDesktop, ChildSession, Emulator)]
    [InlineData(Emulator, ChildSession, MainDesktop)]
    [InlineData(MainDesktop, Emulator, ChildSession)]
    public async Task SelectedPairRunsTogetherAndLeavesOtherProjectsForSequentialExecution(
        QueueEnvironment first, QueueEnvironment second, QueueEnvironment other)
    {
        var a = new Project(first);
        var b = new Project(second);
        var deferred = new Project(other);
        var mixed = new Project(first | other);
        var missing = new Project(None);
        _waiting.AddRange([deferred, a, mixed, b, missing]);
        var run = Dispatch(first | second);
        Assert.Equal([a, b], _started);
        a.Finished.SetResult();
        b.Finished.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([deferred, mixed, missing], _waiting);
    }

    [Fact]
    public async Task MultiTargetProjectReservesBothEnvironmentsWithoutOvertakingOrDuplicates()
    {
        var first = new Project(MainDesktop);
        var mixed = new Project(MainDesktop | Emulator);
        var last = new Project(Emulator);
        var child = new Project(ChildSession);
        _waiting.AddRange([first, mixed, last, child]);
        var run = Dispatch(All);
        Assert.Equal([first, child], _started);
        first.Finished.SetResult();
        await mixed.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(last.Started.Task.IsCompleted);
        mixed.Finished.SetResult();
        await last.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        last.Finished.SetResult();
        child.Finished.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([first, child, mixed, last], _started);
    }

    [Fact]
    public async Task RechecksLiveQueueAndDrainsActiveProjectsOnStop()
    {
        using var stop = new CancellationTokenSource();
        var desktop = new Project(MainDesktop);
        var obsolete = new Project(MainDesktop);
        var replacement = new Project(MainDesktop);
        var child = new Project(ChildSession);
        var pending = new Project(ChildSession);
        _waiting.AddRange([desktop, obsolete, child, pending]);
        var run = Dispatch(All, stop.Token);
        _waiting.Remove(obsolete);
        _waiting.Add(replacement);
        desktop.Finished.SetResult();
        await replacement.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        child.Finished.SetResult();
        Assert.False(run.IsCompleted);
        replacement.Finished.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([desktop, child, replacement], _started);
        Assert.Equal([pending], _waiting);
    }

    [Fact]
    public async Task ChildAddedDuringEmulationWaitsForSafeLogonBeforeNextEmulator()
    {
        _connected = false;
        var emulator = new Project(Emulator);
        var next = new Project(Emulator);
        var main = new Project(MainDesktop);
        var anotherMain = new Project(MainDesktop);
        var child = new Project(ChildSession);
        _waiting.AddRange([emulator, main, next, anotherMain]);
        var run = Dispatch(All, connect: () =>
        {
            Assert.True(emulator.Finished.Task.IsCompleted);
            _connected = true;
            return Task.FromResult(true);
        });
        _waiting.Add(child);
        main.Finished.SetResult();
        await anotherMain.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(_connected);
        Assert.False(child.Started.Task.IsCompleted);
        emulator.Finished.SetResult();
        await child.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(_connected);
        Assert.True(next.Started.Task.IsCompleted);
        next.Finished.SetResult();
        child.Finished.SetResult();
        anotherMain.Finished.SetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task FailedLoginReturnsUnclaimedProjectsToSerialQueue()
    {
        _connected = false;
        _waiting.AddRange([new(Emulator), new(ChildSession)]);
        await Dispatch(All, connect: () => Task.FromResult(false));
        Assert.Empty(_started);
        Assert.Equal(2, _waiting.Count);
    }
}

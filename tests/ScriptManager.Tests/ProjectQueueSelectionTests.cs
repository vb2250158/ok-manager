using System.Text.Json;
using ScriptManager.App.Services;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class ProjectQueueSelectionTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ok-manager-selection-");
    private readonly AppPaths _paths;
    private readonly AppState _state = new();

    public ProjectQueueSelectionTests() => _paths = new(_root.FullName);
    public void Dispose() => _root.Delete(true);

    private void Bind(string id, string task, int enabled = 1)
    {
        var profiles = Directory.CreateDirectory(Path.Combine(_root.FullName, "custom", "claim-profiles"));
        File.WriteAllText(Path.Combine(profiles.FullName, id + ".json"), JsonSerializer.Serialize(new
        {
            ScriptId = id, DailyTasks = new[] { task },
            Bindings = Enumerable.Range(0, Math.Max(1, enabled)).Select(index => new
            {
                TargetKey = "desktop:MainDesktop", Enabled = index < enabled, AccountKey = Guid.NewGuid().ToString("N")
            })
        }));
    }

    private ScriptItemViewModel Card(string id, string task = "", bool queued = true)
    {
        var manifest = new ScriptManifest { Id = id, Name = id, Executable = "fixture.exe", SupportsChildSession = true };
        Directory.CreateDirectory(_paths.ResolveInstallDirectory(manifest));
        File.WriteAllText(_paths.ResolveExecutablePath(manifest), "");
        if (task != "" && id != March7thQueueArguments.ScriptId)
            File.WriteAllText(Path.Combine(_paths.ResolveInstallDirectory(manifest), "config.py"),
                $"config = {{'onetime_tasks': [['src.tasks.Other', 'OtherTask'], ['src.tasks.Sample', '{task}']]}}");
        _state.AddedProjectIds.Add(id);
        var saved = _state.Scripts[id] = new()
        {
            ScriptId = id, QueueTask = queued ? task : null, RunTask = task,
            PreferredSessionMode = ExecutionSessionMode.MainDesktop,
            March7thAccount = id == March7thQueueArguments.ScriptId ? March7thQueueArguments.Current : null
        };
        Bind(id, task);
        return new(manifest, saved, _paths);
    }

    private ProjectQueueSelection Select(string ids, params ScriptItemViewModel[] cards)
    {
        Assert.True(QueueRunOptions.TryParse(["--run-projects", ids, "--skip-if-done"], out var options));
        return new(options!, cards, _state, _paths);
    }

    [Fact]
    public async Task OneStepPerSelectedProjectInRequestedOrderEvenOutsideTheQueue()
    {
        var omitted = Card("okww", "DailyTask");
        var standard = Card("zzz-od");
        var unqueued = Card("ok-nte", "DailyRoutineTask", queued: false);
        var other = Card("custom-ok-nikke-cn");
        var before = JsonSerializer.Serialize(_state);
        var selection = Select("ok-nte,custom-ok-nikke-cn,zzz-od", omitted, standard, unqueued, other);
        Assert.False(selection.Flow.SkipCompleted);
        Assert.Null(selection.Flow.ScheduledSlot);
        Assert.All(selection.Flow.Steps, step => Assert.Single(step));
        Assert.Equal(["DailyRoutineTask", "", ""], selection.Flow.Projects.Select(project => project.Option));
        var log = new List<string>();
        var cards = new[] { omitted, standard, unqueued, other }.ToDictionary(card => card.Id);
        var failures = new List<string>();
        var dispatcher = new PlanDispatcher(_ => true, (project, _) => failures.Add(project.Id));
        await dispatcher.RunAsync([selection.Flow], _ => [], async project =>
        {
            selection.Validate(cards[project.Id]);
            log.Add(project.Id);
            await Task.Yield();
            if (project.Id == unqueued.Id) throw new IOException();
        }, CancellationToken.None, _ => ExecutionSessionMode.MainDesktop);
        Assert.Equal(["ok-nte", "custom-ok-nikke-cn", "zzz-od"], log);
        Assert.Equal(["ok-nte"], failures);
        Assert.Throws<InvalidOperationException>(() => selection.Validate(omitted));
        Assert.False(unqueued.IsInQueue);
        Assert.Equal(before, JsonSerializer.Serialize(_state));
    }

    [Fact]
    public async Task StopCancelsLaterStepsWithoutAnyQueuedCards()
    {
        var one = Card("ok-ap", "DailyTask", false);
        var two = Card("ok-spa", "AutoDailyTask", false);
        var selection = Select("ok-ap,ok-spa", two, one);
        var started = new List<string>();
        using var stop = new CancellationTokenSource();
        await new PlanDispatcher().RunAsync([selection.Flow], _ => [], project =>
        {
            started.Add(project.Id);
            stop.Cancel();
            return Task.CompletedTask;
        }, stop.Token);
        Assert.Equal(["ok-ap"], started);
    }

    [Fact]
    public void MissingOrAmbiguousCardFailsBeforeAnyStep()
    {
        var card = Card("okww");
        Assert.Throws<InvalidOperationException>(() => Select("okww,ok-ap", card));
        Assert.Throws<InvalidOperationException>(() => Select("okww", card, card));
        Assert.Throws<InvalidOperationException>(() => Select("okww"));
    }

    [Theory]
    [InlineData("account")]
    [InlineData("disabled")]
    [InlineData("ambiguous")]
    [InlineData("task")]
    [InlineData("profile")]
    [InlineData("directory")]
    [InlineData("child")]
    [InlineData("replacement")]
    [InlineData("no saved task")]
    public void EditsOrMissingBindingBlockOnlyThatProject(string change)
    {
        var first = Card("ok-end-field", "DailyTask");
        var next = Card("zzz-od");
        var list = Select("ok-end-field,zzz-od", first, next);
        list.Validate(first);
        switch (change)
        {
            case "account": Bind(first.Id, "DailyTask"); break;
            case "disabled": Bind(first.Id, "DailyTask", 0); break;
            case "ambiguous": Bind(first.Id, "DailyTask", 2); break;
            case "task": first.SelectedQueueTaskOption = first.QueueTaskOptions[0]; break;
            case "profile": Bind(first.Id, "OtherTask"); break;
            case "directory": first.Manifest.InstallDirectory = "different"; break;
            case "child": first.SelectedSessionModeOption = first.AvailableSessionModes.Last(); break;
            case "replacement": first = Card(first.Id, "DailyTask"); break;
            case "no saved task": _state.Scripts.Remove(first.Id); break;
        }
        Assert.Throws<InvalidOperationException>(() => list.Validate(first));
        list.Validate(next);
    }

    [Fact]
    public void SelectedRunRetainsManualAttemptsWithoutChangingQueueOrPlanSuccess()
    {
        var selected = Card("okww", "DailyTask");
        var cards = new List<ScriptItemViewModel> { selected };
        var list = Select(selected.Id, selected);
        var now = DateTimeOffset.Now;
        var day = DailyResetSchedule.GetLogicalDate(now, _state.DailyResetHour);
        var entry = new RunHistoryEntry
        {
            StartedAt = now, IsQueueRun = ProjectQueueSelection.TracksQueueProgress(false, list),
            Items = [new() { ScriptId = selected.Id, StartedAt = now, Status = RunHistoryItemStatus.Succeeded }]
        };
        Assert.True(DailyResetSchedule.GetLatestItemPerScriptForDay([entry], day, _state.DailyResetHour).ContainsKey(selected.Id));
        Assert.Empty(DailyResetSchedule.GetQueueProgress([entry], day, _state));
        Assert.Empty(GroupSchedulePlanner.SuccessfulProjects([entry], day, _state));
        Assert.True(ProjectQueueSelection.TracksQueueProgress(false, null));
        Assert.False(ProjectQueueSelection.TracksQueueProgress(true, null));

        var live = new ProjectQueueSelection(QueueOptions(), cards, _state, _paths);
        cards.Clear();
        Assert.Throws<InvalidOperationException>(() => live.Validate(selected));

        static QueueRunOptions QueueOptions()
        {
            Assert.True(QueueRunOptions.TryParse(["--run-projects", "okww"], out var options));
            return options!;
        }
    }

    [Fact]
    public void CurrentAccountOnlyWithNoEmulators()
    {
        var card = Card("m7a", "routine");
        var selection = Select(card.Id, card);
        selection.Validate(card);
        card.SelectedMarch7thAccount = card.March7thAccountOptions.Single(a => a.Value == March7thQueueArguments.All);
        Assert.Throws<InvalidOperationException>(() => selection.Validate(card));
        var other = Card("ok-ap");
        other.Manifest.SupportsEmulator = true;
        var saved = _state.Scripts[other.Id];
        saved.SelectedEmulatorInstanceKeys.Add("device");
        var mixed = new ScriptItemViewModel(other.Manifest, saved, _paths);
        Assert.Throws<InvalidOperationException>(() => Select(mixed.Id, mixed).Validate(mixed));
    }
}

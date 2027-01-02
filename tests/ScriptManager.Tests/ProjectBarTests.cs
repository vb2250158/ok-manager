using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class ProjectBarTests : IDisposable
{
    private readonly AppPaths _paths = new(Directory.CreateTempSubdirectory("ok-manager-tests-").FullName);
    private readonly ScriptManifest _manifest = new()
    {
        Id = "project", Name = "Sample", Executable = "sample.exe", SupportsChildSession = true
    };

    public ProjectBarTests()
    {
        Directory.CreateDirectory(_paths.ResolveInstallDirectory(_manifest));
        File.WriteAllText(_paths.ResolveExecutablePath(_manifest), "");
    }

    public void Dispose() => Directory.Delete(_paths.BaseDirectory, recursive: true);

    private void WriteTasks() => File.WriteAllText(Path.Combine(_paths.ResolveInstallDirectory(_manifest), "config.py"),
        """
        config = {'onetime_tasks': [
            ['src.tasks.LauncherTask', 'LauncherTask'],
            ['src.tasks.DailyTask', 'DailyTask'],
            ['src.tasks.FishingTask', 'FishingTask']
        ]}
        """);

    private ScriptsViewModel CreateList(AppState state) =>
        new(_paths, new ManifestService(_paths), new StateStoreService(_paths), state,
            new QueueViewModel(new PowerCountdownViewModel()));

    [Fact]
    public async Task ProjectResetPickerPersistsMidnightAndCanReturnToInheritance()
    {
        var state = new AppState { DailyResetHour = 4, AddedProjectIds = [_manifest.Id] };
        var list = CreateList(state);
        list.ApplyManifests(new([_manifest], []));
        var item = Assert.Single(list.Scripts);
        Assert.Equal(25, item.DailyResetOptions.Count);
        Assert.Null(item.DailyResetHour);
        var at = new DateTimeOffset(new DateTime(2026, 12, 15, 2, 0, 0, DateTimeKind.Local));
        var today = DateOnly.FromDateTime(at.LocalDateTime);
        Assert.Equal(today.AddDays(-1), DailyResetSchedule.GetProjectDate(state, item.Id, at));

        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        list.DailyResetHourChanged += () => saved.TrySetResult();
        item.DailyResetIndex = 1;
        await saved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var store = new StateStoreService(_paths);
        var loaded = store.Load();
        var restored = new ScriptItemViewModel(_manifest, loaded.Scripts[item.Id], _paths);
        restored.RefreshLocalization();
        Assert.Equal(0, restored.DailyResetHour);
        Assert.Equal(today, DailyResetSchedule.GetProjectDate(loaded, item.Id, at));

        saved = new(TaskCreationOptions.RunContinuationsAsynchronously);
        item.DailyResetIndex = 0;
        await saved.Task.WaitAsync(TimeSpan.FromSeconds(5));
        loaded = store.Load();
        Assert.Null(loaded.Scripts[item.Id].DailyResetHour);
        Assert.Equal(today.AddDays(-1), DailyResetSchedule.GetProjectDate(loaded, item.Id, at));
        loaded.DailyResetHour = 1;
        Assert.Equal(today, DailyResetSchedule.GetProjectDate(loaded, item.Id, at));
    }

    [Theory]
    [InlineData("OK-WW（鸣潮自动化）", "OK-WW", "鸣潮自动化")]
    [InlineData("OK-WW (Wuthering Waves)", "OK-WW", "Wuthering Waves")]
    public void CompactTitleKeepsGameAndFullVersionAvailable(string fullName, string title, string game)
    {
        _manifest.Name = fullName;
        var item = new ScriptItemViewModel(_manifest, new InstalledScriptState { InstalledVersion = "master@v3.8.20" }, _paths);
        Assert.Equal(title, item.CardTitle);
        Assert.Equal(game, item.CardSubtitle);
        Assert.Equal("v3.8.20", item.CardVersion);
        Assert.Equal("master@v3.8.20", item.TitleVersion);
        Assert.Equal(fullName, item.Name);
        item.StatusMessage = "Stopped";
        Assert.Equal("Stopped", item.CardSubtitle);
    }

    [Fact]
    public void CustomProjectKeepsParenthesesInItsName()
    {
        _manifest.Name = "Daily (backup)";
        _manifest.Source.Type = DownloadSourceType.Custom;
        var item = new ScriptItemViewModel(_manifest, null, _paths);
        Assert.Equal(_manifest.Name, item.CardTitle);
    }

    [Fact]
    public async Task UnqueuedTaskAndTargetSurviveToggleSaveAndRestart()
    {
        WriteTasks();
        _manifest.QueueArguments = "-t FishingTask";
        var item = new ScriptItemViewModel(_manifest, null, _paths);
        Assert.False(item.IsInQueue);
        Assert.True(item.ShowTaskPicker);
        Assert.True(item.ShowDesktopOnlySessionPicker);
        Assert.Equal("FishingTask", item.QueueTaskName);
        item.SelectedQueueTaskOption = item.QueueTaskOptions.First();
        item.SelectedSessionModeOption = item.AvailableSessionModes.Last();
        item.SelectedResolutionOption = item.ResolutionOptions[1];
        Assert.Null(item.QueueTaskStateValue);
        item.IsQueueEnabled = true;
        Assert.Equal("DailyTask", item.QueueTaskStateValue);
        item.IsQueueEnabled = false;
        item.RefreshLocalization();
        item.RefreshOneTimeTasks();
        await CreateList(new AppState()).SaveScriptStateAsync(item);

        var saved = new StateStoreService(_paths).Load().Scripts[item.Id];
        Assert.Null(saved.QueueTask);
        Assert.Equal("DailyTask", saved.RunTask);
        var restored = new ScriptItemViewModel(_manifest, saved, _paths);
        Assert.False(restored.IsInQueue);
        Assert.True(restored.CanStart);
        Assert.True(restored.HasValidTask);
        Assert.Equal(2, restored.QueueTask!.Index);
        Assert.Equal(item.QueueResize, restored.QueueResize);
        Assert.NotNull(restored.QueueResize);
        Assert.Equal(ExecutionSessionMode.ChildSession, Assert.Single(restored.ResolveExecutionTargets()).SessionMode);
        restored.IsQueueEnabled = true;
        Assert.Equal("DailyTask", restored.QueueTaskStateValue);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", true)]
    public void LegacyFixedWorkflowPreservesMembership(string? value, bool queued)
    {
        var item = new ScriptItemViewModel(_manifest, new InstalledScriptState { QueueTask = value }, _paths);
        Assert.Equal(queued, item.IsInQueue);
        Assert.Equal(value, item.QueueTaskStateValue);
        Assert.False(item.ShowTaskPicker);
        Assert.True(item.HasValidTask);
        Assert.True(item.HasRunTarget);
    }

    [Fact]
    public void LegacyInstanceRemainsSelectedOutsideQueueAndMissingInstancesDoNotSilentlyRun()
    {
        _manifest.QueueArguments = "--autostart";
        var config = Directory.CreateDirectory(Path.Combine(_paths.ResolveInstallDirectory(_manifest), "config"));
        var file = Path.Combine(config.FullName, "mxu-sample.json");
        const string json = """{"instances":[{"id":"1","name":"Base"}]}""";
        File.WriteAllText(file, json);
        var item = new ScriptItemViewModel(_manifest, new InstalledScriptState { QueueTask = "instance:Base" }, _paths);
        Assert.True(item.IsInQueue);
        item.IsQueueEnabled = false;
        Assert.Equal("Base", item.QueueInstance);
        File.Delete(file);
        item.RefreshOneTimeTasks();
        Assert.False(item.HasValidTask);
        Assert.True(item.CanStart);
        Assert.Equal("instance:Base", item.RunTaskStateValue);
        File.WriteAllText(file, json);
        item.RefreshOneTimeTasks();
        Assert.True(item.HasValidTask);
        Assert.Equal("Base", item.QueueInstance);
        Assert.Null(item.QueueTaskStateValue);
    }

    [Fact]
    public void MissingTaskBlocksAutomationUntilReselected()
    {
        WriteTasks();
        var item = new ScriptItemViewModel(_manifest, new InstalledScriptState { RunTask = "Removed" }, _paths);
        Assert.False(item.HasValidTask);
        Assert.True(item.CanStart);
        item.SelectedQueueTaskOption = item.QueueTaskOptions.Last();
        Assert.True(item.HasValidTask);
        Assert.Equal("FishingTask", item.QueueTaskName);
        Assert.False(item.IsInQueue);
    }

    [Fact]
    public void M9a_SwitchesBetweenSavedDesktopAndEmulatorWithoutDuplicateRuns()
    {
        _manifest.AppAdapter = ScriptAppAdapter.M9a;
        _manifest.SupportsEmulator = true;
        _manifest.DesktopTargetEnabledByDefault = false;
        var saved = new InstalledScriptState { DesktopTargetEnabled = true, QueueTask = "" };
        var item = new ScriptItemViewModel(_manifest, saved, _paths);
        var first = new EmulatorInstanceInfo("mumu", EmulatorType.MuMu, "MuMu", "", "0", "A",
            EmulatorInstanceStatus.Offline, "127.0.0.1:16384");
        item.SyncEmulatorInstances([first, first with { Index = "1" }]);
        Assert.True(item.IsMainDesktopSelected);
        item.EmulatorTargetOptions[0].IsSelected = true;
        Assert.False(item.IsMainDesktopSelected);
        item.EmulatorTargetOptions[1].IsSelected = true;
        Assert.Equal(2, item.ResolveExecutionTargets().Count);
        saved.SelectedEmulatorInstanceKeys = item.SelectedEmulatorInstanceKeys.ToList();
        var reloaded = new ScriptItemViewModel(_manifest, saved, _paths);
        reloaded.SyncEmulatorInstances([first]);
        Assert.Equal(first, Assert.Single(reloaded.ResolveExecutionTargets()).EmulatorInstance);
        reloaded.IsMainDesktopSelected = true;
        Assert.Empty(reloaded.SelectedEmulatorInstanceKeys);
        Assert.False(reloaded.EmulatorTargetOptions[0].IsSelected);
        Assert.Single(reloaded.ResolveExecutionTargets());
    }

    [Fact]
    public async Task QueueSkipsOnlyProjectsSharingTheUnverifiedCheckout()
    {
        ScriptItemViewModel Project(string id, string folder)
        {
            var manifest = new ScriptManifest
            {
                Id = id, Name = id, InstallDirectory = Path.Combine(_paths.BaseDirectory, folder), Executable = "sample.exe",
                Source = new DownloadSource { Type = DownloadSourceType.GitCheckout }
            };
            Directory.CreateDirectory(Path.Combine(_paths.ResolveInstallDirectory(manifest), ".git"));
            File.WriteAllText(_paths.ResolveExecutablePath(manifest), "");
            return new ScriptItemViewModel(manifest, new InstalledScriptState { QueueTask = "" }, _paths);
        }

        var first = Project("failure", "checkout");
        var alias = Project("same", Path.Combine("CHECKOUT", ".") + Path.DirectorySeparatorChar);
        var other = Project("other", "checkout-other");
        var pending = new List<ScriptItemViewModel> { first, alias, other };
        var failures = new QueueGitFailures();
        Assert.All(pending, item => Assert.NotEqual(QueueEnvironment.None, failures.EnvironmentsFor(item)));

        var cause = new GitCheckoutRecoveryException("unverified", new InvalidOperationException());
        Assert.True(failures.Record(QueueGitFailures.CheckoutFor(first), InstallResult.Failed(cause.Message, cause, CancellationToken.None)));
        Assert.False(failures.Record(QueueGitFailures.CheckoutFor(other), InstallResult.Failed("safe fallback")));
        Assert.Contains(cause.Message, failures.ErrorFor(first));
        Assert.Equal(failures.ErrorFor(first), failures.ErrorFor(alias));
        Assert.Null(failures.ErrorFor(other));

        await ParallelQueue.RunAsync<ScriptItemViewModel>(QueueEnvironment.All, () => pending,
            failures.EnvironmentsFor, item =>
            {
                Assert.Same(other, item);
                Assert.True(pending.Remove(item));
                return Task.CompletedTask;
            }, () => true, _ => throw new InvalidOperationException(), CancellationToken.None);

        Assert.Equal([first, alias], pending);
        Assert.NotNull(failures.ErrorFor(alias, explicitRun: true));

        var next = new QueueGitFailures(item => item == first);
        Assert.Null(next.ErrorFor(alias));
        Assert.NotNull(next.ErrorFor(first));
        Assert.Null(next.ErrorFor(first, explicitRun: true));
        Assert.Equal(QueueEnvironment.None, next.EnvironmentsFor(first));
        Directory.Delete(Path.Combine(other.InstallDirectory, ".git"));
        Assert.NotNull(next.ErrorFor(other, explicitRun: true));
    }

    [Fact]
    public void QueueFailureMappingRetainsRecoveryAndCancellationRules()
    {
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        var recovery = new GitCheckoutRecoveryException("unverified", new InvalidOperationException());
        var cancelled = InstallResult.Failed("cancelled", new OperationCanceledException("cancelled", recovery), stopped.Token);
        Assert.True(cancelled.Cancelled);
        Assert.True(cancelled.SkipQueueRun);
        var unconfirmed = InstallResult.Failed("unknown", new QueueInstallExitUnconfirmedException(recovery), stopped.Token);
        Assert.True(unconfirmed.Cancelled);
        Assert.True(unconfirmed.SkipQueueRun);
        Assert.True(InstallResult.Failed("stalled", new QueueInstallStalledException(), CancellationToken.None).SkipQueueRun);
        var ordinary = new InvalidOperationException();
        Assert.True(InstallResult.Failed("repair", ordinary, CancellationToken.None, repairing: true).SkipQueueRun);
        Assert.False(InstallResult.Failed("ordinary", ordinary, CancellationToken.None).SkipQueueRun);
    }

    [Fact]
    public async Task EmulatorOnlyWarningFollowsDiscoveredTargetsWithoutBlockingOtherProjects()
    {
        var desktop = new ScriptItemViewModel(_manifest, new InstalledScriptState { QueueTask = "" }, _paths);
        var alas = new ScriptManifest { Id = "alas", Name = "ALAS", SupportsEmulator = true, SupportsDesktop = false };
        var item = new ScriptItemViewModel(alas, new InstalledScriptState
        {
            DesktopTargetEnabled = true, PreferredSessionMode = ExecutionSessionMode.MainDesktop, QueueTask = ""
        }, _paths);
        var first = new EmulatorInstanceInfo("mumu", EmulatorType.MuMu, "MuMu", "", "0", "A",
            EmulatorInstanceStatus.Offline, "127.0.0.1:16384");
        var second = first with { Index = "1", Name = "B" };
        var changed = new List<string?>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        item.SyncEmulatorInstances([first, second]);
        Assert.True(item.NeedsEmulatorSelection);
        Assert.Empty(item.ResolveExecutionTargets());
        Assert.Contains("ALAS", item.EmulatorSelectionHint);
        Assert.Equal(item.EmulatorSelectionHint, item.RunTasksTooltip);
        Assert.Equal(item.EmulatorSelectionHint, item.TargetSequenceText);
        Assert.False(desktop.NeedsEmulatorSelection);
        var pending = new List<ScriptItemViewModel> { item, desktop };
        await ParallelQueue.RunAsync<ScriptItemViewModel>(QueueEnvironment.All, () => pending,
            s => ParallelQueue.RequiredEnvironments(s.ResolveExecutionTargets()), s =>
            {
                Assert.Same(desktop, s);
                Assert.True(pending.Remove(s));
                return Task.CompletedTask;
            }, () => true, _ => throw new InvalidOperationException(), CancellationToken.None);
        Assert.Same(item, Assert.Single(pending));

        changed.Clear();
        item.EmulatorTargetOptions[1].IsSelected = true;
        Assert.Contains(nameof(item.NeedsEmulatorSelection), changed);
        Assert.False(item.NeedsEmulatorSelection);
        item.SyncEmulatorInstances([first]);
        Assert.True(item.NeedsEmulatorSelection);
        Assert.Empty(item.ResolveExecutionTargets());
        item.SyncEmulatorInstances([first, second]);
        Assert.False(item.NeedsEmulatorSelection);
        Assert.Equal(second, Assert.Single(item.ResolveExecutionTargets()).EmulatorInstance);
        item.EmulatorTargetOptions[0].IsSelected = true;
        Assert.Equal(2, item.ResolveExecutionTargets().Count);
    }

    [Fact]
    public void PartialScanOrDeviceChangedWhileWaitingCannotCompleteAQueueAttempt()
    {
        _manifest.SupportsEmulator = true;
        var first = new EmulatorInstanceInfo("mumu", EmulatorType.MuMu, "MuMu", "", "0", "A",
            EmulatorInstanceStatus.Offline, "127.0.0.1:16384");
        var second = first with { Index = "1", Name = "B" };
        var item = new ScriptItemViewModel(_manifest, new InstalledScriptState
        {
            SelectedEmulatorInstanceKeys = [first.InstanceKey, second.InstanceKey]
        }, _paths);
        var reserved = item.SelectedEmulatorInstanceKeys.ToArray();
        item.SyncEmulatorInstances([first]);
        Assert.False(item.HasCompleteEmulatorSelection(item.ResolveExecutionTargets(), null));
        item.SyncEmulatorInstances([first, second]);
        Assert.True(item.HasCompleteEmulatorSelection(item.ResolveExecutionTargets(), reserved));
        item.EmulatorTargetOptions[0].IsSelected = false;
        Assert.False(item.HasCompleteEmulatorSelection(item.ResolveExecutionTargets(), reserved));
        Assert.True(item.HasCompleteEmulatorSelection(item.ResolveExecutionTargets(), null));
    }

    [Fact]
    public void Alas_LegacyDesktopSettingDoesNotAddAnExtraRunOrFallbackWhenMissing()
    {
        _manifest.AppAdapter = ScriptAppAdapter.Alas;
        _manifest.SupportsEmulator = true;
        _manifest.SupportsDesktop = false;
        var saved = new InstalledScriptState { DesktopTargetEnabled = true, QueueTask = "" };
        var item = new ScriptItemViewModel(_manifest, saved, _paths);
        Assert.False(item.HasRunTarget);
        Assert.True(item.CanStart);
        var first = new EmulatorInstanceInfo("mumu", EmulatorType.MuMu, "MuMu", "", "0", "A",
            EmulatorInstanceStatus.Offline, "127.0.0.1:16384");
        var other = first with { Index = "3", Name = "B", AdbAddress = "127.0.0.1:16480" };
        item.SyncEmulatorInstances([first, other]);
        item.EmulatorTargetOptions[1].IsSelected = true;
        Assert.Equal(other, Assert.Single(item.ResolveExecutionTargets()).EmulatorInstance);
        saved.SelectedEmulatorInstanceKeys = item.SelectedEmulatorInstanceKeys.ToList();
        var reloaded = new ScriptItemViewModel(_manifest, saved, _paths);
        reloaded.SyncEmulatorInstances([first]);
        Assert.False(reloaded.HasRunTarget);
        reloaded.SyncEmulatorInstances([first, other]);
        Assert.Equal(other, Assert.Single(reloaded.ResolveExecutionTargets()).EmulatorInstance);
        reloaded.EmulatorTargetOptions[0].IsSelected = true;
        Assert.Equal(new[] { first, other }, reloaded.ResolveExecutionTargets().Select(t => t.EmulatorInstance));
        Assert.True(reloaded.IsInQueue);
        foreach (var option in reloaded.EmulatorTargetOptions) option.IsSelected = false;
        Assert.Empty(reloaded.SelectedEmulatorInstanceKeys);
        Assert.False(reloaded.HasRunTarget);
    }

    [Fact]
    public void EmulatorTargetIsIndependentOfOpeningTheAppAndQueueMembership()
    {
        _manifest.SupportsEmulator = true;
        _manifest.DesktopTargetEnabledByDefault = false;
        var item = new ScriptItemViewModel(_manifest, null, _paths);
        Assert.True(item.CanStart);
        Assert.False(item.HasRunTarget);
        var emu = new EmulatorInstanceInfo("mumu", EmulatorType.MuMu, "MuMu", "", "2", "Test",
            EmulatorInstanceStatus.Offline, "");
        item.SyncEmulatorInstances([emu]);
        item.EmulatorTargetOptions.Single().IsSelected = true;
        Assert.True(item.HasRunTarget);
        Assert.Equal(emu, Assert.Single(item.ResolveExecutionTargets()).EmulatorInstance);
        Assert.Contains("MuMu #2", item.RunTasksTooltip);
        Assert.False(item.IsInQueue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedProjectCanBeRetriedWithoutReselectingIt(bool removeSuccessful)
    {
        var state = new AppState();
        Assert.False(state.Scheduling.RemoveSuccessfulQueueEntries);
        state.Scheduling.RemoveSuccessfulQueueEntries = removeSuccessful;
        var list = CreateList(state);
        var item = new ScriptItemViewModel(_manifest, new InstalledScriptState { QueueTask = "" }, _paths);
        list.Scripts.Add(item);
        var attempts = 0;
        list.Queue.RunQueueHandler = async () =>
        {
            Assert.True(item.IsInQueue);
            var success = ++attempts == 2;
            item.QueueStatus = success ? QueueItemStatus.Succeeded : QueueItemStatus.Failed;
            var ok = new RunHistoryItem { ScriptId = item.Id, Status = RunHistoryItemStatus.Succeeded };
            var failed = new RunHistoryItem { ScriptId = item.Id, Status = RunHistoryItemStatus.Failed };
            await list.ClearFinishedQueueEntriesAsync(success ? [ok] : [ok, failed]);
        };
        await list.Queue.StartQueueCommand.ExecuteAsync(null);
        Assert.True(item.IsInQueue);
        Assert.True(list.Queue.CanStartQueue);
        await list.Queue.StartQueueCommand.ExecuteAsync(null);
        Assert.Equal(2, attempts);
        Assert.Equal(!removeSuccessful, item.IsInQueue);
        Assert.Equal(!removeSuccessful, list.Queue.CanStartQueue);
    }

    [Fact]
    public async Task FinishedEntriesLeaveQueueAndCanRejoinOnSameDay()
    {
        var state = new AppState();
        state.Scheduling.RemoveSuccessfulQueueEntries = true;
        var list = CreateList(state);
        var item = new ScriptItemViewModel(_manifest, new InstalledScriptState { QueueTask = "" }, _paths);
        list.Scripts.Add(item);
        var result = new RunHistoryItem { ScriptId = item.Id, Status = RunHistoryItemStatus.Cancelled };
        await list.ClearFinishedQueueEntriesAsync([result]);
        Assert.True(item.IsInQueue);
        result.Status = RunHistoryItemStatus.Succeeded;
        item.QueueStatus = QueueItemStatus.Succeeded;
        await list.ClearFinishedQueueEntriesAsync([result]);
        Assert.False(item.IsInQueue);
        var saved = new StateStoreService(_paths).Load().Scripts[item.Id];
        Assert.Null(saved.QueueTask);
        Assert.Equal(item.RunTaskStateValue, saved.RunTask);
        item.IsQueueEnabled = true;
        Assert.True(item.IsInQueue);
        Assert.False(item.IsQueueCompleted);
        await list.ClearFinishedQueueEntriesAsync([new RunHistoryItem { ScriptId = "unrelated", Status = RunHistoryItemStatus.Succeeded }]);
        Assert.True(item.IsInQueue);
    }

    [Fact]
    public void ManualHistoryDoesNotCompleteOrReopenAQueueEntry()
    {
        var list = CreateList(new AppState());
        var item = new ScriptItemViewModel(_manifest, new InstalledScriptState { QueueTask = "" }, _paths);
        list.Scripts.Add(item);
        var success = new RunHistoryItem { ScriptId = item.Id, Status = RunHistoryItemStatus.Succeeded };
        var failure = new RunHistoryItem { ScriptId = item.Id, Status = RunHistoryItemStatus.Failed };
        list.ApplyDailyRunStatus(new Dictionary<string, RunHistoryItem> { [item.Id] = success },
            new Dictionary<string, RunHistoryItem>());
        Assert.False(item.IsQueueCompleted);
        list.ApplyDailyRunStatus(new Dictionary<string, RunHistoryItem> { [item.Id] = failure },
            new Dictionary<string, RunHistoryItem> { [item.Id] = success });
        Assert.True(item.IsQueueCompleted);
        Assert.Equal(ScriptRunState.Error, item.RunState);
    }

    [Fact]
    public void OpenUiFollowsDropdownSessionModeAndToggleRunSettingsWorks()
    {
        var item = new ScriptItemViewModel(_manifest, null, _paths);
        Assert.Equal(ExecutionSessionMode.MainDesktop, item.OpenUiSessionMode);
        Assert.Contains(item.OpenUiSessionModeText, item.RunAloneTooltip);

        item.SelectedSessionModeOption = item.AvailableSessionModes.Last();
        Assert.Equal(ExecutionSessionMode.ChildSession, item.OpenUiSessionMode);
        Assert.Contains(item.OpenUiSessionModeText, item.RunAloneTooltip);

        Assert.False(item.ShowRunSettings);
        item.ToggleRunSettingsCommand.Execute(null);
        Assert.True(item.ShowRunSettings);
        item.ToggleRunSettingsCommand.Execute(null);
        Assert.False(item.ShowRunSettings);
    }

    [Fact]
    public void OpenUiFallsBackToMainDesktopWhenDesktopTargetIsDisabled()
    {
        _manifest.SupportsEmulator = true;
        _manifest.DesktopTargetEnabledByDefault = false;
        var item = new ScriptItemViewModel(_manifest, null, _paths);
        Assert.Equal(ExecutionSessionMode.MainDesktop, item.OpenUiSessionMode);

        item.IsChildSessionSelected = true;
        Assert.Equal(ExecutionSessionMode.ChildSession, item.OpenUiSessionMode);

        item.IsChildSessionSelected = false;
        Assert.Equal(ExecutionSessionMode.MainDesktop, item.OpenUiSessionMode);
    }
}

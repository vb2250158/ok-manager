using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ScriptManager.App.Services;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Core.Services.Notifications;
using ScriptManager.Core.Services.RunAdapters;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

/// <summary>
/// Run the actual application queue with an in-memory desktop runner. Avoid normal application startup:
/// it restores Windows logon settings, probes devices and registers timers even before a queue starts.
/// </summary>
public sealed class ApplicationQueueTests : IAsyncLifetime
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ok-app-queue-");
    private readonly MainViewModel _app = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
    private readonly Runner _runner = new();
    private readonly LogHubService _logs;
    private readonly ChildSessionPipeHost _pipe;
    private readonly RdpChildSessionHost _rdp = new();
    private readonly RunHistoryStoreService _history;
    private readonly List<string> _events = [];

    public ApplicationQueueTests()
    {
        var paths = new AppPaths(_root.FullName);
        var state = new AppState();
        state.Scheduling.KeepAwakeWhileRunning = false;
        var store = new StateStoreService(paths);
        var power = new PowerCountdownViewModel();
        var queue = new QueueViewModel(power);
        _history = new(paths);
        _logs = new(paths);
        _logs.EntryLogged += e => { if (e.Source == "schedule") _events.Add(e.Message); };

        Set(nameof(_app.Paths), paths);
        Set(nameof(_app.AppState), state);
        Set(nameof(_app.StateStore), store);
        Set(nameof(_app.PowerCountdownVm), power);
        Set(nameof(_app.QueueVm), queue);
        Set(nameof(_app.ScriptsVm), new ScriptsViewModel(paths, new ManifestService(paths), store, state, queue));
        Set(nameof(_app.ReportsVm), new ReportsViewModel(paths, _history, () => state.DailyResetHour));
        Set("_runHistoryStore", _history);
        Set("_history", Array.Empty<RunHistoryEntry>());
        Set("_pendingQueueHistory", new List<RunHistoryEntry>());
        Set("_initializeTask", Task.CompletedTask);
        Set("_historyReady", Task.CompletedTask);
        Set("_logHub", _logs);
        Set("_scheduleHandoff", new ScheduledQueueHandoff(_ => Task.CompletedTask));
        Set("_notificationService", new NotificationService(new NotificationSender(), () => state.Notification, _logs));
        Set("_runAdapters", new ScriptRunAdapterRegistry());
        Set("_coordinator", new ScriptExecutionCoordinator([_runner], _logs));
        // Desktop only. The controller constructor would try to recover real child sessions.
        _pipe = new(_logs);
        Set("_pipeHost", _pipe);
        var child = RuntimeHelpers.GetUninitializedObject(typeof(ChildSessionController));
        typeof(ChildSessionController).GetField("_pipeHost", Private)!.SetValue(child, _pipe);
        typeof(ChildSessionController).GetField("_rdpHost", Private)!.SetValue(child, _rdp);
        Set("_childController", child);
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync()
    {
        await _history.IndexReady.WaitAsync(TimeSpan.FromSeconds(10));
        _rdp.Dispose();
        _pipe.Dispose();
        _logs.Dispose();
        _root.Delete(true);
    }

    private void Set(string name, object value) =>
        typeof(MainViewModel).GetField(name.StartsWith('_') ? name : $"<{name}>k__BackingField", Private)!.SetValue(_app, value);

    private Task Run(string name, params object?[] args) =>
        (Task)typeof(MainViewModel).GetMethod(name, Private)!.Invoke(_app, args)!;

    private ScriptItemViewModel Add(string id, int hour = 5)
    {
        var manifest = new ScriptManifest { Id = id, Name = id, Executable = "fixture.exe" };
        Directory.CreateDirectory(_app.Paths.ResolveInstallDirectory(manifest));
        File.WriteAllText(_app.Paths.ResolveExecutablePath(manifest), "");
        _app.AppState.AddedProjectIds.Add(id);
        var saved = _app.AppState.Scripts[id] = new()
        {
            ScriptId = id, RunTask = "", QueueTask = "", PreferredSessionMode = ExecutionSessionMode.MainDesktop
        };
        var profiles = Directory.CreateDirectory(Path.Combine(_root.FullName, "custom", "claim-profiles"));
        File.WriteAllText(Path.Combine(profiles.FullName, id + ".json"), JsonSerializer.Serialize(new
        {
            ScriptId = id, ResetHour = hour, DailyTasks = new[] { "" },
            Bindings = new[] { new { TargetKey = "desktop:MainDesktop", Enabled = true, AccountKey = Guid.NewGuid().ToString("N") } }
        }));
        var card = new ScriptItemViewModel(manifest, saved, _app.Paths);
        _app.ScriptsVm.Scripts.Add(card);
        return card;
    }

    private static QueueRunOptions Projects(string ids, params string[] filters)
    {
        Assert.True(QueueRunOptions.TryParse(["--run-projects", ids, .. filters], out var options));
        return options!;
    }

    [Fact]
    public async Task ForwardedListIsNotAQueueAndRequiresARealClaim()
    {
        var card = Add("ok-ap");
        Add("ok-spa");
        await Run("RunQueueFromCommandAsync", Projects(card.Id));
        var manifest = Assert.Single(_runner.Runs);
        Assert.True(manifest.RequiresOfficialClient);
        Assert.NotNull(manifest.AssistantStarted);
        var entry = Assert.Single(_history.Load());
        Assert.False(entry.IsQueueRun);
        Assert.Null(_app.AppState.LastCompletedQueueLogicalDate);
        Assert.True(card.IsInQueue);
        var row = Assert.Single(entry.Items);
        Assert.Equal(1, row.RunCount);
        Assert.Equal(_runner.ReportId, row.ReportId);
        Assert.Equal(5, row.ResetHour);
        Assert.Equal(manifest.DispatchScope!.AccountKey, row.AccountKey);
        Assert.False(row.Completed);
        Assert.False(row.ScreenshotMatched);
        Assert.NotEmpty(row.ClaimReason!);
    }

    [Fact]
    public async Task DatedForwardingKeepsBothFailureAndRealStartOutOfOrdinaryQueueProgress()
    {
        var hour = (DateTime.Now.Hour + 12) % 24;
        var day = DailyResetSchedule.GetLogicalDate(DateTimeOffset.Now, hour);
        var card = Add("ok-ap", hour);
        Add("ok-spa", hour); // Manually confirmed and excluded.
        Task Dispatch(DateOnly requested)
        {
            var wire = SingleInstanceGuard.ActivationCommand(Projects(card.Id, "--game-day",
                requested.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
            return Run("RunQueueFromCommandAsync", SingleInstanceGuard.ReadQueueRequest(wire));
        }

        await Dispatch(day.AddDays(-1));
        Assert.Empty(_runner.Runs);
        var stale = Assert.Single(Assert.Single(_history.Load()).Items);
        Assert.Equal(RunHistoryItemStatus.Failed, stale.Status);
        Assert.Null(stale.RunCount);
        Assert.Null(stale.AssistantStartedAt);
        Assert.Null(stale.Completed);
        Assert.Null(stale.ScreenshotMatched);
        Assert.Null(stale.AttemptId);
        Assert.Null(stale.ReportId);
        await Dispatch(day);
        var run = Assert.Single(_runner.Runs);
        Assert.Equal(card.Id, run.Id);
        Assert.NotNull(run.RequestedDay);
        Assert.Equal(day, run.DispatchScope!.GameDay);
        Assert.Null(card.Manifest.RequestedDay);
        var rows = _history.Load();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, entry => Assert.False(entry.IsQueueRun));
        Assert.Equal(1, Assert.Single(rows.SelectMany(e => e.Items), i => i.AssistantStartedAt.HasValue).RunCount);
        Assert.Null(_app.AppState.LastCompletedQueueLogicalDate);
    }

    [Fact]
    public async Task MissingDuplicateAndChangedSelectionsDoNotAbortTheNextProject()
    {
        _app.AppState.AddedProjectIds.Add("okww");
        _app.ScriptsVm.Scripts.Add(Add("ok-spa"));
        Add("ok-nte");
        _app.AppState.Scripts["ok-nte"].QueueTask = "Changed";
        Add("ok-ap");
        await Run("RunQueueFromCommandAsync", Projects("okww,ok-spa,ok-nte,ok-ap"));
        Assert.Equal("ok-ap", Assert.Single(_runner.Runs).Id);
        var entry = Assert.Single(_history.Load());
        Assert.Equal(RunHistoryOutcome.PartialFailed, entry.Outcome);
        Assert.Equal(["okww", "ok-spa", "ok-nte", "ok-ap"], entry.Items.Select(item => item.ScriptId));
        Assert.All(entry.Items.Take(3), item => Assert.Equal(RunHistoryItemStatus.Failed, item.Status));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteReplayRecordsClaimAndSkipsOnlyWhileEvidenceSurvives(bool explicitHour)
    {
        var hour = (DateTime.Now.Hour + 12) % 24;
        var profile = explicitHour ? (hour + 1) % 24 : hour;
        var card = Add("ok-ap", profile);
        if (explicitHour)
        {
            card.DailyResetIndex = hour + 1;
            _app.AppState.Scripts[card.Id].DailyResetHour = card.DailyResetHour;
        }
        var folder = Path.Combine(_root.FullName, "custom", "claim-profiles");
        DailyClaimVerifierTests.SaveFrame(Path.Combine(folder, "before.png"), "pending");
        DailyClaimVerifierTests.SaveFrame(Path.Combine(folder, "after.png"), "claimed");
        static object Region(int x, string file = "after.png") => new { File = file, X = x, Y = 16, Width = 32, Height = 32 };
        File.WriteAllText(Path.Combine(folder, card.Id + ".json"), JsonSerializer.Serialize(new
        {
            ScriptId = card.Id, ResetHour = profile, DailyTasks = new[] { "" },
            Bindings = new[] { new
            {
                TargetKey = "desktop:MainDesktop", Enabled = true, AccountKey = Guid.NewGuid().ToString("N"),
                Identity = new[] { Region(0) }
            } },
            Panel = new[] { Region(40) },
            Claimed = new[] { Region(80), Region(120) },
            Pending = new[] { Region(80, "before.png"), Region(120, "before.png") }
        }));
        foreach (var file in Directory.GetFiles(folder))
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
        _runner.Monitor = manifest => new RunMonitor(
            new ScriptManifest { Id = manifest.Id, Name = manifest.Name, GameWindow = new() { Process = "Game.exe" } },
            ExecutionSessionMode.MainDesktop, "fixture", RunMonitor.NewReportDirectory(_app.Paths, manifest.Id, DateTimeOffset.Now),
            new RunMonitorOptions(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2), KeepAllFrames: true), _logs);

        await Run("RunQueueFromCommandAsync", Projects(card.Id));
        var row = Assert.Single(Assert.Single(_history.Load()).Items);
        Assert.Equal(hour, row.ResetHour);
        Assert.Equal(card.DailyResetHour, Assert.Single(_runner.Runs).ProjectResetHour);
        Assert.True(row.Completed, row.ClaimReason);
        Assert.True(row.ScreenshotMatched);
        Assert.Equal(1, _runner.CloseRequests);
        var directory = Path.GetDirectoryName(row.ReportPath!)!;
        Assert.True(File.Exists(Path.Combine(directory, "frames", row.PostClaimFile!)));
        Set("_history", _history.Load());
        var options = Projects(card.Id, "--skip-if-done");
        await Run("RunQueueAsync", false, null, null, null, options, null);
        Assert.Single(_runner.Runs);

        // A cached positive flag is insufficient after the replay was damaged.
        File.WriteAllText(Path.Combine(directory, "replay.html"), "invalid");
        _runner.Monitor = null;
        await Run("RunQueueAsync", false, null, null, null, options, null);
        Assert.Equal(2, _runner.Runs.Count);
        Assert.Equal(1, _runner.CloseRequests);
    }

    [Fact]
    public async Task ExplicitFiltersUseReceiptsAndUnfilteredRerunsRemainPossible()
    {
        var card = Add("ok-ap");
        async Task Dispatch(params string[] filters)
        {
            Set("_history", _history.Load());
            await Run("RunQueueAsync", false, null, null, null, Projects(card.Id, filters), null);
        }
        await Dispatch();
        await Dispatch("--skip-if-ran", "1");
        Assert.Single(_runner.Runs);
        await Dispatch("--skip-if-done"); // No replay, no verified claim.
        await Dispatch();
        Assert.Equal(3, _runner.Runs.Count);
        Assert.Equal([1, 2, 3], _history.Load().SelectMany(entry => entry.Items).Select(i => i.RunCount).Order());
    }

    [Fact]
    public async Task StepBoundaryAdmitsLaterSlotAndRecordsBothDispatches()
    {
        var ww = Add("okww");
        Add("ok-ap");
        var nte = Add("ok-nte");
        var four = DateTime.Today.AddHours(4);
        var five = four.AddHours(1);
        ConfigureSlot(ww, "04:00");
        var first = Assert.Single(_app.AppState.Scheduling.Groups);
        first.Steps.Add(new() { Projects = { ["ok-ap"] = "" } });
        ConfigureSlot(nte, "05:00");
        var late = Assert.Single(_app.AppState.Scheduling.Groups);
        late.Steps[0].Targets[nte.Id] = PlanTarget.MainDesktop;
        _app.AppState.Scheduling.Groups.Insert(0, first);

        // Collect the actual 04:00 decision to await its queue rather than fire-and-forget.
        var dispatched = new List<PlanFlow>();
        Set("_appendPlans", (Action<IReadOnlyList<PlanFlow>, DateTime, string>)((flows, _, _) => dispatched.AddRange(flows)));
        await Run("EvaluateScheduleAtAsync", false, new DateTimeOffset(four));
        Assert.Single(dispatched);
        await RunUntilFiveAsync(dispatched, four, five);
        Assert.Equal(["okww", "ok-nte", "ok-ap"], _runner.Runs.Select(m => m.Id));
        var entry = Assert.Single(_history.Load());
        foreach (var slot in new[] { four, five })
        {
            var key = $"slot={ScheduledRunPlanner.FormatSlot(slot)} queue={entry.Id}";
            Assert.Contains(_events, e => e.StartsWith($"event=Accepted {key}"));
            Assert.Contains(_events, e => e.StartsWith($"event=AssistantStarted {key}"));
        }
    }

    private async Task RunUntilFiveAsync(IReadOnlyList<PlanFlow> dispatched, DateTime four, DateTime five)
    {
        // RunQueueAsync installs the production append handler. The clock is the only input on later polls.
        var saves = new List<Task>();
        Set("_scheduleHandoff", new ScheduledQueueHandoff(stopped =>
        {
            var poll = Run("EvaluateScheduleAtAsync", stopped, new DateTimeOffset(five));
            saves.Add(poll);
            return poll;
        }));
        await Run("RunQueueAsync", true, null, dispatched, four, null, null);
        await Task.WhenAll(saves);
    }

    [Fact]
    public async Task AlreadyCompletedDefaultTargetIsNotCancelledByALaterStop()
    {
        var card = Add("ok-ap", (DateTime.Now.Hour + 12) % 24);
        var stop = Add("okww");
        var now = DateTimeOffset.Now;
        // A receipt arrives after plan selection, before dispatch acquires the project.
        PlanFlow first = new("first", [[new(card.Id, "")], [new(stop.Id, "")]], SkipCompleted: true);
        Set("_history", new RunHistoryEntry[] { new()
        {
            StartedAt = now, EndedAt = now, IsQueueRun = true,
            Items = [new() { ScriptId = card.Id, StartedAt = now, EndedAt = now, Status = RunHistoryItemStatus.Succeeded }]
        } });
        _runner.Stop = () => Run("StopQueueAsync");
        await Run("RunQueueAsync", true, null, new[] { first }, DateTime.Today.AddHours(4), null, null);
        Assert.Equal(stop.Id, Assert.Single(_runner.Runs).Id);
        Assert.Equal(stop.Id, Assert.Single(Assert.Single(_history.Load()).Items).ScriptId);
        Assert.NotEqual(QueueItemStatus.Cancelled, card.QueueStatus);
    }

    [Theory]
    [InlineData(PlanTarget.MainDesktop)]
    [InlineData(null)]
    public async Task EarlierSuccessDoesNotHideAStoppedDefaultTargetInALaterSlot(string? firstTarget)
    {
        var card = Add("ok-ap");
        var stop = Add("ok-nte");
        var four = DateTime.Today.AddHours(4);
        var five = four.AddHours(1);
        PlanFlow first = new("first", [[new(card.Id, "", firstTarget)]]) { ScheduledSlot = four };
        ConfigureSlot(stop, "05:00");
        var late = Assert.Single(_app.AppState.Scheduling.Groups);
        late.Steps.Add(new() { Projects = { [card.Id] = "" } });
        _runner.Stop = () => _runner.Runs[^1].Id == stop.Id ? Run("StopQueueAsync") : Task.CompletedTask;
        await RunUntilFiveAsync([first], four, five);
        Assert.Equal([card.Id, stop.Id], _runner.Runs.Select(m => m.Id));
        var rows = Assert.Single(_history.Load()).Items;
        Assert.Equal([card.Id, stop.Id, card.Id], rows.Select(row => row.ScriptId));
        Assert.Equal(RunHistoryItemStatus.Succeeded, rows[0].Status);
        Assert.Equal(RunHistoryItemStatus.Cancelled, rows[1].Status);
        Assert.Equal(RunHistoryItemStatus.Cancelled, rows[2].Status);
        Assert.Equal("desktop:MainDesktop", rows[2].TargetKey);
        Assert.Null(rows[2].AttemptId);
        Assert.Null(rows[2].RunCount);
        Assert.Null(rows[2].AssistantStartedAt);
    }

    [Fact]
    public async Task StopKeepsNextTargetOfSameProjectWithoutAnotherAttempt()
    {
        var card = Add("ok-ap");
        _runner.Stop = () => Run("StopQueueAsync");
        var other = PlanTarget.Emulator("standby");
        PlanFlow first = new("first", [[new(card.Id, "", PlanTarget.MainDesktop)], [new(card.Id, "weekly", other)]]);
        await Run("RunQueueAsync", true, null, new[] { first }, DateTime.Today.AddHours(4), null, null);
        Assert.Single(_runner.Runs);
        var entry = Assert.Single(_history.Load());
        Assert.Equal(2, entry.Items.Count);
        var unstarted = entry.Items[1];
        Assert.Equal(RunHistoryItemStatus.Cancelled, unstarted.Status);
        Assert.Equal(card.TargetSummaryFor(other), unstarted.TargetName);
        Assert.Equal(other, unstarted.TargetKey);
        Assert.Equal("weekly", unstarted.TaskName);
        Assert.Null(unstarted.AssistantStartedAt);
        Assert.Null(unstarted.RunCount);
        Assert.Null(unstarted.AttemptId);
    }

    [Theory]
    [InlineData(false, PlanTarget.MainDesktop)]
    [InlineData(true, PlanTarget.MainDesktop)]
    [InlineData(false, null)]
    public async Task StopSeparatesFinishedOrSkippedTargetsFromUnstartedTargets(bool skipFirst, string? lastTarget)
    {
        var card = Add("ok-ap", (DateTime.Now.Hour + 12) % 24);
        var stop = Add("okww");
        if (skipFirst)
        {
            var now = DateTimeOffset.Now;
            Set("_history", new RunHistoryEntry[] { new()
            {
                StartedAt = now, EndedAt = now, IsQueueRun = true,
                Items = [new() { ScriptId = card.Id, StartedAt = now, EndedAt = now, Status = RunHistoryItemStatus.Succeeded }]
            } });
        }
        _runner.Stop = () => _runner.Runs[^1].Id == stop.Id ? Run("StopQueueAsync") : Task.CompletedTask;
        var other = PlanTarget.Emulator("standby");
        PlanFlow first = new("first", [
            [new(card.Id, "", PlanTarget.MainDesktop)], [new(stop.Id, "")],
            [new(card.Id, "weekly", other)], [new(card.Id, "daily", lastTarget)]
        ], SkipCompleted: skipFirst);
        await Run("RunQueueAsync", true, null, new[] { first }, DateTime.Today.AddHours(4), null, null);
        Assert.Equal(skipFirst ? 1 : 2, _runner.Runs.Count);
        var entry = Assert.Single(_history.Load());
        var rows = entry.Items.Where(r => r.ScriptId == card.Id).ToArray();
        Assert.Equal(skipFirst ? 2 : 3, rows.Length);
        if (!skipFirst) Assert.Equal(RunHistoryItemStatus.Succeeded, rows[0].Status);
        Assert.Equal(["weekly", "daily"], rows.TakeLast(2).Select(row => row.TaskName));
        Assert.Equal([other, "desktop:MainDesktop"], rows.TakeLast(2).Select(row => row.TargetKey));
        Assert.All(rows.TakeLast(2), row =>
        {
            Assert.Equal(RunHistoryItemStatus.Cancelled, row.Status);
            Assert.Null(row.AttemptId);
            Assert.Null(row.AssistantStartedAt);
            Assert.Null(row.RunCount);
        });
    }

    [Fact]
    public async Task ScheduledStopRecordsRequestAndObservationAndDoesNotCompleteTheDay()
    {
        Add("okww");
        Add("ok-ap");
        _runner.Stop = () => Run("StopQueueAsync");
        PlanFlow first = new("first", [[new("okww", "")], [new("ok-ap", "")]]);
        await Run("RunQueueAsync", true, null, new[] { first }, DateTime.Today.AddHours(4), null, null);
        Assert.Single(_runner.Runs);
        var entry = Assert.Single(_history.Load());
        Assert.Equal(RunHistoryOutcome.Cancelled, entry.Outcome);
        Assert.Contains($"event=StopRequested queue={entry.Id}", _events);
        Assert.Contains($"event=CancelObserved queue={entry.Id}", _events);
        Assert.Null(_app.AppState.LastCompletedQueueLogicalDate);
    }

    [Fact]
    public async Task FailedPreflightWithZeroExitNeverShowsSuccess()
    {
        var card = Add("ok-ap");
        _runner.FailPreflight = true;
        PlanFlow flow = new("first", [[new(card.Id, "")]]);
        await Run("RunQueueAsync", true, null, new[] { flow }, DateTime.Today.AddHours(4), null, null);
        var row = Assert.Single(Assert.Single(_history.Load()).Items);
        Assert.Equal(RunHistoryItemStatus.Failed, row.Status);
        Assert.Null(row.RunCount);
        Assert.True(card.IsCardError);
        Assert.False(card.IsQueueCompleted);
    }

    [Fact]
    public async Task UpdateCheckLeavesTheMinuteOpenUntilTheProjectCanRun()
    {
        var card = Add("ok-nte");
        var four = DateTime.Today.AddHours(4);
        var at = ConfigureSlot(card, "04:00");
        var dispatched = new List<PlanFlow>();
        card.RunState = ScriptRunState.CheckingUpdate;
        await Run("EvaluateScheduleAtAsync", false, new DateTimeOffset(four));
        Assert.Null(at.LastFiredSlot);
        Assert.Empty(_events);
        card.RunState = ScriptRunState.Idle;
        Set("_appendPlans", (Action<IReadOnlyList<PlanFlow>, DateTime, string>)((flows, _, _) => dispatched.AddRange(flows)));
        await Run("EvaluateScheduleAtAsync", false, new DateTimeOffset(four.AddSeconds(15)));
        Assert.Equal(ScheduledRunPlanner.FormatSlot(four), at.LastFiredSlot);
        Assert.Equal(card.Id, Assert.Single(Assert.Single(dispatched).Projects).Id);
        Assert.Contains(_events, e => e.StartsWith("event=Requested "));
    }

    [Theory]
    [InlineData(4, null, false)]
    [InlineData(5, null, true)]
    [InlineData(4, 4, true)]
    [InlineData(5, 0, false)]
    public async Task HistoryUsesEachProjectsResetHour(int hour, int? projectHour, bool due)
    {
        var card = Add("ok-nte", 5);
        _app.AppState.DailyResetHour = 4;
        _app.AppState.Scripts[card.Id].DailyResetHour = projectHour;
        var slot = DateTime.Today.AddHours(hour);
        ConfigureSlot(card, $"0{hour}:00", skipCompleted: true);
        var earlier = new DateTimeOffset(DateTime.Today.AddHours(3));
        Set("_history", new RunHistoryEntry[]
        {
            new()
            {
                StartedAt = earlier, EndedAt = earlier, IsQueueRun = true,
                Items = [new() { ScriptId = card.Id, StartedAt = earlier, EndedAt = earlier, Status = RunHistoryItemStatus.Succeeded }]
            }
        });
        var dispatched = new List<PlanFlow>();
        Set("_appendPlans", (Action<IReadOnlyList<PlanFlow>, DateTime, string>)((flows, _, _) => dispatched.AddRange(flows)));
        await Run("EvaluateScheduleAtAsync", false, new DateTimeOffset(slot));
        Assert.Equal(due, dispatched.Count == 1);
        Assert.Contains(_events, e => e.StartsWith(due ? "event=Requested " : "event=SucceededToday "));
    }

    [Fact]
    public async Task EmptyScheduleLeavesProjectsAloneAtBothResets()
    {
        Add("ok-nte");
        Add("okww", 4);
        var state = _app.AppState;
        state.QueueAutoRunMode = QueueAutoRunMode.Scheduled;
        state.Scheduling.AdvancedMode = true;
        state.Scheduling.Groups = [];
        var before = JsonSerializer.Serialize(state);
        foreach (var hour in new[] { 4, 5 })
            await Run("EvaluateScheduleAtAsync", false, new DateTimeOffset(DateTime.Today.AddHours(hour)));
        Assert.Empty(_runner.Runs);
        Assert.Empty(_history.Load());
        Assert.DoesNotContain(_events, line => line.StartsWith("event=Requested "));
        Assert.Equal(before, JsonSerializer.Serialize(state));
    }

    private ScheduledRunTime ConfigureSlot(ScriptItemViewModel card, string time, bool skipCompleted = false)
    {
        _app.AppState.QueueAutoRunMode = QueueAutoRunMode.Scheduled;
        _app.AppState.Scheduling.AdvancedMode = true;
        var at = new ScheduledRunTime { Time = time };
        _app.AppState.Scheduling.Groups = [new ScheduleGroup
        {
            Mode = PlanMode.Sequence, SkipCompleted = skipCompleted, Times = [at],
            Steps = [new() { Projects = { [card.Id] = "" } }]
        }];
        typeof(ReportsViewModel).GetProperty("HasHistorySnapshot", Private)!.SetValue(_app.ReportsVm, true);
        return at;
    }

    private sealed class Runner : IScriptSessionRunner
    {
        public List<ScriptManifest> Runs { get; } = [];
        public Guid ReportId { get; private set; }
        public Func<Task>? Stop { get; set; }
        public bool FailPreflight { get; set; }
        public Func<ScriptManifest, RunMonitor>? Monitor { get; set; }
        public int CloseRequests { get; private set; }
        public ExecutionSessionMode SessionMode => ExecutionSessionMode.MainDesktop;
        public bool IsRunning(string scriptId) => false;
        public Task StopAsync(string scriptId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public async Task<ScriptRunResult> RunAsync(ScriptManifest manifest, string? argumentsOverride = null,
            CancellationToken cancellationToken = default, RunCapture? capture = null)
        {
            Runs.Add(manifest);
            if (FailPreflight) return new(manifest.Id, 0, false) { PreflightFailed = true };
            using var monitor = Monitor?.Invoke(manifest);
            var at = DateTimeOffset.Now;
            manifest.AssistantStarted?.Invoke(at);
            if (Stop is not null) await Stop();
            var result = new ScriptRunResult(manifest.Id, 0, cancellationToken.IsCancellationRequested)
            {
                AssistantStartedAt = at, ReportId = ReportId = monitor?.ReportId ?? Guid.NewGuid(),
                RequestClose = _ => { CloseRequests++; return Task.FromResult("closed"); }
            };
            if (monitor is null) return result;
            var frames = Directory.CreateDirectory(monitor.Capture.FramesDirectory);
            for (var i = 1; i <= 2; i++)
            {
                var file = $"{i:D5}-{RunFrameKinds.Game}.jpg";
                DailyClaimVerifierTests.SaveFrame(Path.Combine(frames.FullName, file), i == 1 ? "pending" : "claimed");
                monitor.AddFrame(new RunFrame(i, DateTimeOffset.Now, RunFrameKinds.Game, file, 160, 90, -1, null));
            }
            return result with { ReportPath = monitor.Finish(result) };
        }
    }
}

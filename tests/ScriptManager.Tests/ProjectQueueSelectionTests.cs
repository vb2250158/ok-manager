using System.Diagnostics;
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

    private void Bind(string id, string task, int enabled = 1, int? resetHour = null)
    {
        var profiles = Directory.CreateDirectory(Path.Combine(_root.FullName, "custom", "claim-profiles"));
        File.WriteAllText(Path.Combine(profiles.FullName, id + ".json"), JsonSerializer.Serialize(new
        {
            ScriptId = id, DailyTasks = new[] { task }, ResetHour = resetHour,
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

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(new DateTime(2027, 1, 1, 23, 55, 0, DateTimeKind.Local));
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    [Theory]
    [InlineData(10, "okww,ok-nte")]
    [InlineData(244, "okww,ok-nte")]
    [InlineData(245, "ok-nte")]
    [InlineData(304, "ok-nte")]
    [InlineData(305, "")]
    [InlineData(1685, "")]
    [InlineData(-1450, "")]
    public async Task ExpiredStepsDoNotCancelTheNextGames(int minutesWaiting, string expected)
    {
        var clock = new Clock();
        _state.DailyResetHour = 4;
        var cards = new[] { Card("okww"), Card("ok-nte"), Card("ok-ap") };
        Bind("ok-nte", "", resetHour: 5);
        var before = JsonSerializer.Serialize(_state);
        // ok-ap was claimed outside the manager and intentionally omitted.
        Assert.True(QueueRunOptions.TryParse(["--run-projects", "okww,ok-nte", "--game-day", "2027-01-01"], out var request));
        var selection = new ProjectQueueSelection(request!, cards, _state, _paths, clock);
        var started = new List<string>();
        var failed = new List<string>();
        clock.Now = clock.Now.AddMinutes(minutesWaiting);
        await new PlanDispatcher(projectFailed: (p, ex) =>
        {
            Assert.Contains("2027-01-01", ex.Message);
            failed.Add(p.Id);
        }).RunAsync([selection.Flow], _ => [], p =>
        {
            selection.Validate(selection.RequireCard(p.Id));
            started.Add(p.Id);
            return Task.CompletedTask;
        }, CancellationToken.None, _ => ExecutionSessionMode.MainDesktop);
        Assert.Equal(expected, string.Join(",", started));
        Assert.Equal(2, started.Count + failed.Count);
        Assert.Equal(before, JsonSerializer.Serialize(_state));
        Assert.Null(Select("okww", cards).Validate(cards[0]));
    }

    [Theory]
    [InlineData("ok-nte", 5)]
    [InlineData("ok-nte", 0)]
    [InlineData("OK-NTE", 5)]
    public void NteHelperKeepsTheExplicitDayAcrossProcessCreation(string id, int resetHour)
    {
        var card = Card(id);
        _state.Scripts[card.Id].DailyResetHour = resetHour;
        var clock = new Clock();
        var reset = new DateTimeOffset(new DateTime(2027, 1, 2, resetHour, 0, 0, DateTimeKind.Local));
        clock.Now = reset.AddTicks(-1);
        Assert.True(QueueRunOptions.TryParse(["--run-projects", card.Id, "--game-day", "2027-01-01"], out var args));
        var selection = new ProjectQueueSelection(args!, [card], _state, _paths, clock);
        var day = Assert.IsType<ProjectGameDay>(selection.Validate(card));
        var original = new ScriptManifest { Id = card.Id };
        var manifest = original.ForGameDay(day);
        var launcher = new OfficialLauncherProfile("NTELauncher.exe", "HTGame.exe");
        var helper = new ProcessStartInfo();
        const string dateKey = "OK_MANAGER_REQUESTED_DAY", hourKey = "OK_MANAGER_RESET_HOUR";
        helper.Environment[dateKey] = "2027-01-02";
        helper.Environment[hourKey] = "05";

        MainDesktopScriptRunner.BindRequestedDay(manifest, launcher, helper);
        day.Check();
        clock.Now = reset;
        Assert.Equal("2027-01-01", helper.Environment[dateKey]);
        Assert.Equal(resetHour == 5 ? "5" : "0", helper.Environment[hourKey]);
        Assert.Throws<InvalidOperationException>(() => day.Check());

        MainDesktopScriptRunner.BindRequestedDay(original, launcher, helper);
        Assert.False(helper.Environment.ContainsKey(dateKey));
        Assert.False(helper.Environment.ContainsKey(hourKey));
    }

    [Fact]
    public void RequestedDayLeavesUnboundAndOtherHelpersAlone()
    {
        var day = new ProjectGameDay(new DateOnly(2027, 1, 1), 5, new Clock());
        var helper = new ProcessStartInfo();
        helper.Environment["OK_MANAGER_RESET_HOUR"] = "unrelated";
        helper.Environment.Remove("OK_MANAGER_REQUESTED_DAY");
        MainDesktopScriptRunner.BindRequestedDay(new ScriptManifest { Id = "ok-nte" }.ForGameDay(day),
            null, helper);
        MainDesktopScriptRunner.BindRequestedDay(new ScriptManifest { Id = "okww" }.ForGameDay(day),
            new OfficialLauncherProfile("launcher.exe", "client.exe"), helper);
        Assert.Equal("unrelated", helper.Environment["OK_MANAGER_RESET_HOUR"]);
        Assert.False(helper.Environment.ContainsKey("OK_MANAGER_REQUESTED_DAY"));
    }

    [Fact]
    public void ChangedResetAndFutureDayCannotTurnIntoALaterDispatch()
    {
        var clock = new Clock();
        var card = Card("okww");
        ProjectQueueSelection Dated(string date)
        {
            Assert.True(QueueRunOptions.TryParse(["--game-day", date, "--run-projects", "okww"], out var args));
            return new(args!, [card], _state, _paths, clock);
        }
        var current = Dated("2027-01-01");
        var future = Dated("2027-01-02");
        current.Validate(card);
        _state.DailyResetHour = 3;
        Assert.Throws<InvalidOperationException>(() => current.Validate(card));
        _state.DailyResetHour = 5;
        clock.Now = clock.Now.AddDays(1);
        Assert.Throws<InvalidOperationException>(() => future.Validate(card));
    }

    [Fact]
    public void ExplicitMidnightOverridesTheClaimProfileForDatedRunsAndAttemptScopes()
    {
        _state.DailyResetHour = 4;
        var card = Card("ok-nte");
        Bind(card.Id, "", resetHour: 5);
        var clock = new Clock();
        clock.Now = clock.Now.AddMinutes(245); // 04:00 on January 2
        var saved = _state.Scripts[card.Id];
        DailyAttemptScope Scope() =>
            DailyAttemptPolicy.Resolve(_paths, card.Id, "", "desktop:MainDesktop", null, _state, clock.Now);
        Assert.Equal(5, Scope().ResetHour);
        Assert.Equal(new DateOnly(2027, 1, 1), Scope().GameDay);
        Assert.Contains("05:00", card.DailyResetOptions[0]);
        saved.DailyResetHour = 0;
        Assert.Equal(0, Scope().ResetHour);
        Assert.Equal(new DateOnly(2027, 1, 2), Scope().GameDay);
        Assert.True(QueueRunOptions.TryParse(["--run-projects", card.Id, "--game-day", "2027-01-02"], out var options));
        var selection = new ProjectQueueSelection(options!, [card], _state, _paths, clock);
        Assert.NotNull(selection.Validate(card));
        saved.DailyResetHour = null;
        Assert.Throws<InvalidOperationException>(() => selection.Validate(card));
        Assert.Equal(5, Scope().ResetHour);
        Bind(card.Id, "");
        Assert.Equal(4, Scope().ResetHour);
    }

    [Theory]
    [InlineData(3, 59, 4, 0, null, true)]
    [InlineData(3, 59, 4, 59, null, true)]
    [InlineData(4, 59, 5, 0, null, false)]
    [InlineData(3, 59, 4, 0, 4, false)]
    [InlineData(4, 59, 5, 0, 0, true)]
    public void ProgressAndCleanupAgreeWithPlanDay(int startHour, int minute, int nowHour, int nowMinute,
        int? projectHour, bool active)
    {
        _state.DailyResetHour = 4;
        var card = Card("ok-nte");
        Bind(card.Id, "", resetHour: 5);
        _state.Scripts[card.Id].DailyResetHour = projectHour;
        int Reset(string id) => DailyClaimVerifier.ResolveResetHour(_paths, id, _state);
        var start = new DateTimeOffset(new DateTime(2027, 1, 2, startHour, minute, 0, DateTimeKind.Local));
        var now = new DateTimeOffset(new DateTime(2027, 1, 2, nowHour, nowMinute, 0, DateTimeKind.Local));
        var row = new RunHistoryItem { ScriptId = card.Id, StartedAt = start, EndedAt = start,
            Status = RunHistoryItemStatus.Succeeded };
        RunHistoryEntry[] history = [new() { StartedAt = start, EndedAt = start, IsQueueRun = true, Items = [row] }];
        Assert.Equal(active, DailyResetSchedule.GetLatestItemPerScriptForDay(history, now, _state, Reset).ContainsKey(card.Id));
        Assert.Equal(active, DailyResetSchedule.GetQueueProgress(history, now, _state, Reset).ContainsKey(card.Id));
        Assert.Equal(active, GroupSchedulePlanner.SuccessfulProjects(history, now, _state, Reset).Contains(card.Id));
        DailyResetSchedule.PreserveQueueProgress(history, start, _state, Reset);
        DailyResetSchedule.PreserveQueueProgress([], now, _state, Reset);
        Assert.Equal(active, DailyResetSchedule.GetQueueProgress([], now, _state, Reset).ContainsKey(card.Id));
        Assert.Equal(active, GroupSchedulePlanner.SuccessfulProjects([], now, _state, Reset).Contains(card.Id));
        Assert.Equal(active, _state.ClearedQueueTasks.Any(t => t.ScriptId == card.Id));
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
    public void NeverAddedOrExplicitlyRemovedProjectStillRejectsEntireRequest()
    {
        var card = Card("okww");
        Assert.Contains("ok-ap", Assert.Throws<InvalidOperationException>(() => Select("okww,ok-ap", card)).Message);
        var removed = Card("ok-ap");
        _state.RemoveCatalogProject(removed.Id);
        Assert.Contains(removed.Id, Assert.Throws<InvalidOperationException>(() => Select("okww,ok-ap", card, removed)).Message);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(3, true)]
    [InlineData(7, false)]
    public async Task UnavailableAddedCardFailsAtItsStepWithoutDispatchingOrBorrowingAnotherCard(int index, bool ambiguous)
    {
        string[] ids = ["okww", "ok-nte", "zzz-od", "ok-spa", "ok-ap", "m7a", "ok-end-field", "custom-ok-nikke-cn"];
        var cards = ids.Select(id => Card(id, id == "m7a" ? "routine" : "")).ToList();
        var bad = cards[index];
        if (ambiguous) cards.Add(bad);
        else cards.RemoveAt(index);
        var before = JsonSerializer.Serialize(_state);
        var selection = Select(string.Join(",", ids), cards.ToArray());
        Assert.False(ProjectQueueSelection.TracksQueueProgress(false, selection));
        var projects = selection.Cards.ToDictionary(card => card.Id, StringComparer.OrdinalIgnoreCase);
        Assert.False(projects.ContainsKey(bad.Id));
        var order = new List<string>();
        var started = new List<string>();
        var failed = new List<string>();
        await new PlanDispatcher(projectFailed: (p, ex) =>
        {
            Assert.IsType<InvalidOperationException>(ex);
            Assert.Contains(bad.Id, ex.Message);
            Assert.DoesNotContain(_root.FullName, ex.Message);
            order.Add(p.Id);
            failed.Add(p.Id);
        }).RunAsync([selection.Flow], p => projects[p.Id].SelectedEmulatorInstanceKeys, p =>
        {
            selection.Validate(projects[p.Id]);
            order.Add(p.Id);
            started.Add(p.Id);
            return Task.CompletedTask;
        }, CancellationToken.None, p => projects[p.Id].SelectedSessionMode,
        p => { selection.RequireCard(p.Id); return null; });
        Assert.Equal(ids, order);
        Assert.Equal(ids.Where(id => id != bad.Id), started);
        Assert.Equal([bad.Id], failed);
        Assert.Equal(before, JsonSerializer.Serialize(_state));
    }

    [Fact]
    public async Task UnrelatedConflictDoesNotBlockSelectionAndStopAfterFailureStopsLaterSteps()
    {
        var first = Card("okww");
        var other = Card("ok-spa");
        var last = Card("ok-nte");
        _state.AddedProjectIds.Add("ok-ap");
        var selection = Select("okww,ok-ap,ok-nte", first, last, other, other);
        Assert.Equal(2, selection.Cards.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase).Count);
        using var stop = new CancellationTokenSource();
        var output = new List<string>();
        await new PlanDispatcher(projectFailed: (p, _) => { output.Add("failed-" + p.Id); stop.Cancel(); })
            .RunAsync([selection.Flow], _ => [], p =>
            {
                output.Add(p.Id);
                return Task.CompletedTask;
            }, stop.Token, checkout: p => { selection.RequireCard(p.Id); return null; });
        Assert.Equal(["okww", "failed-ok-ap"], output);
    }

    [Fact]
    public void ACardLoadedLateCannotReplaceAnUnavailableStepOrResolveAnAmbiguousOne()
    {
        var card = Card("ok-ap");
        var cards = new List<ScriptItemViewModel>();
        Assert.True(QueueRunOptions.TryParse(["--run-projects", card.Id], out var request));
        var missing = new ProjectQueueSelection(request!, cards, _state, _paths);
        cards.Add(card);
        cards.Add(card);
        var multiple = new ProjectQueueSelection(request!, cards, _state, _paths);
        cards.RemoveAt(0);
        var first = Assert.Throws<InvalidOperationException>(() => missing.RequireCard(card.Id));
        var second = Assert.Throws<InvalidOperationException>(() => multiple.RequireCard(card.Id));
        Assert.NotEqual(first.Message, second.Message);
        Assert.Throws<InvalidOperationException>(() => missing.Validate(card));
        Assert.Throws<InvalidOperationException>(() => multiple.Validate(card));
        var current = new ProjectQueueSelection(request!, cards, _state, _paths);
        current.Validate(card);
        cards.Add(card);
        Assert.Throws<InvalidOperationException>(() => current.Validate(card));
        cards.RemoveAt(0);
        _state.AddedProjectIds.Clear();
        Assert.Throws<InvalidOperationException>(() => current.Validate(card));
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
        Assert.True(DailyResetSchedule.GetLatestItemPerScriptForDay([entry], now, _state).ContainsKey(selected.Id));
        Assert.Empty(DailyResetSchedule.GetQueueProgress([entry], now, _state));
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

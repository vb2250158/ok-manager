using System.Text.Json;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class DailyAttemptPolicyTests
{
    private static readonly DateTimeOffset Now = new(new DateTime(2026, 3, 18, 4, 45, 0, DateTimeKind.Local));
    private static readonly ExecutionTarget Target = ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop);
    private static readonly DailyAttemptScope Scope = new("okww", "Daily", QueueAttempt.KeyFor(Target),
        Guid.NewGuid().ToString("N"), DailyResetSchedule.GetLogicalDate(Now, 4), 4);
    private static DailyClaimResult Confirm(RunHistoryItem _) => new(true, true, "verified", "claimed.jpg");

    private static RunHistoryItem Row(DateTimeOffset? start = null)
    {
        var time = start ?? Now.AddMinutes(-10);
        return new QueueAttempt(time, 1).Record(Target, new RunHistoryItem
        {
            ScriptId = Scope.ScriptId, TaskName = Scope.TaskName, AccountKey = Scope.AccountKey,
            StartedAt = time, EndedAt = time.AddMinutes(1), GameDay = Scope.GameDay, ResetHour = Scope.ResetHour,
            Status = RunHistoryItemStatus.Succeeded, ExitCode = 0, RunCount = 1,
            ReportId = Guid.NewGuid(), ReportPath = "report.html"
        });
    }

    private sealed class FilterClock(DateTimeOffset at) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = at;
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    [Theory]
    [InlineData("during-second", "AB", "AB")]
    [InlineData("during-first", "AB", "AB")]
    [InlineData("rebind-first", "A", "A")]
    [InlineData("split-day", "A", "A")]
    [InlineData("both-new", "", "")]
    [InlineData("both-old", "AB", "AB")]
    [InlineData("invalid-first", "A", "A")]
    [InlineData("unclaimed-first", "A", "")]
    public async Task ExplicitFiltersUseOneFinalScopeCheckInTargetOrder(string scenario, string done, string ran)
    {
        var reset = Now.AddMinutes(15); // 05:00 local
        var other = ExecutionTarget.Emulator(new EmulatorInstanceInfo("mumu", EmulatorType.MuMu,
            "MuMu", "", "1", "B", EmulatorInstanceStatus.Offline, ""));
        ExecutionTarget[] targets = [Target, other];
        var start = reset.AddMinutes(-5);
        var attempt = new QueueAttempt(start, targets.Length);
        var roles = new[] { "first", "second" };
        DailyAttemptScope Resolve(ExecutionTarget target, DateTimeOffset at) =>
            new(Scope.ScriptId, Scope.TaskName, QueueAttempt.KeyFor(target), roles[target == Target ? 0 : 1],
                DailyResetSchedule.GetLogicalDate(at, 5), 5);

        var history = new List<RunHistoryItem>();
        foreach (var target in targets)
        {
            var old = scenario is "during-second" or "during-first" or "both-old" ||
                target == Target && scenario == "split-day";
            var started = reset.AddMinutes(old ? -2 : 1);
            var item = attempt.Record(target, new RunHistoryItem
            {
                ScriptId = Scope.ScriptId, TaskName = Scope.TaskName,
                StartedAt = start, EndedAt = started.AddSeconds(10), Status = RunHistoryItemStatus.Succeeded,
                ExitCode = 0, ReportId = Guid.NewGuid(), ReportPath = "report.html"
            });
            var result = new ScriptRunResult(Scope.ScriptId, 0, false)
            {
                AssistantStartedAt = target == Target && scenario == "invalid-first" ? start.AddSeconds(-1) : started
            };
            DailyAttemptPolicy.RecordReceipt(item, Resolve(target, start), result, history, []);
            history.Add(item);
        }

        foreach (var reverse in new[] { false, true })
        foreach (var options in new[] { new QueueRunOptions(SkipIfDone: true), new(1), new() })
        {
            var clock = new FilterClock(reset.AddSeconds(scenario is "during-second" or "during-first" ? -1 : 120));
            roles[0] = "first";
            var checks = 0;
            var verified = new List<RunHistoryItem>();
            var selected = await DailyAttemptPolicy.FilterTargetsAsync(targets, Resolve, (scope, now) =>
            {
                var skip = DailyAttemptPolicy.ShouldSkip(options, scope, reverse ? history.AsEnumerable().Reverse() : history,
                    [], now, item =>
                    {
                        verified.Add(item);
                        return item == history[0] && scenario == "unclaimed-first" ? new(false, false, "pending") : Confirm(item);
                    });
                checks++;
                if (checks == 2 && scenario == "rebind-first") roles[0] = "replacement";
                if ((checks == 2 && scenario == "during-second") || (checks == 1 && scenario == "during-first"))
                    clock.Now = reset.AddSeconds(1);
                return Task.FromResult(skip);
            }, clock);

            var expected = !options.Filtered ? "AB" : options.SkipIfDone ? done : ran;
            Assert.Equal(targets.Where(t => expected.Contains(t == Target ? 'A' : 'B')), selected.Remaining);
            Assert.Equal(targets.Where(t => !expected.Contains(t == Target ? 'A' : 'B')), selected.Skipped);
            Assert.Equal(2, checks);
            Assert.Equal(verified.Count, verified.Distinct().Count());
        }
    }

    [Fact]
    public void DispatchCountIsIndependentOfExitCodeAndDeduplicatesPendingAndSavedRows()
    {
        var first = Row();
        first.Status = RunHistoryItemStatus.Failed;
        first.ExitCode = -1;
        var second = Row(Now.AddMinutes(-5));
        DailyAttemptPolicy.RecordDispatch(second, Scope, [first, first], []);
        Assert.Equal(2, second.RunCount);
        Assert.Equal(2, DailyAttemptPolicy.Count(Scope, [first, second, second], [], Now));
        Assert.True(DailyAttemptPolicy.ShouldSkip(new(2), Scope, [first, second], [], Now, _ => throw new Exception()));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(3), Scope, [first, second], [], Now, Confirm));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true), Scope, [first], [], Now, Confirm));
    }

    [Fact]
    public void DefaultLaunchAndUnknownIdentityNeverSkipEvenAfterAttempts()
    {
        var row = Row();
        Assert.False(DailyAttemptPolicy.ShouldSkip(null, Scope, [row], [], Now, Confirm));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(), Scope, [row], [], Now, Confirm));
        var unknown = Scope with { AccountKey = null };
        DailyAttemptPolicy.RecordDispatch(row, unknown, [], []);
        Assert.Equal(1, DailyAttemptPolicy.Count(unknown, [row], [], Now));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(1, true), unknown, [row], [], Now, Confirm));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(1, true), Scope, [row], [], Now, Confirm));
    }

    [Fact]
    public void NeverTransfersCountsAcrossDifferentAccountsTasksTargetsOrDays()
    {
        var row = Row();
        DailyAttemptScope[] other =
        [
            Scope with { AccountKey = Guid.NewGuid().ToString("N") },
            Scope with { TargetKey = "desktop:ChildSession" },
            Scope with { ScriptId = "ok-nte" }, Scope with { TaskName = "GardenTask" },
            Scope with { GameDay = Scope.GameDay.AddDays(1) }, Scope with { ResetHour = 5 }
        ];
        foreach (var scope in other)
        {
            Assert.Equal(0, DailyAttemptPolicy.Count(scope, [row], [], Now));
            Assert.False(DailyAttemptPolicy.ShouldSkip(new(1, true), scope, [row], [], Now, Confirm));
        }
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(1, true), Scope, [row], [], Now.AddDays(1), Confirm));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(1, true), Scope, [row], [], Now.AddMinutes(-20), Confirm));
    }

    [Fact]
    public void UpdateAcrossResetUsesRealHelperReceiptForCountsAndScheduleWithoutMovingReportStart()
    {
        var reset = Now.AddMinutes(-45);
        var preflight = reset.AddSeconds(-10);
        var helperStart = reset.AddSeconds(20);
        var requested = Scope with { GameDay = Scope.GameDay.AddDays(-1) };
        var row = Row(preflight);
        row.RunCount = null;
        var result = new ScriptRunResult(Scope.ScriptId, 0, false) { AssistantStartedAt = helperStart };
        var actual = DailyAttemptPolicy.RecordReceipt(row, requested, result, [], []);
        Assert.Equal(Scope, actual);
        Assert.Equal(preflight, row.StartedAt);
        Assert.Equal(preflight, row.AttemptStartedAt);
        Assert.Equal(helperStart, row.AssistantStartedAt);
        Assert.Equal(1, row.RunCount);
        Assert.Equal(1, DailyAttemptPolicy.Count(Scope, [row], [], Now));
        Assert.Equal(0, DailyAttemptPolicy.Count(requested, [row], [], Now));
        Assert.Equal(helperStart, Assert.Single(QueueAttempt.Results([row])).StartedAt);
        var history = new RunHistoryEntry { IsQueueRun = true, StartedAt = preflight, Items = [row] };
        Assert.Contains(Scope.ScriptId, GroupSchedulePlanner.SuccessfulProjects([history], Scope.GameDay, 4));
        Assert.DoesNotContain(Scope.ScriptId, GroupSchedulePlanner.SuccessfulProjects([history], requested.GameDay, 4));
        Assert.True(DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true), Scope, [row], [], Now, Confirm));
    }

    [Theory]
    [InlineData(false, false, false, "dispatch-not-requested")]
    [InlineData(false, false, true, null)]
    [InlineData(false, true, false, null)]
    [InlineData(true, true, false, "dispatch-unverified")]
    [InlineData(true, false, false, "dispatch-unverified")]
    public void FailedHandoffDoesNotCountOrImplyAnAssistantStart(bool handedOff, bool preflight,
        bool cancelled, string? expected)
    {
        var row = new QueueAttempt(Now, 1).Record(Target, new RunHistoryItem
        {
            ScriptId = Scope.ScriptId, TaskName = Scope.TaskName, StartedAt = Now, EndedAt = Now,
            Status = cancelled ? RunHistoryItemStatus.Cancelled : RunHistoryItemStatus.Failed, ExitCode = -1
        });
        var result = new ScriptRunResult(row.ScriptId, -1, cancelled) { PreflightFailed = preflight };
        Assert.Null(DailyAttemptPolicy.RecordReceipt(row, handedOff ? Scope : null, result, [], []));
        Assert.Equal(expected, row.ClaimReason);
        Assert.Null(row.AssistantStartedAt);
        Assert.Null(row.RunCount);
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(1, true), Scope, [row], [], Now, Confirm));
    }

    [Theory]
    [InlineData("local", true)]
    [InlineData("child", false)]
    [InlineData("emulator", false)]
    [InlineData("cancelled", false)]
    [InlineData("timeout", false)]
    [InlineData("different-script", false)]
    [InlineData("different-task", false)]
    [InlineData("different-target", false)]
    [InlineData("wrong-report", false)]
    [InlineData("start-receipt", false)]
    [InlineData("preflight-only", false)]
    [InlineData("missing-attempt", false)]
    public void OnlyMatchingMainDesktopFailuresCanProveTheStartWasNeverAttempted(string scenario, bool proven)
    {
        var row = new QueueAttempt(Now, 1).Record(Target, new RunHistoryItem
        {
            ScriptId = Scope.ScriptId, TaskName = Scope.TaskName, StartedAt = Now, EndedAt = Now,
            Status = RunHistoryItemStatus.Failed, ExitCode = -1
        });
        var result = new ScriptRunResult(Scope.ScriptId, -1, false) { PreflightFailed = true, DesktopStartNotAttempted = true };
        if (scenario == "child") row.TargetKey = "desktop:ChildSession";
        if (scenario == "emulator") row.TargetKey = "emulator:sample";
        var scope = Scope with { TargetKey = row.TargetKey! };
        switch (scenario)
        {
            case "cancelled": result = result with { WasCancelled = true }; break;
            case "timeout": result = result with { TimedOut = true }; break;
            case "different-script": result = result with { ScriptId = "other" }; break;
            case "different-task": scope = scope with { TaskName = "other" }; break;
            case "different-target": scope = scope with { TargetKey = "desktop:ChildSession" }; break;
            case "wrong-report": result = result with { ReportId = Guid.NewGuid() }; break;
            case "start-receipt": result = result with { AssistantStartedAt = Now }; break;
            case "preflight-only": result = result with { DesktopStartNotAttempted = false }; break;
            case "missing-attempt": row.AttemptId = null; break;
        }
        Assert.Null(DailyAttemptPolicy.RecordReceipt(row, scope, result, [], []));
        Assert.Equal(proven ? "desktop-start-not-attempted" : "dispatch-unverified", row.ClaimReason);
        Assert.Null(row.RunCount);
        Assert.Null(row.GameDay);
        Assert.Null(row.Completed);
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(1, true), scope, [row], [], Now, Confirm));
    }

    [Fact]
    public void MissingRejectedAndOutOfRangeReceiptsCannotCreateAttempts()
    {
        var noReceipt = new ScriptRunResult(Scope.ScriptId, 0, false);
        ScriptRunResult[] invalid =
        [
            noReceipt,
            noReceipt with { AssistantStartedAt = Now.AddMinutes(-10), PreflightFailed = true },
            noReceipt with { AssistantStartedAt = Now.AddMinutes(-11) },
            noReceipt with { AssistantStartedAt = Now.AddMinutes(-8) },
            noReceipt with { AssistantStartedAt = Now.AddMinutes(-10), ScriptId = "other" }
        ];
        foreach (var result in invalid)
        {
            var row = Row();
            row.RunCount = null;
            Assert.Null(DailyAttemptPolicy.RecordReceipt(row, Scope, result, [], []));
            Assert.Null(row.RunCount);
            Assert.Null(row.AssistantStartedAt);
            Assert.False(DailyAttemptPolicy.ShouldSkip(new(1, true), Scope, [row], [], Now, Confirm));
        }
    }

    [Fact]
    public void ExecutionItselfCrossingResetCountsOnlyOnOriginalDayAndDoesNotCertifyAClaim()
    {
        var reset = Now.AddMinutes(-45);
        var previous = Scope with { GameDay = Scope.GameDay.AddDays(-1) };
        var row = Row(reset.AddSeconds(-10));
        var result = new ScriptRunResult(Scope.ScriptId, 0, false) { AssistantStartedAt = reset.AddSeconds(-1) };
        Assert.Equal(previous, DailyAttemptPolicy.RecordReceipt(row, previous, result, [], []));
        Assert.Equal(1, DailyAttemptPolicy.Count(previous, [row], [], Now));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(1, true), Scope, [row], [], Now, Confirm));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true), previous, [row], [], Now, Confirm));
    }

    [Fact]
    public void LegacyGuiAndPreflightRowsDoNotCount()
    {
        var gui = Row();
        gui.AttemptId = null;
        var preflight = Row();
        preflight.RunCount = null;
        var legacy = new RunHistoryItem { ScriptId = "okww", StartedAt = Now.AddMinutes(-2), EndedAt = Now };
        Assert.Equal(0, DailyAttemptPolicy.Count(Scope, [gui, preflight, legacy], [], Now));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(1, true), Scope, [gui, preflight, legacy], [], Now, Confirm));
    }

    [Fact]
    public void CompletionMustComeFromOneFreshlyVerifiedReport()
    {
        var first = Row();
        first.Completed = first.ScreenshotMatched = true;
        first.PostClaimFile = "cached.jpg";
        var second = Row();
        var options = new QueueRunOptions(SkipIfDone: true);
        Assert.False(DailyAttemptPolicy.ShouldSkip(options, Scope, [first, second], [], Now,
            i => i == first ? new(true, false, "no-image") : new(false, true, "no-replay", "claimed.jpg")));
        Assert.False(DailyAttemptPolicy.ShouldSkip(options, Scope, [first], [], Now, _ => new(true, true, "missing")));
        Assert.False(DailyAttemptPolicy.ShouldSkip(options, Scope, [first], [], Now, _ => throw new IOException()));
        Assert.True(DailyAttemptPolicy.ShouldSkip(options, Scope, [first, second], [], Now,
            i => i == first ? throw new IOException() : Confirm(i)));
        first.ReportId = null;
        second.ReportPath = null;
        Assert.False(DailyAttemptPolicy.ShouldSkip(options, Scope, [first, second], [], Now, Confirm));
    }

    [Fact]
    public void CleanupAndReopeningStatePreserveAttemptsButCannotProveClaims()
    {
        var history = new[] { new RunHistoryEntry { Items = [Row(), Row()] } };
        var state = new AppState { DailyResetHour = 5 };
        DailyResetSchedule.PreserveQueueProgress(history, Now, state);
        DailyResetSchedule.PreserveQueueProgress(history, Now, state);
        state = JsonSerializer.Deserialize<AppState>(JsonSerializer.Serialize(state))!;
        Assert.Equal(2, state.ClearedAttempts.Count);
        Assert.Equal(2, DailyAttemptPolicy.Count(Scope, history[0].Items, state.ClearedAttempts, Now));
        Assert.True(DailyAttemptPolicy.ShouldSkip(new(2), Scope, [], state.ClearedAttempts, Now, Confirm));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true), Scope, [], state.ClearedAttempts, Now, Confirm));
        DailyResetSchedule.PreserveQueueProgress([], Now.AddDays(1), state);
        Assert.Empty(state.ClearedAttempts);
    }

    [Fact]
    public async Task NativeHistoryRoundTripHandlesTheConfiguredFourAmBoundary()
    {
        var root = Directory.CreateTempSubdirectory("ok-manager-attempt-");
        try
        {
            var paths = new AppPaths(root.FullName);
            var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "custom", "claim-profiles"));
            var binding = new { Scope.TargetKey, Scope.AccountKey, Enabled = true };
            var profile = new { Scope.ScriptId, ResetHour = 4, Bindings = new[] { binding } };
            File.WriteAllText(Path.Combine(folder.FullName, "okww.json"), JsonSerializer.Serialize(profile));
            DailyAttemptScope At(DateTimeOffset when) =>
                DailyAttemptPolicy.Resolve(paths, Scope.ScriptId, Scope.TaskName, Scope.TargetKey, null, 5, when);
            var boundary = Now.AddMinutes(-45);
            Assert.Equal(Scope, At(boundary));
            var previous = At(boundary.AddSeconds(-1));
            Assert.Equal(Scope.GameDay.AddDays(-1), previous.GameDay);
            var row = Row(boundary.AddSeconds(-1));
            DailyAttemptPolicy.RecordDispatch(row, previous, [], []);
            var store = new RunHistoryStoreService(paths);
            await store.AddAsync(new() { StartedAt = row.StartedAt, EndedAt = row.EndedAt, Items = [row] }, Now);
            await store.IndexReady;
            var loaded = Assert.Single(Assert.Single(store.Load(Now)).Items);
            Assert.Equal(row.ReportId, loaded.ReportId);
            Assert.Equal(1, loaded.RunCount);
            Assert.False(DailyAttemptPolicy.ShouldSkip(new(1, true), At(Now), [loaded], [], Now, Confirm));
        }
        finally { root.Delete(recursive: true); }
    }
}

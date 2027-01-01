using System.Text.Json;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class DispatchHistoryTests : IAsyncLifetime
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ok-history-read-");
    private readonly DateTimeOffset _now = DateTimeOffset.Now;
    private readonly RunHistoryStoreService _store;

    public DispatchHistoryTests()
    {
        _store = new(new AppPaths(_root.FullName));
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync()
    {
        await _store.IndexReady.WaitAsync(TimeSpan.FromSeconds(5));
        _root.Delete(true);
    }

    private RunHistoryEntry Sample(string id)
    {
        var target = ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop);
        var item = new QueueAttempt(_now, 1).Record(target, new RunHistoryItem
        {
            ScriptId = id, TaskName = "daily", AccountKey = Guid.NewGuid().ToString("N"),
            StartedAt = _now, EndedAt = _now, AssistantStartedAt = _now,
            GameDay = DailyResetSchedule.GetLogicalDate(_now, 4), ResetHour = 4, RunCount = 1,
            Status = RunHistoryItemStatus.Succeeded, ExitCode = 0,
            ReportPath = Path.Combine(_root.FullName, "report.html"), ReportId = Guid.NewGuid()
        });
        return new() { IsQueueRun = true, StartedAt = _now, EndedAt = _now, Items = [item] };
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[")]
    [InlineData("[null]")]
    [InlineData("[{\"Items\":null}]")]
    [InlineData("[{\"Items\":[null]}]")]
    public async Task BadSnapshotNeverMeansNoRuns(string input)
    {
        var path = _store.HistoryFilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, input);
        Assert.Null(await _store.TryLoadAsync());
        Assert.Equal(input, File.ReadAllText(path));
        File.WriteAllText(path, "[]");
        Assert.Empty((await _store.TryLoadAsync())!);
    }

    [Fact]
    public async Task InvalidPathInAnActiveRowDoesNotPublishAnEmptySnapshot()
    {
        var path = _store.HistoryFilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var entry = Sample("bad");
        entry.Items[0].ReportPath = "bad\0path";
        File.WriteAllText(path, JsonSerializer.Serialize(new[] { entry }));
        Assert.Null(await _store.TryLoadAsync());
    }

    [Fact]
    public async Task CheckpointAndFinalHistoryNeverCountAsTwoDispatches()
    {
        var warm = Sample("fixture");
        Assert.True(await _store.TrySaveCheckpointAsync(warm, _now));
        var pending = Assert.Single((await _store.TryLoadAsync())!);
        Assert.True(pending.IsIncomplete);
        var row = warm.Items.Single();
        var scope = new DailyAttemptScope(row.ScriptId, row.TaskName, row.TargetKey!, row.AccountKey, row.GameDay!.Value, 4);
        Assert.Equal(1, DailyAttemptPolicy.Count(scope, pending.Items.Concat(warm.Items), [], _now));
        await _store.AddAsync(warm, _now);
        var final = Assert.Single((await _store.TryLoadAsync())!);
        Assert.False(final.IsIncomplete);
        Assert.Equal(1, DailyAttemptPolicy.Count(scope, final.Items.Concat(warm.Items), [], _now));
    }

    [Fact]
    public void SimpleQueueAndUnconditionalRunsNeverWaitForAFilteredPlan()
    {
        var clock = new DateTime(2041, 1, 1, 4, 0, 0);
        var simple = new SchedulingSettings { SimpleTime = new() { Time = "04:00" } };
        var batch = GroupSchedulePlanner.FindDue(simple, clock)!;
        var ready = batch.WithoutHistory(clock, ScheduledAvailability.Ready)!;
        Assert.Same(batch, ready);
        Assert.Equal(ScheduleDecision.Requested,
            Assert.Single(ready.Decide(ScheduledAvailability.Ready, _ => throw new Exception(), _ => true,
                hasQueuedProjects: true)).Decision);
    }

    [Fact]
    public async Task LockAndRecoveryUseTheNewReceiptRatherThanAnEmptyOrStaleSnapshot()
    {
        var path = _store.HistoryFilePath;
        Assert.Empty((await _store.TryLoadAsync())!);
        Assert.False(File.Exists(path));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var first = Sample("first");
        var next = Sample("next");
        File.WriteAllText(path, JsonSerializer.Serialize(new[] { first }));
        var old = Assert.Single((await _store.TryLoadAsync())!);
        File.WriteAllText(path, JsonSerializer.Serialize(new[] { next, first }));
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Null(await _store.TryLoadAsync());
        var current = await _store.TryLoadAsync();
        Assert.NotNull(current);
        var row = next.Items.Single();
        var scope = new DailyAttemptScope(row.ScriptId, row.TaskName, row.TargetKey!, row.AccountKey,
            row.GameDay!.Value, 4);
        bool Skip(IEnumerable<RunHistoryEntry> entries) =>
            DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true), scope, entries.SelectMany(e => e.Items), [], _now,
                _ => new(true, true, "verified", "after.jpg"));
        Assert.False(Skip([old]));
        Assert.True(Skip(current));
        Assert.Contains("next", GroupSchedulePlanner.SuccessfulProjects(current, _now, new AppState(), _ => 4));
        File.Move(path, path + ".absent");
        Assert.Null(await _store.TryLoadAsync());
        Assert.Throws<FileNotFoundException>(() => _store.ReadCleanupHistory());
        var independent = Sample("unconditional");
        await Assert.ThrowsAsync<FileNotFoundException>(() => _store.AddAsync(independent, _now));
        Assert.False(File.Exists(path));
        File.Move(path + ".absent", path);
        Assert.Equal(3, _store.ForDispatch(_store.Load(_now), _now).Count);
        var state = new AppState();
        DailyResetSchedule.PreserveQueueProgress(current, _now, state);
        await _store.CleanAsync(ReportRange.All, _now);
        var cleared = await _store.TryLoadAsync();
        Assert.NotNull(cleared);
        Assert.Empty(cleared);
        Assert.False(Skip(cleared));
        Assert.Equal(1, DailyAttemptPolicy.Count(scope, [], state.ClearedAttempts, _now));
        Assert.Contains("next", GroupSchedulePlanner.SuccessfulProjects(cleared, _now, state, _ => 4));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OnlyDependentPlansWaitAndAStopStillConsumesTheSlot(bool newYear, bool stop)
    {
        var four = new DateTime(2040, 12, 31, 4, 0, 0, DateTimeKind.Local).AddDays(newYear ? 1 : 0);
        var five = four.AddHours(1);
        static ScheduleGroup Group(string at, bool filter, params string[] ids) => new()
        {
            Mode = PlanMode.Sequence, SkipCompleted = filter, Times = [new() { Time = at }],
            Steps = ids.Select(id => new PlanTasks { Projects = { [id] = "daily" } }).ToList()
        };
        var a = Group("04:00", true, "first", "next");
        var b = Group("04:00", false, "unconditional");
        var c = Group("05:00", true, "late");
        var settings = new SchedulingSettings
        {
            AdvancedMode = true, Groups = [a, b, c], CatchUpMissed = true,
            CatchUpSince = ScheduledRunPlanner.FormatSlot(four.AddMinutes(-1))
        };
        ScheduledBatch Due(DateTime now) => GroupSchedulePlanner.FindDue(settings, now)!;
        var ordinary = Due(four).WithoutHistory(four, ScheduledAvailability.Ready)!;
        Assert.Equal("unconditional", Assert.Single(ordinary.SelectProjects(_ => false)));
        ordinary.MarkFired();
        Assert.Null(a.Times[0].LastFiredSlot);
        Assert.Null(Due(four).WithoutHistory(four, ScheduledAvailability.Ready));
        Assert.Null(Due(five).WithoutHistory(five, ScheduledAvailability.Ready));
        if (stop)
        {
            var stopping = Due(five).WithoutHistory(five, ScheduledAvailability.Busy)!;
            Assert.All(stopping.Decide(ScheduledAvailability.Busy, _ => new HashSet<string>(), _ => true),
                d => Assert.Equal(ScheduleDecision.Busy, d.Decision));
            stopping.MarkFired();
        }
        else
        {
            var recovered = Due(five.AddSeconds(15));
            var flows = recovered.Decide(ScheduledAvailability.Ready, _ => new HashSet<string> { "first" }, _ => true);
            Assert.Equal([four, five], flows.Select(d => d.Slot));
            Assert.Equal(["next", "late"], flows.SelectMany(d => d.Flows).SelectMany(f => f.Projects).Select(p => p.Id));
            recovered.MarkFired();
        }
        Assert.Null(GroupSchedulePlanner.FindDue(settings, five.AddSeconds(30)));
    }

    [Fact]
    public void WaitingForHistoryOnlyHoldsOverlappingTimelineTargets()
    {
        var four = new DateTime(2041, 1, 1, 4, 0, 0);
        static ScheduleGroup At(bool filtered, string target) => new()
        {
            Mode = PlanMode.Timeline, SkipCompleted = filtered,
            Times = [new() { Time = "04:00", Tasks = new()
            {
                Projects = { ["A"] = "daily" }, Targets = { ["A"] = target }
            } }]
        };
        var batch = new ScheduledBatch(four, [At(true, PlanTarget.MainDesktop),
            At(false, PlanTarget.MainDesktop), At(false, PlanTarget.ChildSession)]);
        var ready = batch.WithoutHistory(four, ScheduledAvailability.Ready);
        Assert.NotNull(ready);
        var flow = Assert.Single(ready.BuildFlows(_ => false, _ => true));
        Assert.Equal(PlanTarget.ChildSession, Assert.Single(flow.Projects).Target);
    }

    [Fact]
    public void SharedTimelineTasksRemainOneAttemptEvenWhenTheirProcessFails()
    {
        var four = new DateTime(2041, 1, 1, 4, 0, 0);
        var five = four.AddHours(1);
        static ScheduleGroup At(string at, bool filtered, string option, params string[] ids) => new()
        {
            Mode = PlanMode.Timeline, SkipCompleted = filtered,
            Times = [new() { Time = at, Tasks = new() { Projects = ids.ToDictionary(id => id, _ => (string?)option) } }]
        };
        var settings = new SchedulingSettings
        {
            AdvancedMode = true, CatchUpMissed = true, CatchUpSince = ScheduledRunPlanner.FormatSlot(four.AddMinutes(-1)),
            Groups = [
                At("04:00", false, "daily", "C", "D"), At("04:00", false, "daily", "A", "C"),
                At("04:00", false, "weekly", "A"), At("05:00", false, "daily", "A"),
                At("04:00", true, "daily", "A", "B"), At("04:00", false, "daily", "free")
            ]
        };
        static string[] Dispatch(ScheduledBatch batch)
        {
            var tasks = batch.BuildFlows(_ => false, _ => true).SelectMany(flow => flow.Projects)
                .Select(p => p.Id + "/" + p.Option).ToArray();
            batch.MarkFired();
            return tasks;
        }
        var broken = GroupSchedulePlanner.FindDue(settings, five)!.WithoutHistory(five, ScheduledAvailability.Ready)!;
        Assert.Equal(["A/weekly", "A/daily", "free/daily"], Dispatch(broken));
        var restored = GroupSchedulePlanner.FindDue(settings, five.AddSeconds(15))!;
        Assert.Equal(four, restored.Slot);
        Assert.Equal(["C/daily", "D/daily", "A/daily", "B/daily"], Dispatch(restored));
        Assert.Null(GroupSchedulePlanner.FindDue(settings, five.AddSeconds(30)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedWriteIsVisibleOnlyToDispatchUntilCommittedOrCleaned(bool cleanup)
    {
        var path = _store.HistoryFilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "[]");
        var late = Sample("late");
        var row = late.Items.Single();
        var scope = new DailyAttemptScope(row.ScriptId, row.TaskName, row.TargetKey!, row.AccountKey,
            row.GameDay!.Value, 4);
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(await _store.TrySaveCheckpointAsync(late, _now));
            await Assert.ThrowsAnyAsync<IOException>(() => _store.AddAsync(late, _now));
        }
        var durable = _store.Load(_now);
        Assert.Empty(durable);
        var available = _store.ForDispatch(durable, _now);
        var final = Assert.Single(available);
        Assert.False(final.IsIncomplete);
        Assert.Equal(row.AttemptId, Assert.Single(final.Items).AttemptId);
        Assert.Contains("late", GroupSchedulePlanner.SuccessfulProjects(available, _now, new AppState(), _ => 4));
        Assert.True(DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true), scope, final.Items, [], _now,
            _ => new(true, true, "verified", "after.jpg")));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true), scope, final.Items, [], _now,
            _ => new(false, false, "no-evidence")));
        var old = Sample("old");
        old.Id = late.Id;
        old.IsIncomplete = true;
        Assert.Same(final, Assert.Single(_store.ForDispatch([old], _now)));
        var state = new AppState();
        if (cleanup)
        {
            DailyResetSchedule.PreserveQueueProgress(available, _now, state);
            await _store.CleanAsync(ReportRange.All, _now);
            Assert.Equal(1, DailyAttemptPolicy.Count(scope, [], state.ClearedAttempts, _now));
            Assert.Contains("late", GroupSchedulePlanner.SuccessfulProjects([], _now, state, _ => 4));
        }
        else
        {
            await _store.AddAsync(late, _now);
            var read = _store.ForDispatch(_store.Load(_now), _now);
            Assert.Single(read);
            Assert.Equal(1, DailyAttemptPolicy.Count(scope, read.SelectMany(e => e.Items), [], _now));
        }
        Assert.Empty(_store.ForDispatch([], _now));
    }
}

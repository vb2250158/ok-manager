using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class RunCheckpointTests : IAsyncLifetime
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ok-manager-checkpoints-");
    private readonly DateTimeOffset _now = new(new DateTime(2026, 3, 18, 19, 0, 0, DateTimeKind.Local));
    private readonly AppPaths _paths;
    private readonly RunHistoryStoreService _store;
    private readonly RunHistoryEntry _live;
    private readonly DailyAttemptScope _scope;

    public RunCheckpointTests()
    {
        _paths = new AppPaths(_root.FullName);
        _store = new(_paths);
        _live = new() { IsQueueRun = true, StartedAt = _now.AddHours(-1) };
        _scope = new("okww", "Daily", "desktop:MainDesktop", Guid.NewGuid().ToString("N"),
            DailyResetSchedule.GetLogicalDate(_now, 4), 4);
    }

    private void Append(bool success = true)
    {
        var start = _live.StartedAt.AddMinutes(_live.Items.Count);
        var item = new QueueAttempt(start, 1).Record(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop), new()
        {
            ScriptId = _scope.ScriptId, TaskName = _scope.TaskName, StartedAt = start, EndedAt = start.AddSeconds(15),
            Status = success ? RunHistoryItemStatus.Succeeded : RunHistoryItemStatus.Failed,
            ExitCode = success ? 0 : 1, ReportId = Guid.NewGuid()
        });
        DailyAttemptPolicy.RecordDispatch(item, _scope, _live.Items, []);
        _live.Items.Add(item);
    }

    [Fact]
    public async Task ReopenDuringTheNextTargetShowsOnlyFinishedRowsWithoutAQueueOutcome()
    {
        Append();
        var saving = _store.TrySaveCheckpointAsync(_live, _now);
        Append(success: false); // Mutating the live list must not change the in-flight snapshot.
        Assert.True(await saving);
        var restored = Assert.Single(new RunHistoryStoreService(_paths).Load(_now));
        Assert.Equal(_live.Id, restored.Id);
        Assert.True(restored.IsIncomplete);
        var item = Assert.Single(restored.Items);
        Assert.Equal(_live.Items[0].ReportId, item.ReportId);
        Assert.Equal(1, item.RunCount);
        Assert.True(DailyAttemptPolicy.ShouldSkip(new(1), _scope, restored.Items, [], _now, _ => throw new Exception()));
        Assert.False(DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true), _scope, restored.Items, [], _now,
            _ => new(false, false, "no-proof")));
        var badge = new RunHistoryEntryViewModel(restored);
        Assert.False(badge.IsSucceeded || badge.IsFailed || badge.IsCancelled);
        Assert.False(string.IsNullOrWhiteSpace(badge.OutcomeBadgeText));
    }

    [Fact]
    public async Task OutOfOrderWritesCannotShrinkProgressOrReplaceTheFinalRun()
    {
        var saves = new List<Task<bool>>();
        for (var i = 0; i < 8; i++)
        {
            Append();
            saves.Add(_store.TrySaveCheckpointAsync(_live, _now));
        }
        await Task.WhenAll(saves);
        var stale = new RunHistoryEntry { Id = _live.Id, StartedAt = _live.StartedAt, Items = [_live.Items[0]] };
        Assert.True(await _store.TrySaveCheckpointAsync(stale, _now));
        var progress = Assert.Single(_store.Load(_now));
        Assert.Equal(8, progress.Items.Count);
        Assert.Equal(8, DailyAttemptPolicy.Count(_scope, progress.Items.Concat(_live.Items), [], _now));
        _live.EndedAt = _now;
        _live.Outcome = RunHistoryOutcome.Succeeded;
        await _store.AddAsync(_live, _now);
        Assert.True(await _store.TrySaveCheckpointAsync(_live, _now));
        var final = Assert.Single(new RunHistoryStoreService(_paths).Load(_now));
        Assert.Equal(_live.Id, final.Id);
        Assert.False(final.IsIncomplete);
        Assert.Equal(8, final.Items.Count);
        Assert.True(new RunHistoryEntryViewModel(final).IsSucceeded);
    }

    [Fact]
    public async Task FailedWritePreservesExistingHistoryAndNextTargetRetriesAllRows()
    {
        Append();
        Assert.True(await _store.TrySaveCheckpointAsync(_live, _now));
        var valid = File.ReadAllText(_store.HistoryFilePath);
        File.WriteAllText(_store.HistoryFilePath, "[");
        Append(success: false);
        Assert.False(await _store.TrySaveCheckpointAsync(_live, _now));
        Assert.Equal("[", File.ReadAllText(_store.HistoryFilePath));
        File.WriteAllText(_store.HistoryFilePath, valid);
        Append();
        Assert.True(await _store.TrySaveCheckpointAsync(_live, _now));
        var latest = Assert.Single(_store.Load(_now));
        Assert.Equal(3, latest.Items.Count);
        Assert.Equal(RunHistoryItemStatus.Failed, latest.Items[1].Status);
        Assert.Equal(3, latest.Items[2].RunCount);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _store.IndexReady;
        Assert.Empty(_root.EnumerateFiles(".index-*.tmp", SearchOption.AllDirectories));
        _root.Delete(recursive: true);
    }
}

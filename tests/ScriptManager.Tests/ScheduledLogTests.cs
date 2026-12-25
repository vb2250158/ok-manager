using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class ScheduledLogTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ok-slots-");
    private static readonly DateTime Four = new(2026, 1, 12, 4, 0, 0);
    private static readonly DateTime Five = Four.AddHours(1);
    public void Dispose() => _root.Delete(true);

    [Fact]
    public async Task OnlyCurrentReceiptsJoinTheirOriginalQueueAndSlotEvenAfterAnotherBatchArrives()
    {
        var paths = new AppPaths(_root.FullName);
        using var logs = new LogHubService(paths);
        var history = new RunHistoryStoreService(paths);
        var entry = new RunHistoryEntry { IsQueueRun = true };
        var run = new LogHubService.ScheduledRun(logs, Guid.Parse(entry.Id));
        var start = DateTimeOffset.Now.AddMinutes(-1);
        var manifest = new ScriptManifest { Id = "private-project" };
        var scope = new DailyAttemptScope(manifest.Id, "private-task", "private-device", "private-account", new(2026, 1, 12), 4);
        var attempt = new QueueAttempt(start, 1);
        run.Accepted(Four);
        using (var first = history.BeginTarget(manifest.Id, "private-name", start))
        {
            var copy = first.Observe(manifest, scope, at => run.AssistantStarted(Four, attempt.Id, 1, at));
            run.Accepted(Five);
            copy.AssistantStarted!(start.AddSeconds(-1));
            copy.AssistantStarted!(DateTimeOffset.Now.AddDays(1));
            var receipt = start.AddSeconds(1);
            Parallel.For(0, 10, _ => copy.AssistantStarted!(receipt));
            first.Verifying();
            first.Dispose();
            copy.AssistantStarted!(start.AddSeconds(2));
        }
        using (var second = history.BeginTarget(manifest.Id, "private-name", start))
        {
            var late = second.Observe(manifest, scope, at => run.AssistantStarted(Five, Guid.NewGuid(), 1, at));
            second.Dispose();
            late.AssistantStarted!(start.AddSeconds(3));
        }
        using (var manual = history.BeginTarget(manifest.Id, "private-name", start))
            manual.Observe(manifest, scope).AssistantStarted!(start.AddSeconds(4));

        await history.IndexReady;
        var row = attempt.Record(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop), new RunHistoryItem());
        var lines = File.ReadAllLines(logs.GetLogFilePath("system"));
        Assert.Equal(3, lines.Length);
        Assert.All(lines, line => Assert.Contains($"queue={entry.Id}", line));
        Assert.Contains("event=Accepted slot=2026-01-12T04:00", lines[0]);
        Assert.Contains("event=Accepted slot=2026-01-12T05:00", lines[1]);
        Assert.EndsWith($"event=AssistantStarted slot=2026-01-12T04:00 queue={entry.Id} " +
            $"attempt={row.AttemptId:N} target=1 started={start.AddSeconds(1):O}", lines[2]);
        Assert.DoesNotContain(lines, line => line.Contains("private-"));
        Assert.Empty(history.ReadCleanupHistory());
    }

    [Fact]
    public void DecisionsAreSingleSystemEntriesAndCancellationDoesNotImplyTheStopButton()
    {
        using var logs = new LogHubService(new(_root.FullName));
        var decisions = Enum.GetValues<ScheduleDecision>();
        foreach (var decision in decisions) logs.LogScheduleDecision(Five, decision);
        var first = Guid.NewGuid();
        var next = Guid.NewGuid();
        new LogHubService.ScheduledRun(logs, first).StopRequested();
        new LogHubService.ScheduledRun(logs, next).CancelObserved();
        var lines = File.ReadAllLines(logs.GetLogFilePath("system"));
        Assert.Equal(decisions.Length + 2, lines.Length);
        foreach (var decision in decisions)
        {
            var text = Assert.Single(lines, line => line.Contains($"[schedule] event={decision} "));
            Assert.Contains("slot=2026-01-12T05:00", text);
            Assert.Equal(2, text.Split("2026-01-12T05:00").Length);
        }
        Assert.EndsWith($"event=StopRequested queue={first:N}", lines[^2]);
        Assert.EndsWith($"event=CancelObserved queue={next:N}", lines[^1]);
    }

    [Fact]
    public void LockedLogAndFailingObserversCannotBlockAQueueOrFabricateEvents()
    {
        using var logs = new LogHubService(new(_root.FullName));
        var run = new LogHubService.ScheduledRun(logs, Guid.NewGuid());
        var path = logs.GetLogFilePath("system");
        logs.EntryLogged += _ => throw new IOException("private-reason");
        using (File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            logs.LogScheduleDecision(Four, ScheduleDecision.Requested);
            run.Accepted(Four);
            run.AssistantStarted(Four, Guid.NewGuid(), 1, DateTimeOffset.Now);
            run.StopRequested();
            run.CancelObserved();
        }
        logs.LogScheduleDecision(Five, ScheduleDecision.Busy);
        Assert.Contains("event=Busy", Assert.Single(File.ReadAllLines(path)));
    }
}

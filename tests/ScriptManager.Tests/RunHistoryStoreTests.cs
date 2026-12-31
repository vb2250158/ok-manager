using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class RunHistoryStoreTests : IAsyncLifetime
{
    private readonly string _tempRoot;
    private readonly AppPaths _paths;
    private readonly RunHistoryStoreService _store;

    public RunHistoryStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerHistoryTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _paths = new AppPaths(_tempRoot);
        _paths.EnsureDirectoriesExist();
        _store = new RunHistoryStoreService(_paths);
    }

    [Fact]
    public async Task CleanupKeepsQueueWithProjectStartingAtCutoff()
    {
        var now = DateTimeOffset.Now;
        var start = now.AddDays(-3);
        var dir = RunMonitor.NewReportDirectory(_paths, "test", start);
        Directory.CreateDirectory(dir);
        var report = Path.Combine(dir, "report.html");
        File.WriteAllText(report, "ok");
        await _store.AddAsync(new RunHistoryEntry
        {
            IsQueueRun = true, StartedAt = start.AddHours(-1),
            Items = [new() { ScriptId = "test", StartedAt = start, ReportPath = report }]
        }, now);
        Assert.Equal((0, 0, 0), await _store.CleanAsync(ReportRange.ThreeDays, now));
        Assert.True(Assert.Single(_store.Load(now)).IsQueueRun);
        Assert.True(File.Exists(report));
    }

    [Fact]
    public async Task PartialCleanupCannotRestoreAnOlderQueueResult()
    {
        var now = new DateTimeOffset(DateTime.Today.AddHours(12));
        var day = DailyResetSchedule.GetLogicalDate(now);
        var dir = RunMonitor.NewReportDirectory(_paths, "test", now);
        Directory.CreateDirectory(dir);
        var report = Path.Combine(dir, "report.html");
        using var locked = File.Create(report);
        foreach (var status in new[] { RunHistoryItemStatus.Failed, RunHistoryItemStatus.Succeeded })
        {
            await _store.AddAsync(new RunHistoryEntry
            {
                IsQueueRun = true, StartedAt = now, EndedAt = now,
                Items = [new() { ScriptId = "test", StartedAt = now, EndedAt = now, Status = status,
                    ReportPath = status == RunHistoryItemStatus.Failed ? report : null }]
            }, now);
            now = now.AddSeconds(1);
        }
        var state = new AppState { ClearedProgressAt = now, ClearedQueueTasks = [new("test", null, null)] };
        Assert.Equal((1, 0, 1), await _store.CleanAsync(ReportRange.All, now));
        Assert.Equal(RunHistoryItemStatus.Succeeded, DailyResetSchedule.GetQueueProgress(_store.Load(now), day, state)["test"].Status);
    }

    [Fact]
    public void ClearedQueueProgressPreservesTaskAndAccountOnlyForTodayUntilNextRun()
    {
        var now = DateTimeOffset.Now;
        var day = DailyResetSchedule.GetLogicalDate(now);
        var state = new AppState { ClearedProgressAt = now, ClearedQueueTasks = [new("demo", "daily", "account")] };
        var task = DailyResetSchedule.GetQueueProgress([], day, state)["demo"];
        Assert.Equal(("daily", "account", RunHistoryItemStatus.Succeeded),
            (task.TaskName, task.March7thAccountKey, task.Status));
        Assert.Empty(DailyResetSchedule.GetQueueProgress([], day.AddDays(1), state));
        var retry = new RunHistoryEntry
        {
            IsQueueRun = true, StartedAt = now,
            Items = [new() { ScriptId = "demo", Status = RunHistoryItemStatus.Failed }]
        };
        Assert.Equal(RunHistoryItemStatus.Failed, DailyResetSchedule.GetQueueProgress([retry], day, state)["demo"].Status);
    }

    [Fact]
    public async Task ScheduledRunDuringClearAllWaitsAndKeepsItsHistoryAndReport()
    {
        var now = DateTimeOffset.Now;
        var directory = RunMonitor.NewReportDirectory(_paths, "scheduled", now.LocalDateTime);
        var report = Path.Combine(directory, "report.html");
        async Task ScheduledRun()
        {
            using var run = await _store.EnterRunAsync();
            Directory.CreateDirectory(directory);
            File.WriteAllText(report, "new");
            await _store.AddAsync(new RunHistoryEntry
            {
                IsQueueRun = true, StartedAt = now,
                Items = [new() { ScriptId = "scheduled", ReportPath = report }]
            });
        }

        await _store.AddAsync(new RunHistoryEntry { StartedAt = now.AddHours(-1) });
        Task scheduled;
        using (var cleanup = _store.TryBeginCleanup())
        {
            Assert.NotNull(cleanup);
            scheduled = ScheduledRun(); // After the progress snapshot, before background deletion.
            Assert.False(scheduled.IsCompleted);
            Assert.False(File.Exists(report));
            Assert.Equal(1, (await _store.CleanAsync(ReportRange.All, now)).Entries);
            Assert.False(scheduled.IsCompleted);
        }
        await scheduled.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("new", File.ReadAllText(report));
        Assert.Equal(report, Assert.Single(Assert.Single(_store.Load()).Items).ReportPath);
    }

    [Fact]
    public async Task CleanupDeclinedUntilAllConcurrentRunsFinishSaving()
    {
        using (var first = await _store.EnterRunAsync())
        {
            using (var second = await _store.EnterRunAsync())
                Assert.Null(_store.TryBeginCleanup());
            Assert.Null(_store.TryBeginCleanup());
        }
        using var cleanup = _store.TryBeginCleanup();
        Assert.NotNull(cleanup);
        Assert.Null(_store.TryBeginCleanup());
    }

    private string ReportAt(DateTimeOffset start, bool replay = true)
    {
        var report = new RunReport(new ScriptManifest { Id = "test", Name = "Test" },
            ExecutionSessionMode.MainDesktop, "test", start, start.AddTicks(1), new("test", 0, false), [], [], []);
        var path = Path.Combine(RunMonitor.ReportsRoot(_paths), $"test~{report.ReportId:N}-{start:yyyyMMdd-HHmmss}");
        RunEvidenceWriter.WriteReport(report, path, replay);
        return path;
    }

    [Theory]
    [InlineData("replay-parts/part-00003-00005.mp4", true)]
    [InlineData("replay-parts/part-00003-00005.mp4", false)]
    [InlineData("evidence.json", true)]
    [InlineData("frames/00003-game.jpg", true)]
    public async Task CleanupDefersAnEntireBusyReportAndCanRetryAfterRestart(string busy, bool indexed)
    {
        var now = DateTimeOffset.Now;
        var dir = ReportAt(now);
        Directory.CreateDirectory(Path.Combine(dir, "replay-parts"));
        Directory.CreateDirectory(Path.Combine(dir, "frames"));
        foreach (var file in new[] { "frames/00003-game.jpg", "replay-parts/parts.json",
                     "replay-parts/part-00003-00005.mp4", "replay-parts/part-00007-00010.mp4" })
            File.WriteAllText(Path.Combine(dir, file), file);
        var snapshot = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);
        var report = Path.Combine(dir, "report.html");
        if (indexed)
            await _store.AddAsync(new RunHistoryEntry { StartedAt = now, Items = [new() { ReportPath = report }] }, now);
        var other = ReportAt(now.AddMinutes(-1));
        await _store.AddAsync(new RunHistoryEntry
        {
            StartedAt = now.AddMinutes(-1), Items = [new() { ReportPath = Path.Combine(other, "report.html") }]
        }, now);
        await _store.IndexReady;

        using (File.OpenRead(Path.Combine(dir, busy)))
        using (File.Open(Path.Combine(other, "evidence.json"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            Assert.Equal((1, 1, 1), await _store.CleanAsync(ReportRange.All, now));
            Assert.False(Directory.Exists(other));
            Assert.Equal(indexed ? 1 : 0, _store.ReadCleanupHistory().Count);
            Assert.Equal(report, Assert.Single(Assert.Single(_store.Load(now)).Items).ReportPath);
            Assert.Equal((0, 0, 1), await _store.CleanAsync(ReportRange.All, now));
            foreach (var (file, bytes) in snapshot) Assert.Equal(bytes, File.ReadAllBytes(file));
            await _store.IndexReady;
        }

        var retry = new RunHistoryStoreService(_paths);
        Assert.Equal((indexed ? 1 : 0, 1, 0), await retry.CleanAsync(ReportRange.All, now));
        Assert.False(Directory.Exists(dir));
        Assert.Empty(retry.ReadCleanupHistory());
        Assert.Equal((0, 0, 0), await retry.CleanAsync(ReportRange.All, now));
        await retry.IndexReady;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AutomaticCleanupRetriesTheWholeReportWhenEncodingEnds(bool byAge)
    {
        var now = DateTimeOffset.Now;
        var old = ReportAt(now.AddDays(-10));
        var recent = ReportAt(now);
        void Clean()
        {
            if (byAge) RunMonitor.DeleteExpiredReports(_paths, now.LocalDateTime);
            else RunMonitor.PruneOldReports(_paths, "test", keep: 1);
        }

        using (File.OpenRead(Path.Combine(old, "evidence.json")))
        {
            Clean();
            Assert.True(File.Exists(Path.Combine(old, "report.html")));
            Assert.True(File.Exists(Path.Combine(old, "replay.html")));
        }
        Clean();
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(recent));
    }

    [Fact]
    public async Task CleanupDoesNotAdoptLooseClipsOrRemoveAReadOnlyReport()
    {
        var now = DateTimeOffset.Now;
        var unmarked = Directory.CreateDirectory(RunMonitor.NewReportDirectory(_paths, "other", now));
        var loose = Path.Combine(unmarked.FullName, "replay.mp4");
        File.WriteAllText(loose, "unmarked");
        var report = ReportAt(now);
        var clip = Path.Combine(report, "replay.mp4");
        File.WriteAllText(clip, "protected");
        File.SetAttributes(clip, FileAttributes.ReadOnly);
        try
        {
            Assert.Equal((0, 0, 1), await _store.CleanAsync(ReportRange.All, now));
            Assert.True(File.Exists(Path.Combine(report, "report.html")));
            Assert.True(File.Exists(Path.Combine(report, "evidence.json")));
        }
        finally { File.SetAttributes(clip, FileAttributes.Normal); }
        Assert.Equal((0, 1, 0), await _store.CleanAsync(ReportRange.All, now));
        Assert.Equal("unmarked", File.ReadAllText(loose));
    }

    [Theory]
    [InlineData(ReportRange.All, 0)]
    [InlineData(ReportRange.ThreeDays, 2)]
    [InlineData(ReportRange.SevenDays, 3)]
    [InlineData(ReportRange.OneMonth, 4)]
    public async Task CleanupHandlesCalendarBoundariesAndOrphanReports(ReportRange range, int kept)
    {
        var now = new DateTimeOffset(new DateTime(2026, 3, 31, 12, 0, 0, DateTimeKind.Local));
        var root = RunMonitor.ReportsRoot(_paths);
        foreach (var days in new[] { 0, 3, 7, 31, 32 })
        {
            var start = now.AddDays(-days).LocalDateTime;
            var path = ReportAt(start);
            Directory.CreateDirectory(Path.Combine(path, "frames"));
            var report = Path.Combine(path, "report.html");
            await _store.AddAsync(new RunHistoryEntry
            {
                StartedAt = start,
                Items = [new() { ReportPath = report }]
            }, now, TimeSpan.FromDays(60));
        }
        var orphan = RunMonitor.NewReportDirectory(_paths, "old", now.AddDays(-50));
        Directory.CreateDirectory(orphan);
        File.WriteAllText(Path.Combine(orphan, "report.html"), "");
        var unrelated = Directory.CreateDirectory(Path.Combine(root, "notes"));
        File.WriteAllText(Path.Combine(unrelated.FullName, "report.html"), "");
        var result = await _store.CleanAsync(range, now);
        Assert.Equal((5 - kept, 6 - kept, 0), result);
        Assert.Equal(kept, _store.Load(now, TimeSpan.FromDays(60)).Count);
        Assert.True(Directory.Exists(unrelated.FullName));
        Assert.False(Directory.Exists(orphan));
        Assert.Equal((0, 0, 0), await _store.CleanAsync(range, now));
    }

    [Fact]
    public async Task CleanupDoesNotFollowPathsOutsideReports()
    {
        var file = Path.Combine(_tempRoot, "report.html");
        File.WriteAllText(file, "keep");
        var now = DateTimeOffset.Now;
        await _store.AddAsync(new RunHistoryEntry
        {
            StartedAt = now,
            Items = [new() { ReportPath = file }]
        }, now);
        Assert.Equal((1, 0, 0), await _store.CleanAsync(ReportRange.All, now));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task ExtendedHistoryAllowsCleanupAfterOneCalendarMonth()
    {
        var state = new AppState { ExtendReportRetention = true };
        var store = new RunHistoryStoreService(_paths, () => state.ReportRetentionDays);
        Assert.Equal(90, state.GetRunMonitorOptions()!.RetentionDays);
        var now = DateTimeOffset.Now;
        foreach (var days in new[] { 92, 60, 20, 1 })
            await store.AddAsync(new RunHistoryEntry { StartedAt = now.AddDays(-days) }, now);
        Assert.Equal(3, store.Load(now).Count);
        Assert.Equal((1, 0, 0), await store.CleanAsync(ReportRange.OneMonth, now));
        await store.IndexReady;
        Assert.Equal(2, store.Load(now).Count);
        state.ExtendReportRetention = false;
        Assert.Single(store.Load(now));
    }

    [Fact]
    public async Task AddAndLoad_RetainsOnlyLast7Days_OrderedNewestFirst()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.FromHours(8));

        var expired = new RunHistoryEntry
        {
            Id = "old",
            IsQueueRun = true,
            StartedAt = now.AddDays(-8),
            EndedAt = now.AddDays(-8).AddMinutes(10),
            Outcome = RunHistoryOutcome.Succeeded,
            Summary = "old run"
        };
        var recent1 = new RunHistoryEntry
        {
            Id = "recent-1",
            IsQueueRun = false,
            StartedAt = now.AddDays(-2),
            EndedAt = now.AddDays(-2).AddMinutes(5),
            Outcome = RunHistoryOutcome.Succeeded,
            Summary = "recent 1"
        };
        var recent2 = new RunHistoryEntry
        {
            Id = "recent-2",
            IsQueueRun = true,
            StartedAt = now.AddHours(-1),
            EndedAt = now.AddMinutes(-20),
            Outcome = RunHistoryOutcome.PartialFailed,
            Summary = "recent 2"
        };

        await _store.AddAsync(expired, now.AddDays(-8));
        await _store.AddAsync(recent1, now.AddDays(-2));
        await _store.AddAsync(recent2, now);

        var loaded = _store.Load(now);

        Assert.Equal(new[] { "recent-2", "recent-1" }, loaded.Select(e => e.Id));
    }

    [Fact]
    public void Summarize_ComputesOutcomeAndSummaryForQueueAndSingleRuns()
    {
        var t0 = DateTimeOffset.Now;
        var items = new[]
        {
            new RunHistoryItem { ScriptId = "m7a", ScriptName = "M7A", Status = RunHistoryItemStatus.Succeeded, IssueCount = 2, StartedAt = t0, EndedAt = t0.AddMinutes(5) },
            new RunHistoryItem { ScriptId = "okww", ScriptName = "OK-WW", Status = RunHistoryItemStatus.Failed, ExitCode = 1, ErrorMessage = "boom", StartedAt = t0.AddMinutes(5), EndedAt = t0.AddMinutes(6) }
        };

        var (outcome, summary) = RunHistoryStoreService.Summarize(isQueueRun: true, wasCancelled: false, items);

        Assert.Equal(RunHistoryOutcome.PartialFailed, outcome);
        Assert.Contains("共 2 项", summary);
        Assert.Contains("1 成功", summary);
        Assert.Contains("1 失败", summary);
        Assert.Contains("发现 2 个问题", summary);

        var (singleOutcome, singleSummary) = RunHistoryStoreService.Summarize(isQueueRun: false, wasCancelled: false, new[] { items[0] });
        Assert.Equal(RunHistoryOutcome.Succeeded, singleOutcome);
        Assert.Contains("发现 2 个问题", singleSummary);
    }

    [Theory]
    [InlineData("0", "", "上次运行失败，本次成功", RunHistoryItemStatus.Succeeded)]
    [InlineData("0", "", "上次已手动停止", RunHistoryItemStatus.Succeeded)]
    [InlineData("0", "", "日志提到 ok-manager-report-id", RunHistoryItemStatus.Succeeded)]
    [InlineData("5", "", "上次已手动停止", RunHistoryItemStatus.Failed)]
    [InlineData("0", "<div class=\"verdict bad\">失败：上次已手动停止</div>", "", RunHistoryItemStatus.Failed)]
    [InlineData("0", "<span class=\"badge bad\">运行失败</span>", "", RunHistoryItemStatus.Failed)]
    [InlineData("0", "<span class=\"badge bad\">错误</span>", "", RunHistoryItemStatus.Succeeded)]
    [InlineData("0", "<div class='verdict bad'>失败</div>", "", RunHistoryItemStatus.Failed)]
    [InlineData("—（已停止）", "", "", RunHistoryItemStatus.Cancelled)]
    [InlineData("", "<div class=\"verdict warn\">已手动停止</div>", "运行失败", RunHistoryItemStatus.Cancelled)]
    [InlineData("", "<div class=\"verdict warn\">执行已取消</div>", "运行失败", RunHistoryItemStatus.Cancelled)]
    [InlineData("0", "", "上次执行已取消", RunHistoryItemStatus.Succeeded)]
    [InlineData("—（已取消）", "", "", RunHistoryItemStatus.Cancelled)]
    public void LegacyProcessStatusUsesOnlyResultFields(string code, string fields, string log, RunHistoryItemStatus expected)
    {
        var entry = DiscoverLegacy($"{fields}<dt>退出码</dt><dd>{code}</dd><pre>{log}</pre>");
        var item = Assert.Single(entry.Items);
        Assert.False(entry.IsIncomplete);
        Assert.Equal(expected, item.Status);
        Assert.Null(item.RunCount);
        Assert.False(RunHistoryEvidence.IsClaimed(item));
    }

    [Theory]
    [InlineData("<pre>已手动停止</pre>")]
    [InlineData("<pre>执行已取消</pre>")]
    [InlineData("<div class=\"verdict good\">已完成</div>")]
    [InlineData("<meta name=\"ok-manager-report-id\" content=\"bad\"><dt>退出码</dt><dd>0</dd>")]
    public void LegacyReportCannotInventAnExitOrDowngradeDetachedEvidence(string fields)
    {
        var entry = DiscoverLegacy(fields);
        Assert.True(entry.IsIncomplete);
        Assert.Equal(RunHistoryItemStatus.Failed, Assert.Single(entry.Items).Status);
    }

    [Fact]
    public void OnlyTimestampedReportFoldersAreRecovered()
    {
        var now = DateTimeOffset.Now;
        var dir = Directory.CreateDirectory(Path.Combine(RunMonitor.ReportsRoot(_paths), $"demo_{now:yyyyMMdd-HHmmss}"));
        File.WriteAllText(Path.Combine(dir.FullName, "report.html"), "<html><dt>退出码</dt><dd>0</dd></html>");
        Assert.Empty(_store.Load(now));
    }

    private RunHistoryEntry DiscoverLegacy(string fields)
    {
        var now = DateTimeOffset.Now;
        var dir = Directory.CreateDirectory(Path.Combine(RunMonitor.ReportsRoot(_paths), $"demo-{now:yyyyMMdd-HHmmss}"));
        File.WriteAllText(Path.Combine(dir.FullName, "report.html"), $"<html><h1>Demo</h1>{fields}</html>");
        return Assert.Single(_store.Load(now));
    }

    [Theory]
    [InlineData("上次运行失败，重试成功", 0, false, null, RunHistoryItemStatus.Succeeded)]
    [InlineData("ERROR 上次已手动停止", 0, false, null, RunHistoryItemStatus.Succeeded)]
    [InlineData("上次已手动停止", 1, false, null, RunHistoryItemStatus.Failed)]
    [InlineData("开始执行", 0, false, "上次已手动停止，本次未完成", RunHistoryItemStatus.Failed)]
    [InlineData("上次运行失败", 1, true, null, RunHistoryItemStatus.Cancelled)]
    public void Load_UsesReportVerdictInsteadOfLogText(
        string message, int exitCode, bool stopped, string? error, RunHistoryItemStatus expected)
    {
        var now = DateTimeOffset.Now;
        var dir = RunMonitor.NewReportDirectory(_paths, "demo", now);
        using var logs = new LogHubService(_paths);
        using var monitor = new RunMonitor(
            new ScriptManifest { Id = "demo", Name = "Demo" }, ExecutionSessionMode.MainDesktop,
            "demo.exe", dir, new RunMonitorOptions(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2)), logs);
        monitor.AddLog(new LogEntry(now, "demo", LogLevelKind.StdOut, "stdout", message));
        var path = monitor.Finish(new ScriptRunResult("demo", exitCode, stopped, error));
        Assert.Contains(message, File.ReadAllText(path));

        var entry = Assert.Single(_store.Load(now));
        Assert.Equal(expected, Assert.Single(entry.Items).Status);
    }

    [Theory]
    [InlineData("<dt>退出码</dt><dd>9</dd>", RunHistoryItemStatus.Failed)]
    [InlineData("<dt>退出码</dt><dd>—（已停止）</dd>", RunHistoryItemStatus.Cancelled)]
    [InlineData("<span class=\"badge bad\">运行失败</span>", RunHistoryItemStatus.Failed)]
    [InlineData("<span class=\"badge bad\">错误</span><dt>退出码</dt><dd>0</dd>", RunHistoryItemStatus.Succeeded)]
    public void Load_RecognizesLegacyResultFieldsWithoutVerdict(string fields, RunHistoryItemStatus expected)
    {
        var now = DateTimeOffset.Now;
        var dir = Path.Combine(RunMonitor.ReportsRoot(_paths), $"demo-{now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "report.html"), $"<html><h1>Demo</h1>{fields}</html>");

        Assert.Equal(expected, Assert.Single(Assert.Single(_store.Load(now)).Items).Status);
    }

    [Theory]
    [InlineData(ReportRange.ThreeDays)]
    [InlineData(ReportRange.SevenDays)]
    [InlineData(ReportRange.OneMonth)]
    public async Task ManualAgeCleanupUsesTheCaptureOffsetAndKeepsUncertainEvidence(ReportRange range)
    {
        var cutoff = new DateTimeOffset(2026, 1, 15, 12, 0, 0, 500, TimeSpan.Zero);
        var now = range == ReportRange.OneMonth ? cutoff.AddMonths(1) :
            cutoff.AddDays(range == ReportRange.ThreeDays ? 3 : 7);
        var recent = ReportAt(cutoff.AddMilliseconds(1).ToLocalTime());
        var exact = ReportAt(cutoff);
        var west = ReportAt(cutoff.AddHours(1).ToOffset(TimeSpan.FromHours(-5)));
        var east = ReportAt(cutoff.AddHours(-1).ToOffset(TimeSpan.FromHours(14)));
        var damaged = ReportAt(cutoff.AddHours(-1).ToLocalTime());
        File.WriteAllText(Path.Combine(damaged, "evidence.json"), "{");
        var noReplay = ReportAt(cutoff.AddDays(-1).ToLocalTime(), replay: false);
        Assert.False(File.Exists(Path.Combine(noReplay, "evidence.json")));

        Assert.Equal((0, 1, 0), await _store.CleanAsync(range, now));
        Assert.False(Directory.Exists(east));
        Assert.All(new[] { recent, exact, west, damaged, noReplay }, path => Assert.True(Directory.Exists(path)));
        Assert.Equal((0, 5, 0), await _store.CleanAsync(ReportRange.All, now));
    }

    [Fact]
    public async Task Load_DiscoversLegacyReportFolders_WithoutDuplicatingStoredEntries()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.FromHours(8));
        var reportsRoot = RunMonitor.ReportsRoot(_paths);

        var legacyDir = Path.Combine(reportsRoot, "m7a-20261202-112718");
        Directory.CreateDirectory(legacyDir);
        var legacyHtml = Path.Combine(legacyDir, "report.html");
        File.WriteAllText(legacyHtml, "<html><h1>三月七小助手</h1><dt>运行位置</dt><dd>子会话</dd><dt>退出码</dt><dd>0</dd><article class=\"issue\"></article></html>");

        var indexedDir = Path.Combine(reportsRoot, "okww-20261202-113445");
        Directory.CreateDirectory(indexedDir);
        var indexedHtml = Path.Combine(indexedDir, "report.html");
        File.WriteAllText(indexedHtml, "<html><h1>OK-WW</h1></html>");

        await _store.AddAsync(new RunHistoryEntry
        {
            Id = "queue-1",
            IsQueueRun = true,
            StartedAt = now.AddMinutes(-30),
            EndedAt = now.AddMinutes(-10),
            Outcome = RunHistoryOutcome.Succeeded,
            Summary = "共 1 项 · 1 成功",
            Items = new List<RunHistoryItem>
            {
                new() { ScriptId = "okww", ScriptName = "OK-WW", ReportPath = indexedHtml, Status = RunHistoryItemStatus.Succeeded }
            }
        }, now);

        var loaded = _store.Load(now);

        Assert.Equal(2, loaded.Count);
        Assert.Contains(loaded, e => e.Id == "queue-1");
        var legacy = Assert.Single(loaded, e => e.Id == "legacy-m7a-20261202-112718");
        Assert.Equal("三月七小助手", legacy.Items[0].ScriptName);
        Assert.Equal("子会话", legacy.Items[0].TargetName);
        Assert.Equal(1, legacy.Items[0].IssueCount);
    }

    [Fact]
    public void DailyResetSchedule_RollsOverAtConfiguredLocalHour()
    {
        var offset = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 2, 12, 0, 0));
        var beforeReset = new DateTimeOffset(2026, 12, 2, 4, 59, 59, offset);
        var atReset = new DateTimeOffset(2026, 12, 2, 5, 0, 0, offset);
        var afternoon = new DateTimeOffset(2026, 12, 2, 14, 0, 0, offset);

        Assert.Equal(new DateOnly(2026, 12, 1), DailyResetSchedule.GetLogicalDate(beforeReset, resetHour: 5));
        Assert.Equal(new DateOnly(2026, 12, 2), DailyResetSchedule.GetLogicalDate(atReset, resetHour: 5));
        Assert.Equal(new DateOnly(2026, 12, 2), DailyResetSchedule.GetLogicalDate(afternoon, resetHour: 5));

        // Custom reset hour (4 AM): 04:59 belongs to Dec 2.
        Assert.Equal(new DateOnly(2026, 12, 2), DailyResetSchedule.GetLogicalDate(beforeReset, resetHour: 4));
        Assert.Equal(new DateOnly(2026, 12, 1), DailyResetSchedule.GetLogicalDate(new DateTimeOffset(2026, 12, 2, 3, 59, 59, offset), resetHour: 4));
    }

    [Theory]
    [InlineData("<div class=\"verdict warn\">已手动停止</div><dt>退出码</dt><dd>-1</dd>", RunHistoryItemStatus.Cancelled)]
    [InlineData("<div class=\"verdict bad\">失败：任务未完成</div><dt>退出码</dt><dd>0</dd>", RunHistoryItemStatus.Failed)]
    [InlineData("<div class=\"verdict warn\">已完成，但运行中发现问题</div><dt>退出码</dt><dd>0</dd>", RunHistoryItemStatus.Succeeded)]
    public void Load_RespectsVerdictEvenWhenLogsQuoteResultMarkup(string fields, RunHistoryItemStatus expected)
    {
        var now = DateTimeOffset.Now;
        var dir = Path.Combine(RunMonitor.ReportsRoot(_paths), $"demo-{now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(dir);
        var quoted = System.Net.WebUtility.HtmlEncode(
            "<div class=\"verdict warn\">已手动停止</div><span class=\"badge bad\">运行失败</span>");
        File.WriteAllText(Path.Combine(dir, "report.html"), $"<html><header>{fields}</header><pre>{quoted}</pre></html>");

        Assert.Equal(expected, Assert.Single(Assert.Single(_store.Load(now)).Items).Status);
    }

    [Fact]
    public void DailyResetSchedule_GetLatestItemPerScriptForDay_PicksLatestWithinCurrentDayOnly()
    {
        var offset = TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 2, 12, 0, 0));
        var today = new DateOnly(2026, 12, 2);

        var entries = new[]
        {
            // Yesterday (03:02 AM with 5 AM reset -> Dec 1)
            new RunHistoryEntry
            {
                StartedAt = new DateTimeOffset(2026, 12, 2, 3, 2, 0, offset),
                Items = new List<RunHistoryItem>
                {
                    new()
                    {
                        ScriptId = "maa",
                        ScriptName = "MAA",
                        Status = RunHistoryItemStatus.Succeeded,
                        StartedAt = new DateTimeOffset(2026, 12, 2, 3, 2, 0, offset),
                        EndedAt = new DateTimeOffset(2026, 12, 2, 3, 5, 0, offset)
                    }
                }
            },
            // Today earlier (10:00 AM -> failed)
            new RunHistoryEntry
            {
                StartedAt = new DateTimeOffset(2026, 12, 2, 10, 0, 0, offset),
                Items = new List<RunHistoryItem>
                {
                    new()
                    {
                        ScriptId = "m7a",
                        ScriptName = "M7A",
                        Status = RunHistoryItemStatus.Failed,
                        StartedAt = new DateTimeOffset(2026, 12, 2, 10, 0, 0, offset),
                        EndedAt = new DateTimeOffset(2026, 12, 2, 10, 2, 0, offset)
                    }
                }
            },
            // Today later (11:30 AM -> succeeded)
            new RunHistoryEntry
            {
                StartedAt = new DateTimeOffset(2026, 12, 2, 11, 30, 0, offset),
                Items = new List<RunHistoryItem>
                {
                    new()
                    {
                        ScriptId = "m7a",
                        ScriptName = "M7A",
                        Status = RunHistoryItemStatus.Succeeded,
                        StartedAt = new DateTimeOffset(2026, 12, 2, 11, 30, 0, offset),
                        EndedAt = new DateTimeOffset(2026, 12, 2, 11, 35, 0, offset)
                    }
                }
            }
        };

        var latest = DailyResetSchedule.GetLatestItemPerScriptForDay(entries, today, resetHour: 5);

        Assert.Single(latest);
        Assert.False(latest.ContainsKey("maa"));
        Assert.Equal(RunHistoryItemStatus.Succeeded, latest["m7a"].Status);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _store.IndexReady;
        Assert.Empty(Directory.EnumerateFiles(_tempRoot, ".index-*.tmp", SearchOption.AllDirectories));
        Directory.Delete(_tempRoot, recursive: true);
    }
}

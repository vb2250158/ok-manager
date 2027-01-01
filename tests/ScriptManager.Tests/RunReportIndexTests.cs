using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using System.Text.Json;

namespace ScriptManager.Tests;

public sealed class RunReportIndexTests : IAsyncLifetime
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ok-index-");
    private readonly AppPaths _paths;
    private readonly RunHistoryStoreService _store;
    private readonly DateTimeOffset _time = new(DateTime.Today.AddDays(-1).AddHours(4).AddMinutes(59));
    private string Index => Path.Combine(RunMonitor.ReportsRoot(_paths), "index.html");

    public RunReportIndexTests()
    {
        _paths = new(_root.FullName);
        _store = new(_paths);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _store.IndexReady;
        Assert.Empty(_root.EnumerateFiles(".index-*.tmp", SearchOption.AllDirectories));
        _root.Delete(true);
    }

    private static RunHistoryEntry Entry(params RunHistoryItem[] items) => new()
    {
        StartedAt = items.Min(item => item.StartedAt), EndedAt = items.Max(item => item.EndedAt),
        IsQueueRun = true, Items = [.. items]
    };

    private static RunHistoryItem Row(DateTimeOffset time, string? key = "private-key", int count = 1) => new()
    {
        ScriptId = "demo", ScriptName = "测试项目", AccountKey = key, AttemptId = Guid.NewGuid(),
        TargetKey = "desktop:MainDesktop", TargetName = "do-not-publish", TaskName = "secret-task",
        StartedAt = time.AddSeconds(-10), AssistantStartedAt = time, EndedAt = time.AddSeconds(5),
        ResetHour = 5, GameDay = DailyResetSchedule.GetLogicalDate(time, 5), RunCount = count,
        Status = RunHistoryItemStatus.Failed, ExitCode = 2, ErrorMessage = "private error @ localhost"
    };

    private async Task<string> Read()
    {
        await _store.IndexReady.WaitAsync(TimeSpan.FromSeconds(8));
        return File.ReadAllText(Index);
    }

    [Fact]
    public async Task IndependentPageAppearsAndDisappearsWithoutImportingAttempts()
    {
        const string link = """<a href="../independent.html">手动领取实拍</a>""";
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        var page = Path.Combine(_paths.LogsDirectory, "independent.html");
        File.WriteAllText(Path.Combine(RunMonitor.ReportsRoot(_paths), "independent.html"), "wrong folder");
        File.WriteAllText(page, "");
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        Assert.DoesNotContain(link, await Read());

        File.WriteAllText(page, "<script>privateText()</script>曾核实已领");
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        var html = await Read();
        Assert.Contains(link, html);
        Assert.Contains("暂无运行记录", html);
        Assert.DoesNotContain("privateText", html);
        Assert.DoesNotContain("曾核实已领", html);
        Assert.DoesNotContain("目标账号", html);
        Assert.False(File.Exists(_store.HistoryFilePath));

        var stamp = File.GetLastWriteTimeUtc(Index);
        File.WriteAllText(page, "new snapshot");
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Index));
        File.Delete(page);
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        Assert.DoesNotContain(link, await Read());
        Assert.False(File.Exists(_store.HistoryFilePath));
    }

    [Fact]
    public async Task ColdOpenRefreshesOnlyAChangedLinkBeforeAnyScheduleSnapshot()
    {
        Directory.CreateDirectory(_paths.LogsDirectory);
        var page = Path.Combine(_paths.LogsDirectory, "independent.html");
        File.WriteAllText(page, "isolated proof");
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        Assert.Contains("手动领取实拍", await Read());
        var stamp = File.GetLastWriteTimeUtc(Index);
        Assert.Equal(Index, await new RunHistoryStoreService(_paths).GetAccountProgressPathAsync());
        var reopened = File.GetLastWriteTimeUtc(Index);
        File.Delete(page);
        Assert.Equal(Index, await new RunHistoryStoreService(_paths).GetAccountProgressPathAsync());
        Assert.DoesNotContain("手动领取实拍", await Read());
        Assert.Equal(stamp, reopened);
        File.WriteAllText(page, "returned");
        Assert.Equal(Index, await new RunHistoryStoreService(_paths).GetAccountProgressPathAsync());
        Assert.Contains("手动领取实拍", await Read());
        Assert.False(File.Exists(_store.HistoryFilePath));
    }

    [Fact]
    public async Task IndependentLinkFollowsProgressWithoutChangingManagerResults()
    {
        Directory.CreateDirectory(_paths.LogsDirectory);
        var page = Path.Combine(_paths.LogsDirectory, "independent.html");
        File.WriteAllText(page, "independent");
        await _store.AddAsync(Entry(Row(_time)));
        var html = await Read();
        Assert.Contains("手动领取实拍", html);
        Assert.Contains("领取未确认", html);
        Assert.Contains("第 1 次", html);
        var history = File.ReadAllBytes(_store.HistoryFilePath);

        File.Delete(page);
        Directory.CreateDirectory(page);
        using var target = _store.BeginTarget("demo", "新任务", DateTimeOffset.Now);
        html = await Read();
        Assert.DoesNotContain("手动领取实拍", html);
        Assert.Contains("准备中", html);
        Assert.Contains("领取未确认", html);
        Assert.Equal(history, File.ReadAllBytes(_store.HistoryFilePath));
    }

    [Fact]
    public async Task OnlyRecordedFailureBeforeHandoffCanBeCountedAsNotSubmitted()
    {
        RunHistoryItem Failure() => new QueueAttempt(_time, 1).Record(
            ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop), new RunHistoryItem
            {
                ScriptId = "demo", StartedAt = _time, EndedAt = _time,
                ClaimReason = DailyAttemptPolicy.DispatchNotRequested,
                Status = RunHistoryItemStatus.Failed, ExitCode = -1
            });
        var old = Failure();
        old.ClaimReason = null;
        var lost = Failure();
        lost.ClaimReason = "dispatch-unverified";
        var manual = Failure();
        manual.AttemptId = null;
        var stopped = Failure();
        stopped.Status = RunHistoryItemStatus.Cancelled;
        var conflict = Failure();
        conflict.ReportId = Guid.NewGuid();
        var contradictory = Failure();
        contradictory.AssistantStartedAt = _time;
        var inconsistent = Row(_time, count: 87);
        inconsistent.ClaimReason = "dispatch-unverified";
        var entry = Entry(Failure(), old, lost, manual, stopped, conflict, contradictory, inconsistent);
        Assert.True(await _store.TrySaveCheckpointAsync(entry));
        var html = await Read();
        Assert.Contains("其中 1 条未提交给助手", html);
        Assert.Equal(1, html.Split(">未提交给助手</span>").Length - 1);
        Assert.Contains("回执冲突", html);
        Assert.DoesNotContain("第 87 次", html);
        Assert.Equal(6, html.Split(">启动未确认</span>").Length - 1);
        Assert.Contains(">已取消</span>", html);
        Assert.DoesNotContain("dispatch-", html);
        await _store.AddAsync(entry);
        Assert.Contains("其中 1 条未提交给助手", await Read());
    }

    [Theory]
    [InlineData("error-before-dispatch", 1)]
    [InlineData("single-project", 1)]
    [InlineData("duplicate-pending", 0)]
    [InlineData("duplicate-receipt", 0)]
    [InlineData("duplicate-unknown", 0)]
    [InlineData("missing-target", 0)]
    [InlineData("invalid-target-count", 0)]
    [InlineData("multi-target", 1)]
    [InlineData("duplicate-other-target", 1)]
    [InlineData("retry", 1)]
    [InlineData("other-project", 1)]
    [InlineData("blank-script", 0)]
    [InlineData("blank-target", 0)]
    [InlineData("exit-zero", 0)]
    [InlineData("exit-error", 0)]
    [InlineData("warning", 0)]
    [InlineData("future", 0)]
    public void OnlyUnambiguousTargetsCountAcrossEntries(string scenario, int expected)
    {
        var attempt = new QueueAttempt(_time, scenario is "multi-target" or "duplicate-other-target" ? 2 : 1);
        RunHistoryItem Failure() => attempt.Record(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop),
            new RunHistoryItem
            {
                ScriptId = "demo", StartedAt = _time, EndedAt = _time, ErrorMessage = "private login failure",
                ClaimReason = DailyAttemptPolicy.DispatchNotRequested,
                Status = RunHistoryItemStatus.Failed, ExitCode = -1
            });
        var row = Failure();
        var first = Entry(row);
        first.IsIncomplete = true;
        List<RunHistoryEntry> entries = [first];
        var ack = Row(_time.AddSeconds(10));
        ack.AttemptId = row.AttemptId;
        ack.AttemptStartedAt = row.AttemptStartedAt;
        ack.ExpectedTargetCount = row.ExpectedTargetCount;
        ack.Status = RunHistoryItemStatus.Succeeded;
        ack.ExitCode = 0;
        switch (scenario)
        {
            case "single-project": first.IsQueueRun = false; break;
            case "duplicate-pending": entries.Add(Entry(Failure())); break;
            case "duplicate-receipt":
                ack.ScriptId = "DEMO";
                ack.TargetKey = "DESKTOP:MAINDESKTOP";
                entries.Add(Entry(ack));
                break;
            case "duplicate-unknown": ack.ClaimReason = "dispatch-unverified"; entries.Add(Entry(ack)); break;
            case "missing-target": ack.TargetKey = null; entries.Add(Entry(ack)); break;
            case "invalid-target-count":
            case "multi-target":
            case "duplicate-other-target":
                ack.TargetKey = "desktop:ChildSession";
                entries.Add(Entry(ack));
                if (scenario == "duplicate-other-target") entries.Add(Entry(ack));
                break;
            case "retry": ack.AttemptId = Guid.NewGuid(); entries.Add(Entry(ack)); break;
            case "other-project": ack.ScriptId = "other"; entries.Add(Entry(ack)); break;
            case "blank-script": row.ScriptId = " "; break;
            case "blank-target": row.TargetKey = " "; break;
            case "exit-zero": row.ExitCode = 0; break;
            case "exit-error": row.ExitCode = 2; break;
            case "warning": row.IssueCount = 1; break;
            case "future": row.EndedAt = DateTimeOffset.Now.AddHours(1); break;
        }
        var page = RunReportWriter.BuildHistoryPage(_paths, entries, () => false)!;
        Assert.Equal(expected, page.Body.Split(">未提交给助手</span>").Length - 1);
        Assert.Equal(expected, page.Body.Split(">未提交给助手 · ").Length - 1);
        Assert.Equal(expected, page.Navigation.Split("其中 1 条未提交给助手").Length - 1);
        if (expected == 0) Assert.DoesNotContain("未提交给助手", page.Navigation);
        if (scenario == "duplicate-receipt") Assert.Contains("助手正常退出", page.Body);
        Assert.DoesNotContain("private login failure", page.Body);
    }

    [Fact]
    public async Task DesktopPreflightCarriesItsDiagnosticReportButNoAttemptAcrossCheckpoints()
    {
        using var logs = new LogHubService(_paths);
        using var runner = new MainDesktopScriptRunner(_paths, logs, new ScriptManager.Win32.Win32ProcessJobFactory());
        var coordinator = new ScriptExecutionCoordinator([runner], logs, _paths,
            () => new RunMonitorOptions(TimeSpan.FromSeconds(1), TimeSpan.Zero, SaveReplay: false));
        var manifest = new ScriptManifest
        {
            Id = "zzz-od", Name = "绝区零", InstallDirectory = _root.FullName, WorkingDirectory = _root.FullName,
            Executable = Path.Combine(_root.FullName, "missing.exe")
        }.ForOfficialClient();
        var result = await coordinator.RunAsync(manifest, ExecutionSessionMode.MainDesktop);
        Assert.True(result.StoppedBeforeDesktopStart);
        Assert.True(result.IssueCount > 0);
        var report = File.ReadAllText(result.ReportPath!);
        Assert.Contains("未启动助手", report);
        Assert.Contains("本次不计入助手运行次数", report);
        Assert.DoesNotContain("截屏权限", report);
        var lost = RunReportWriter.Render(new RunReport(manifest, ExecutionSessionMode.ChildSession, "", _time, _time,
            result with { DesktopStartNotAttempted = false }, [], [], []));
        Assert.Contains("截屏权限", lost);
        Assert.DoesNotContain("未启动助手", lost);
        var item = new QueueAttempt(_time, 1).Record(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop), new RunHistoryItem
        {
            ScriptId = manifest.Id, StartedAt = _time, EndedAt = _time, Status = result.GetHistoryStatus(),
            ExitCode = result.ExitCode, IssueCount = result.IssueCount, ReportId = result.ReportId, ReportPath = result.ReportPath
        });
        var scope = new DailyAttemptScope(item.ScriptId, null, item.TargetKey!, "test", DailyResetSchedule.GetLogicalDate(_time, 4), 4);
        Assert.Null(DailyAttemptPolicy.RecordReceipt(item, scope, result, [], []));
        Assert.Equal(DailyAttemptPolicy.DesktopStartNotAttempted, item.ClaimReason);
        var entry = Entry(item);
        Assert.True(await _store.TrySaveCheckpointAsync(entry));
        Assert.Contains("1 条未启动助手", await Read());
        await _store.AddAsync(entry);
        var html = await Read();
        Assert.Contains(">未启动助手</span>", html);
        Assert.Contains("不计入次数", html);
        Assert.Contains("未启动助手 · 未核验", html);
        Assert.Contains(">运行报告</a>", html);
        Assert.DoesNotContain(DailyAttemptPolicy.DesktopStartNotAttempted, html);
        var saved = Assert.Single(Assert.Single(_store.Load()).Items);
        Assert.Equal(RunHistoryItemStatus.Failed, saved.Status);
        Assert.Null(saved.RunCount);
        Assert.Null(saved.AccountKey);
        Assert.False(RunHistoryEvidence.IsClaimed(saved));
        Assert.Equal(0, DailyAttemptPolicy.Count(scope, [saved], [], DateTimeOffset.Now));
    }

    [Theory]
    [InlineData("duplicate-target")]
    [InlineData("reused-report")]
    [InlineData("mismatched-report")]
    [InlineData("missing-report")]
    [InlineData("child")]
    [InlineData("receipt")]
    [InlineData("count")]
    [InlineData("claim")]
    public void ConflictingLocalPreflightEvidenceNeverProvesNonStart(string scenario)
    {
        var item = new QueueAttempt(_time, 1).Record(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop),
            new RunHistoryItem
            {
                ScriptId = "demo", StartedAt = _time, EndedAt = _time, ExitCode = -1, Status = RunHistoryItemStatus.Failed,
                ClaimReason = DailyAttemptPolicy.DesktopStartNotAttempted, ReportId = Guid.NewGuid()
            });
        item.ReportPath = Path.Combine(RunMonitor.ReportsRoot(_paths), $"demo~{item.ReportId:N}-20261231-040000", "report.html");
        Assert.Contains(item, RunHistoryEvidence.ConfirmedNonStarts([item], DateTimeOffset.Now));
        var other = Row(_time);
        switch (scenario)
        {
            case "duplicate-target": other.AttemptId = item.AttemptId; break;
            case "reused-report": other.ReportId = item.ReportId; break;
            case "mismatched-report": item.ReportId = Guid.NewGuid(); break;
            case "missing-report": item.ReportPath = null; break;
            case "child": item.TargetKey = "desktop:ChildSession"; break;
            case "receipt": item.AssistantStartedAt = _time; break;
            case "count": item.RunCount = 42; item.GameDay = DailyResetSchedule.GetLogicalDate(_time, 4); item.ResetHour = 4; break;
            case "claim": item.Completed = true; break;
        }
        Assert.Null(DailyAttemptPolicy.ReadScope(item, DateTimeOffset.Now));
        var page = RunReportWriter.BuildHistoryPage(_paths, [Entry(item), Entry(other)], () => false)!;
        Assert.DoesNotContain("未启动助手", page.Navigation + page.Body);
        Assert.DoesNotContain("第 42 次", page.Body);
        Assert.Contains(">启动未确认</span>", page.Body);
    }

    [Fact]
    public async Task ReceiptDateUnknownRoleAndPreflightStaySeparateAcrossCheckpoints()
    {
        var before = Row(_time);
        var after = Row(_time.AddMinutes(1));
        var unknown = Row(_time.AddMinutes(2), null);
        var other = Row(_time.AddMinutes(3), "second-key");
        var failed = new RunHistoryItem
        {
            ScriptName = "<img onerror=alert(1)>", StartedAt = _time, EndedAt = _time,
            AttemptId = Guid.NewGuid(), Status = RunHistoryItemStatus.Failed
        };
        var entry = Entry(before, after, other, unknown, failed);
        Assert.True(await _store.TrySaveCheckpointAsync(entry));
        var html = await Read();
        Assert.Contains("仅部分记录", html);
        Assert.NotEqual(before.GameDay, after.GameDay);
        Assert.Contains($"{before.GameDay:yyyy-MM-dd} 游戏日", html);
        Assert.Contains($"{after.GameDay:yyyy-MM-dd} 游戏日", html);
        Assert.Contains("目标账号 1", html);
        Assert.Contains("目标账号 2", html);
        Assert.Contains("角色未核实", html);
        Assert.Contains("未确认游戏日", html);
        Assert.Contains("启动未确认", html);
        Assert.DoesNotContain("未提交给助手", html);
        Assert.Contains("&lt;img", html);
        foreach (var hidden in new[] { "private-key", "second-key", "do-not-publish", "private error",
                     "secret-task", "desktop:", "<img ", "<script", "http:", "https:", _root.FullName })
            Assert.DoesNotContain(hidden, html);
        await _store.AddAsync(entry);
        await _store.TrySaveCheckpointAsync(entry);
        html = await Read();
        Assert.DoesNotContain("仅部分记录", html);
        Assert.Equal(5, html.Split("<details>").Length - 1);
    }

    private RunHistoryItem Claimed(int last = 2)
    {
        using var logs = new LogHubService(_paths);
        var path = RunMonitor.NewReportDirectory(_paths, "demo", DateTimeOffset.Now);
        using var monitor = new RunMonitor(new ScriptManifest { Id = "demo", Name = "Demo" },
            ExecutionSessionMode.MainDesktop, "", path, new(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)), logs);
        Directory.CreateDirectory(monitor.Capture.FramesDirectory);
        foreach (var n in new[] { 1, last }.Distinct())
        {
            var name = $"{n:D5}-game.jpg";
            RunReportTests.SaveSample(Path.Combine(monitor.Capture.FramesDirectory, name), n);
            monitor.AddFrame(new(n, DateTimeOffset.Now, RunFrameKinds.Game, name, 160, 90, .1, ""));
        }
        var row = Row(monitor.StartedAt);
        row.ReportId = monitor.ReportId;
        row.ReportPath = monitor.Finish(new("demo", 0, false));
        row.EndedAt = DateTimeOffset.Now;
        row.Status = RunHistoryItemStatus.Succeeded;
        row.ErrorMessage = null;
        row.ExitCode = 0;
        row.ClaimReason = "verified";
        row.ScreenshotMatched = row.Completed = true;
        row.PostClaimFile = $"{last:D5}-game.jpg";
        return row;
    }

    [Theory]
    [InlineData("same-length")]
    [InlineData("missing")]
    [InlineData("malformed")]
    [InlineData("after-verification")]
    public async Task ReportSuppressesBothInvalidReplayLinksAtFirstSave(string fault)
    {
        var row = Claimed();
        var report = row.ReportPath!;
        var directory = Path.GetDirectoryName(report)!;
        var replay = Path.Combine(directory, "replay.html");
        var manifest = Path.Combine(directory, "evidence.json");
        var verified = fault == "after-verification";
        if (!verified)
        {
            row.ScreenshotMatched = row.Completed = false;
            row.ClaimReason = "replay-incomplete";
            row.PostClaimFile = null;
        }
        if (fault == "missing") File.Move(replay, replay + ".unavailable");
        else if (fault == "malformed") File.WriteAllText(manifest, "{");
        else
        {
            var data = File.ReadAllBytes(replay);
            data[data.Length / 2] ^= 1;
            File.WriteAllBytes(replay, data);
        }
        var original = File.ReadAllBytes(manifest);
        var before = File.Exists(replay) ? File.ReadAllBytes(replay) : null;
        await _store.AddAsync(Entry(row));
        var html = File.ReadAllText(report);
        Assert.Contains("游戏日 ", html);
        Assert.Contains(verified ? "领取凭据缺失或已更改" : "领取未核验", html);
        Assert.Contains("截图回放不可用", html);
        Assert.DoesNotContain("href=\"replay.html\"", html);
        Assert.DoesNotContain("查看领取后截图", html);
        Assert.Contains("href=\"evidence.json\"", html);
        Assert.Contains("frames/00001-game.jpg", html);
        Assert.DoesNotContain("/replay.html", await Read());
        Assert.Equal(verified, _store.ReadCleanupHistory().Single().Items.Single().Completed);
        Assert.Equal(original, File.ReadAllBytes(manifest));
        if (before is null) Assert.False(File.Exists(replay));
        else Assert.Equal(before, File.ReadAllBytes(replay));
    }

    [Theory]
    [InlineData(1, "查看单帧")]
    [InlineData(2, "打开离线截图回放")]
    [InlineData(3, "打开离线截图回放")]
    public async Task ReportKeepsValidSingleFullAndGappedReplays(int last, string label)
    {
        var row = Claimed(last);
        if (last != 2)
        {
            row.ScreenshotMatched = row.Completed = false;
            row.ClaimReason = "replay-incomplete";
            row.PostClaimFile = null;
        }
        await _store.AddAsync(Entry(row));
        var html = File.ReadAllText(row.ReportPath!);
        Assert.Contains($"<a href=\"replay.html\">{label}</a>", html);
        Assert.DoesNotContain("截图回放不可用", html);
        if (last == 2)
        {
            Assert.Contains("当时已核实领取", html);
            Assert.Contains("查看领取后截图", html);
            Assert.Contains("<a href=\"replay.html\">查看截图回放</a>", html);
        }
        Assert.Contains("/replay.html", await Read());
    }

    [Fact]
    public async Task RetryFailureRetainsEarlierVerdictWithoutBorrowingItsEvidence()
    {
        var row = Claimed();
        var retry = Row(row.EndedAt, count: 2);
        retry.StartedAt = retry.AssistantStartedAt!.Value;
        retry.EndedAt = DateTimeOffset.Now;
        await _store.AddAsync(Entry(row, retry));
        var html = await Read();
        var directory = Directory.GetParent(row.ReportPath!)!;
        Assert.Contains("../index.html", File.ReadAllText(row.ReportPath!));
        Assert.Contains($"{directory.Name}/report.html", html);
        Assert.Contains($"{directory.Name}/replay.html", html);
        Assert.Contains($"{directory.Name}/frames/00002-game.jpg", html);
        var summary = html.Split("</summary>")[0];
        Assert.Contains("助手失败", summary);
        Assert.Contains("第 2 次", summary);
        Assert.Contains("曾核实已领", summary);
        Assert.DoesNotContain("凭据缺失", summary);
        Assert.DoesNotContain("领取后截图", html.Split("运行报告</a>")[0]);
        File.WriteAllText(Path.Combine(directory.FullName, "frames", row.PostClaimFile!), "broken");
        _store.PruneExpired();
        html = await Read();
        Assert.DoesNotContain("领取后截图", html);
        Assert.Contains("曾核实已领 · 凭据缺失", html);
        File.Delete(Path.Combine(directory.FullName, "replay.html"));
        _store.PruneExpired();
        html = await Read();
        Assert.DoesNotContain("/replay.html", html);
        Assert.Contains("/report.html", html);
        Assert.True(_store.ReadCleanupHistory()[0].Items[0].Completed);
    }

    [Fact]
    public async Task MissingOrForeignReportDoesNotHideOtherEntries()
    {
        var valid = Claimed();
        var foreign = Row(_time);
        foreign.ReportId = Guid.NewGuid();
        foreign.ReportPath = Path.Combine(_root.FullName, $"demo~{foreign.ReportId:N}-20200101-120000", "report.html");
        Directory.CreateDirectory(Path.GetDirectoryName(foreign.ReportPath)!);
        File.WriteAllText(foreign.ReportPath, RunReportWriter.ReportMeta(foreign.ReportId.Value));
        var malformed = Row(_time.AddMinutes(3));
        malformed.ReportPath = "X:\\bad\0path\\report.html";
        malformed.ReportId = Guid.NewGuid();
        await _store.AddAsync(Entry(foreign, valid, malformed));
        var html = await Read();
        Assert.Contains("报告不可用", html);
        Assert.Contains("领取后截图", html);
        Assert.DoesNotContain($"{foreign.ReportId:N}", html);
        Assert.DoesNotContain($"{malformed.ReportId:N}", html);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(valid.ReportPath!)!, "evidence.json"), "{");
        _store.PruneExpired();
        html = await Read();
        Assert.Contains("凭据不可用", html);
        Assert.DoesNotContain("领取后截图", html);
    }

    [Fact]
    public async Task SharingDeleteKeepsThePreviousReaderAndPublishesTheNewPage()
    {
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        var previous = await Read();
        using var reader = new StreamReader(File.Open(Index, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete));
        using var active = _store.BeginTarget("demo", "新进度", DateTimeOffset.Now);
        Assert.Contains("新进度", await Read());
        Assert.Equal(previous, await reader.ReadToEndAsync());
    }

    [Theory]
    [InlineData(FileAttributes.ReadOnly)]
    [InlineData(FileAttributes.Hidden)]
    [InlineData(FileAttributes.System)]
    public async Task ProtectedIndexRetainsItsContentsUntilTheNextRead(FileAttributes flag)
    {
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        var previous = await Read();
        var attributes = File.GetAttributes(Index);
        File.SetAttributes(Index, attributes | flag);
        using var active = _store.BeginTarget("demo", "等待发布", DateTimeOffset.Now);
        try
        {
            Assert.Equal(previous, await Read());
            Assert.True(File.GetAttributes(Index).HasFlag(flag));
            Assert.Null(await _store.GetAccountProgressPathAsync());
        }
        finally { File.SetAttributes(Index, attributes); }
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        Assert.Contains("等待发布", await Read());
    }

    [Fact]
    public async Task UnknownTempFileDoesNotPreventFirstPublishOrRecoveryAfterRemoval()
    {
        var folder = Directory.CreateDirectory(RunMonitor.ReportsRoot(_paths));
        var sentinel = Path.Combine(folder.FullName, ".index-publish.tmp");
        File.WriteAllText(sentinel, "unrelated");
        try
        {
            Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
            File.Delete(Index);
            using var active = _store.BeginTarget("demo", "新进度", DateTimeOffset.Now);
            Assert.Contains("新进度", await Read());
            Assert.Equal("unrelated", File.ReadAllText(sentinel));
        }
        finally { File.Delete(sentinel); }
    }

    [Fact]
    public async Task ContendedWriterRetainsThePageAndRetriesOnOpenAfterAnObsoleteWrite()
    {
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        var previous = await Read();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var checks = 0;
        var writer = Task.Factory.StartNew(() => RunReportWriter.WriteIndex(_paths,
            new("", "过期内容", new()), [], null, () =>
            {
                if (++checks == 1) return false;
                entered.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
                return true;
            }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
            await _store.AddAsync(Entry(Row(_time)));
            Assert.Equal(previous, await Read());
            Assert.Null(await _store.GetAccountProgressPathAsync());
        }
        finally
        {
            release.Set();
            await writer;
        }
        Assert.Equal(2, checks);
        Assert.Equal(previous, await Read());
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        Assert.Contains("测试项目", await Read());
    }

    [Fact]
    public async Task RestoringTheReportsFolderRetriesProgressOnTheFirstOpen()
    {
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        var previous = await Read();
        var reports = RunMonitor.ReportsRoot(_paths);
        var saved = Path.Combine(_root.FullName, "saved");
        var outside = _root.CreateSubdirectory("outside");
        Directory.Move(reports, saved);
        using var junction = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            WorkingDirectory = _paths.LogsDirectory,
            Arguments = @"/d /c mklink /J reports ..\outside",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        await junction.WaitForExitAsync();
        Assert.Equal(0, junction.ExitCode);
        using var active = _store.BeginTarget("demo", "等待恢复", DateTimeOffset.Now);
        try
        {
            await _store.IndexReady.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Null(await _store.GetAccountProgressPathAsync());
            Assert.Empty(outside.GetFileSystemInfos());
        }
        finally
        {
            Assert.True(File.GetAttributes(reports).HasFlag(FileAttributes.ReparsePoint));
            Assert.Equal(outside.FullName, Directory.ResolveLinkTarget(reports, true)?.FullName);
            Directory.Delete(reports);
            Directory.Move(saved, reports);
        }
        Assert.True(Directory.Exists(outside.FullName));
        Assert.Equal(previous, await Read());
        Assert.Equal(Index, await _store.GetAccountProgressPathAsync());
        Assert.Contains("等待恢复", await Read());
    }

    [Fact]
    public async Task LockedIndexPreservesPriorSnapshotAndNeverBlocksHistoryOrCleanup()
    {
        await _store.AddAsync(Entry(Row(_time)));
        var first = await Read();
        using (File.Open(Index, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await _store.AddAsync(Entry(Row(_time.AddSeconds(10), count: 2)));
            Assert.Equal(first, await Read());
            Assert.Equal(2, _store.ReadCleanupHistory().Count);
        }
        _store.PruneExpired();
        Assert.Contains("第 2 次", await Read());
        Assert.Empty(Directory.GetFiles(RunMonitor.ReportsRoot(_paths), ".index-*.tmp"));
        var many = Enumerable.Range(1, 500).Select(n => Row(_time.AddSeconds(n), count: n)).ToArray();
        await _store.AddAsync(Entry(many));
        await _store.CleanAsync(ReportRange.All, DateTimeOffset.Now);
        var empty = await Read();
        Assert.Contains("暂无运行记录", empty);
        Assert.DoesNotContain("测试项目", empty);
    }

    [Fact]
    public async Task DuplicateReportsAndAttemptIdsCannotInflateClaimsOrCounts()
    {
        var first = Claimed();
        var repeated = Row(first.AssistantStartedAt!.Value);
        repeated.EndedAt = first.EndedAt;
        repeated.ReportId = first.ReportId;
        repeated.AttemptId = first.AttemptId;
        await _store.AddAsync(Entry(first, repeated));
        var html = await Read();
        Assert.Contains("报告归属冲突", html);
        Assert.DoesNotContain("曾核实已领", html);
        Assert.Single(html.Split("<div class=\"attempt\">").Skip(1));
        _store.PruneExpired(DateTimeOffset.Now.AddDays(10));
        Assert.Contains("暂无运行记录", await Read());
    }

    [Fact]
    public async Task MutableCallerCannotChangeAnAlreadySubmittedCheckpointOrFinalIndex()
    {
        var row = Row(_time);
        var live = Entry(row);
        var saving = _store.TrySaveCheckpointAsync(live);
        row.ScriptName = "changed before return";
        Assert.True(await saving);
        Assert.Contains("测试项目", await Read());
        row.ScriptName = "final";
        await _store.AddAsync(live);
        row.ScriptName = "changed after return";
        live.Items.Clear();
        Assert.Contains("final", await Read());
        Assert.Equal("final", _store.ReadCleanupHistory().Single().Items.Single().ScriptName);
    }

    [Fact]
    public void ReplayAllowsOnlyConsistentTemplateLineEndingsWithIdenticalValues()
    {
        var directory = Path.GetDirectoryName(Claimed().ReportPath!)!;
        var replay = File.ReadAllText(Path.Combine(directory, "replay.html"));
        var manifest = JsonSerializer.Deserialize<RunEvidenceManifest>(
            File.ReadAllText(Path.Combine(directory, "evidence.json")))!;
        var start = replay.IndexOf("const evidence=", StringComparison.Ordinal);
        var end = replay.IndexOf(";const ticks=", StringComparison.Ordinal);
        var other = replay[..start].ReplaceLineEndings("\n") + replay[start..end] +
            replay[end..].ReplaceLineEndings("\n");
        Assert.NotEqual(replay, other);
        Assert.True(RunEvidenceWriter.ReplayMatches(manifest, replay));
        Assert.True(RunEvidenceWriter.ReplayMatches(manifest, other));
        foreach (var changed in new[]
        {
            replay.Replace("html>\r\n<html", "html>\n<html"),
            replay.Replace("html>\r\n<html", "html>\r<html"),
            replay.Replace("00001-game.jpg", "00003-game.jpg"),
            replay.Replace("Demo", "DEMO"), replay + " ", other + "<script>alert(1)</script>"
        })
            Assert.False(RunEvidenceWriter.ReplayMatches(manifest, changed));
        if (Environment.NewLine == "\r\n")
            Assert.False(RunEvidenceWriter.ReplayMatches(manifest, other.ReplaceLineEndings("\n")));
    }
}

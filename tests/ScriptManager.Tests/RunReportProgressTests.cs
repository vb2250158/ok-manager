using System.IO.Pipes;
using System.Text.Json;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class RunReportProgressTests : IAsyncLifetime
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ok-progress-");
    private readonly DateTimeOffset _when = DateTimeOffset.Now.AddMinutes(-3);
    private readonly AppPaths _paths;
    private readonly RunHistoryStoreService _store;
    private string Index => Path.Combine(RunMonitor.ReportsRoot(_paths), "index.html");

    public RunReportProgressTests()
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

    private async Task<string> Read()
    {
        await _store.IndexReady.WaitAsync(TimeSpan.FromSeconds(10));
        return File.ReadAllText(Index);
    }

    private DailyAttemptScope Scope(string? account) =>
        new("demo", "private-task", "private-device", account, DailyResetSchedule.GetLogicalDate(_when, 4), 4);

    [Fact]
    public async Task SingleTargetOnlyAdvancesOnThisDispatchReceiptAndNeverWritesHistory()
    {
        Assert.False(File.Exists(Index));
        var original = new ScriptManifest { Id = "demo" }.ForOfficialClient();
        using var target = _store.BeginTarget("demo", "测试项目", _when);
        var copy = target.Observe(original, Scope("private-first"));
        Assert.True(copy.RequiresOfficialClient);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(copy));
        Assert.Null(original.AssistantStarted);
        Assert.Null(original.DispatchScope);
        Assert.Equal(Scope("private-first"), copy.DispatchScope);
        Assert.Null(target.Observe(original, Scope("another")).AssistantStarted);
        target.Verifying();
        copy.AssistantStarted!(_when.AddTicks(-1));
        copy.AssistantStarted!(DateTimeOffset.Now.AddHours(1));
        var html = await Read();
        Assert.Contains("生成时正在进行", html);
        Assert.Contains("准备中", html);
        Assert.Contains("目标账号 1", html);
        Assert.DoesNotContain("助手已启动", html);
        Assert.DoesNotContain("核验中", html);
        Assert.DoesNotContain("第 1 次", html);
        var started = _when.AddSeconds(4);
        copy.AssistantStarted!(started);
        html = await Read();
        Assert.Contains("助手已启动", html);
        Assert.Contains(started.ToString("O"), html);
        target.Verifying();
        copy.AssistantStarted!(_when.AddSeconds(5));
        html = await Read();
        Assert.Contains("核验中", html);
        Assert.DoesNotContain("助手已启动", html);
        target.Dispose();
        copy.AssistantStarted!(_when.AddSeconds(6));
        Assert.DoesNotContain("生成时正在进行", await Read());
        Assert.False(File.Exists(_store.HistoryFilePath));
        Assert.Empty(_store.Load());
    }

    [Fact]
    public async Task ConcurrentTargetsRemainSeparateAndNeverExposeAnAccountOrOpenExternalContent()
    {
        var original = new ScriptManifest { Id = "demo" };
        using var first = _store.BeginTarget("demo", "private-one", _when);
        using var second = _store.BeginTarget("demo", "<script>unsafe</script>", _when);
        using var batch = _store.BeginTarget("demo", "user@example.invalid", _when);
        var a = first.Observe(original, Scope("private-one"));
        var b = second.Observe(original, Scope("private-two"));
        var c = batch.Observe(original, Scope(null));
        await Task.WhenAll(Task.Run(() => a.AssistantStarted!(_when)),
            Task.Run(() => b.AssistantStarted!(_when)), Task.Run(() => c.AssistantStarted!(_when)));
        first.Verifying();
        var html = await Read();
        Assert.Contains("目标账号 1", html);
        Assert.Contains("目标账号 2", html);
        Assert.Contains("角色未核实", html);
        Assert.Equal(2, html.Split("助手已启动").Length - 1);
        Assert.Single(html.Split("核验中").Skip(1));
        Assert.Contains("default-src 'none'", html);
        Assert.Contains("&lt;script&gt;", html);
        foreach (var value in new[] { "private-", "user@", "<script", "https://", "目标账号 3", "曾核实已领" })
            Assert.DoesNotContain(value, html);

        first.Dispose();
        batch.Dispose();
        using var retry = _store.BeginTarget("demo", "重试", _when);
        retry.Observe(original, Scope("private-two"));
        a.AssistantStarted!(DateTimeOffset.Now);
        html = await Read();
        Assert.DoesNotContain("核验中", html);
        Assert.Single(html.Split("助手已启动").Skip(1));
        Assert.Single(html.Split("准备中").Skip(1));
        Assert.Equal(2, html.Split("目标账号 1").Length - 1);
    }

    [Fact]
    public async Task NativeAccountAndCustomProjectNamesStayPrivateFromPreparationThroughHistory()
    {
        const string key = "ABCDEFABCDEFABCD";
        const string customName = "personal-project";
        var native = new ScriptManifest { Id = March7thQueueArguments.ScriptId, Name = "三月七 " + key.ToLowerInvariant() };
        var local = new ScriptManifest { Id = "custom-local", Name = customName, Source = new() { Type = DownloadSourceType.Custom } };
        void Check(string html)
        {
            Assert.DoesNotContain(key, html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(customName, html);
            Assert.Contains("自定义项目", html);
            Assert.Contains("匿名项目", html);
        }
        using var first = _store.BeginTarget(native, _when, key);
        using var second = _store.BeginTarget(local, _when, null);
        Check(await Read());
        var scope = DailyAttemptPolicy.Resolve(_paths, native.Id, null, "desktop:MainDesktop", key, 4, _when);
        Assert.Equal(key, scope.AccountKey);
        first.Observe(native, scope).AssistantStarted!(_when);
        second.Observe(local, Scope(null) with { ScriptId = local.Id }).AssistantStarted!(_when);
        var html = await Read();
        Check(html);
        Assert.Single(html.Split("目标账号 1").Skip(1));
        Assert.Single(html.Split("角色未核实").Skip(1));
        first.Verifying();
        Check(await Read());
        first.Dispose();
        second.Dispose();
        await _store.AddAsync(new RunHistoryEntry
        {
            StartedAt = _when, EndedAt = _when,
            Items = [
                new() { ScriptId = native.Id, ScriptName = native.Name, StartedAt = _when, EndedAt = _when, March7thAccountKey = key },
                new() { ScriptId = local.Id, ScriptName = local.Name, StartedAt = _when, EndedAt = _when }
            ]
        });
        html = await Read();
        Check(html);
        Assert.DoesNotContain("生成时正在进行", html);
    }

    [Fact]
    public async Task KnownCustomGamesUsePublicTitlesAndOtherProjectsKeepDistinctLabelsAcrossRestarts()
    {
        ScriptManifest Project(string id) => new() { Id = id, Name = "private-alias", Source = new() { Type = DownloadSourceType.Custom } };
        var official = Project("custom-ok-nikke-cn");
        var a = Project("custom-private-a");
        var b = Project("custom-private-b");
        using var first = _store.BeginTarget(official, _when, null);
        using var second = _store.BeginTarget(a, _when, null);
        using var third = _store.BeginTarget(b, _when, null);
        var html = await Read();
        Assert.Contains("胜利女神：新的希望", html);
        Assert.DoesNotContain("private-", html);
        var ids = System.Text.RegularExpressions.Regex.Matches(html, "自定义项目 [A-F0-9]{8}")
            .Select(match => match.Value).Distinct().ToArray();
        Assert.Equal(2, ids.Length);
        first.Dispose();
        second.Dispose();
        third.Dispose();
        await _store.AddAsync(new RunHistoryEntry
        {
            StartedAt = _when, EndedAt = _when,
            Items = new[] { b, official, a }.Select(p => new RunHistoryItem
            {
                ScriptId = p.Id.ToUpperInvariant(), ScriptName = p.Name, StartedAt = _when, EndedAt = _when
            }).ToList()
        });
        await _store.IndexReady;
        var fresh = new RunHistoryStoreService(_paths);
        fresh.PruneExpired();
        await fresh.IndexReady;
        html = File.ReadAllText(Index);
        Assert.Contains("胜利女神：新的希望", html);
        Assert.DoesNotContain("private-", html, StringComparison.OrdinalIgnoreCase);
        Assert.All(ids, id => Assert.Contains(id, html));
    }

    [Fact]
    public async Task CancellingARotationDoesNotPromoteOrRemoveTheOtherTarget()
    {
        var manifest = new ScriptManifest { Id = March7thQueueArguments.ScriptId, Name = "三月七" };
        var rotation = DailyAttemptPolicy.Resolve(_paths, manifest.Id, null, "desktop:MainDesktop",
            March7thQueueArguments.All, 4, _when);
        Assert.Null(rotation.AccountKey);
        using var other = _store.BeginTarget("demo", "并发项目", _when);
        using var target = _store.BeginTarget(manifest, _when, March7thQueueArguments.All);
        using var cancel = new CancellationTokenSource();
        using var stop = cancel.Token.Register(target.Dispose);
        var copy = target.Observe(manifest, rotation);
        copy.AssistantStarted!(_when);
        var html = await Read();
        Assert.Equal(2, html.Split("角色未核实").Length - 1);
        Assert.DoesNotContain("目标账号", html);
        Assert.Single(html.Split("助手已启动").Skip(1));
        cancel.Cancel();
        copy.AssistantStarted!(_when);
        target.Verifying();
        void Interrupt()
        {
            using var interrupted = _store.BeginTarget("demo", "异常退出", _when);
            throw new IOException();
        }
        Assert.Throws<IOException>(Interrupt);
        html = await Read();
        Assert.Single(html.Split("准备中").Skip(1));
        Assert.Contains("并发项目", html);
        Assert.DoesNotContain("三月七", html);
        Assert.DoesNotContain("异常退出", html);
        Assert.DoesNotContain("核验中", html);
        Assert.DoesNotContain("曾核实已领", html);
        Assert.False(File.Exists(_store.HistoryFilePath));
    }

    [Fact]
    public async Task ReopeningAnInterruptedFirstAttemptClearsTheSnapshotEvenWithoutHistory()
    {
        using var target = _store.BeginTarget("demo", "中断", _when);
        var old = await Read();
        Assert.Contains("生成于", old);
        Assert.Contains(_when.ToString("O"), old);
        using (File.Open(Index, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            target.Dispose();
            Assert.Equal(old, await Read());
        }
        var fresh = new RunHistoryStoreService(_paths);
        fresh.PruneExpired();
        await fresh.IndexReady;
        Assert.DoesNotContain("中断", File.ReadAllText(Index));
        Assert.False(File.Exists(fresh.HistoryFilePath));
    }

    [Fact]
    public async Task MainDesktopReportsTheRealStartAndObserverErrorsCannotFailTheProcess()
    {
        using var logs = new LogHubService(_paths);
        using var runner = new MainDesktopScriptRunner(_paths, logs, new Win32ProcessJobFactory());
        var manifest = new ScriptManifest
        {
            Id = "demo", Name = "demo", Executable = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = "/d /c exit 0", InstallDirectory = _root.FullName
        };
        using var target = _store.BeginTarget("demo", "项目", _when);
        var result = await runner.RunAsync(target.Observe(manifest, Scope(null)));
        Assert.Equal(0, result.ExitCode);
        Assert.Contains(result.AssistantStartedAt!.Value.ToLocalTime().ToString("O"), await Read());
        target.Dispose();
        var next = await runner.RunAsync(manifest.WithStartReceipt(_ => throw new IOException()));
        Assert.Equal(RunHistoryItemStatus.Succeeded, next.GetHistoryStatus());
        Assert.DoesNotContain("助手已启动", await Read());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChildSessionUsesTheAgentReceiptEvenWhenReportsAreDisabled(bool hasTime)
    {
        using var logs = new LogHubService(_paths);
        using var host = new ChildSessionPipeHost(logs);
        host.StartListening("OKManager.TestProgress." + Guid.NewGuid().ToString("N"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var pipe = new NamedPipeClientStream(".", host.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe);
        await using var writer = new StreamWriter(pipe) { AutoFlush = true };
        Assert.NotNull(await reader.ReadLineAsync(timeout.Token));
        using var target = _store.BeginTarget("demo", "子会话", _when);
        var copy = target.Observe(new ScriptManifest { Id = "demo" }, Scope("private-key"));
        var result = host.RunScriptAsync(copy, "unused.exe", "", _root.FullName, timeout.Token);
        var command = await reader.ReadLineAsync(timeout.Token);
        Assert.DoesNotContain("private-key", command);
        Assert.DoesNotContain("AssistantStarted\"", command);
        Assert.Contains("准备中", await Read());
        await writer.WriteLineAsync(new AgentMessage
        {
            Type = AgentMessageType.ScriptStarted, ScriptId = "demo", AssistantStartedAt = hasTime ? _when : null
        }.SerializeLine());
        await writer.WriteLineAsync(new AgentMessage
        {
            Type = AgentMessageType.ScriptExited, ScriptId = "demo", ExitCode = 1
        }.SerializeLine());
        Assert.Equal(1, (await result.WaitAsync(timeout.Token)).ExitCode);
        Assert.Equal(hasTime, (await Read()).Contains("助手已启动"));
    }

    private static AppState TimedState() => new()
    {
        QueueAutoRunMode = QueueAutoRunMode.Scheduled,
        LastAutoQueueRunLogicalDate = "2026-12-25",
        Scheduling = new()
        {
            AdvancedMode = true,
            Groups = [new()
            {
                Name = "private-plan", Mode = PlanMode.Timeline, Times = [new()
                {
                    Time = "05:00", LastFiredSlot = "2026-12-25T05:00",
                    Tasks = new PlanTasks { Projects = { ["private-id"] = "private-task" } }
                }]
            }]
        }
    };

    [Fact]
    public async Task HiddenPlansNeverDescribeTheSimpleQueueInTheIndex()
    {
        var state = TimedState();
        state.Scheduling.AdvancedMode = false;
        state.Scheduling.SimpleTime = new() { Enabled = false, Time = "" };
        _store.ObserveSchedule(state);
        Assert.Contains("无启用时段", await Read());
        state.Scheduling.SimpleTime = new() { Time = "04:00" };
        _store.ObserveSchedule(state);
        Assert.Contains("时段未选项目", await Read());
        state.AddedProjectIds.Add("live");
        state.Scripts["live"] = new() { QueueTask = "daily" };
        _store.ObserveSchedule(state);
        Assert.Contains("时段已启用", await Read());
    }

    [Fact]
    public async Task TimedModeDoesNotInferDispatchFromClockEditsOrOtherStartupModes()
    {
        var state = TimedState();
        var time = state.Scheduling.Groups[0].Times[0];
        foreach (var mode in new[] { QueueAutoRunMode.Never, QueueAutoRunMode.ImmediateOnStart })
        {
            state.QueueAutoRunMode = mode;
            _store.ObserveSchedule(state);
            Assert.Contains("定时模式未开启", await Read());
        }
        state.QueueAutoRunMode = QueueAutoRunMode.Scheduled;
        time.Enabled = false;
        _store.ObserveSchedule(state);
        Assert.Contains("无启用时段", await Read());
        time.Enabled = true;
        time.Tasks.Projects.Clear();
        _store.ObserveSchedule(state);
        Assert.Contains("时段未选项目", await Read());
        time.Tasks.Projects.Add("private-id", "private-task");
        _store.ObserveSchedule(state);
        var html = await Read();
        Assert.Contains("时段已启用", html);
        Assert.Contains("本次启动后暂无时段记录", html);
        foreach (var key in new[] { "private-", "2026-12-25T05:00", "未派发", "已请求派发", "助手已启动" })
            Assert.DoesNotContain(key, html);
        state.Scheduling = null!;
        _store.ObserveSchedule(state);
        Assert.Contains("定时状态未知", await Read());
        Assert.False(File.Exists(_store.HistoryFilePath));
    }

    [Theory]
    [InlineData(ScheduleDecision.Busy, "队列忙，未派发")]
    [InlineData(ScheduleDecision.NoProjects, "无可用项目，未派发")]
    [InlineData(ScheduleDecision.SucceededToday, "当天已有队列成功记录，未派发")]
    [InlineData(ScheduleDecision.SucceededForPlan, "计划日或当前游戏日已有队列成功记录，未派发")]
    [InlineData(ScheduleDecision.Requested, "已请求派发")]
    public async Task ADispatchDecisionIsNotAReceiptAndDoesNotOutliveTheProcess(ScheduleDecision decision, string label)
    {
        var state = TimedState();
        var slot = new DateTime(2026, 12, 25, 5, 0, 0);
        _store.ObserveSchedule(state, (slot, decision));
        var html = await Read();
        Assert.Contains("本次启动后最近时段", html);
        Assert.Contains("2026-12-25T05:00", html);
        Assert.Contains(label, html);
        foreach (var key in new[] { "private-", "助手已启动", "曾核实已领", "生成时正在进行" })
            Assert.DoesNotContain(key, html);

        using (var manual = _store.BeginTarget("demo", "手动项目", _when))
        {
            manual.Observe(new ScriptManifest { Id = "demo" }, Scope(null)).AssistantStarted!(_when);
            html = await Read();
            Assert.Contains(label, html);
            Assert.Contains("助手已启动", html);
            Assert.Single(html.Split("助手已启动").Skip(1));
        }
        state.QueueAutoRunMode = QueueAutoRunMode.Never;
        _store.ObserveSchedule(state);
        html = await Read();
        Assert.Contains("定时模式未开启", html);
        Assert.Contains(label, html);
        Assert.DoesNotContain("助手已启动", html);
        var fresh = new RunHistoryStoreService(_paths);
        fresh.PruneExpired();
        fresh.ObserveSchedule(state);
        await fresh.IndexReady;
        html = File.ReadAllText(Index);
        Assert.Contains("本次启动后暂无时段记录", html);
        Assert.DoesNotContain(label, html);
        Assert.False(File.Exists(_store.HistoryFilePath));
    }

    [Fact]
    public async Task LateSlotAndHistoryRefreshCannotReplaceANewerDecision()
    {
        var state = TimedState();
        var slot = new DateTime(2026, 12, 25, 5, 0, 0);
        await _store.AddAsync(new RunHistoryEntry
        {
            StartedAt = _when, EndedAt = _when,
            Items = [new() { ScriptId = "demo", ScriptName = "较早记录", StartedAt = _when, EndedAt = _when }]
        });
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() =>
            _store.ObserveSchedule(state, (slot.AddMinutes(-i), i == 0 ? ScheduleDecision.Busy : ScheduleDecision.Requested)))));
        await _store.CleanAsync(ReportRange.All, _when);
        _store.ObserveSchedule(state, (slot.AddMinutes(-1), ScheduleDecision.Requested));
        var html = await Read();
        Assert.Contains("队列忙，未派发", html);
        Assert.Contains("2026-12-25T05:00", html);
        foreach (var key in new[] { "已请求派发", "较早记录", "private-" }) Assert.DoesNotContain(key, html);
        Assert.Empty(_store.Load());
    }

    [Fact]
    public async Task LockedSchedulePageKeepsPriorSnapshotUntilNextProgressEvent()
    {
        var state = TimedState();
        _store.ObserveSchedule(state);
        var old = await Read();
        using (File.Open(Index, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            _store.ObserveSchedule(state, (new DateTime(2026, 12, 25, 5, 0, 0), ScheduleDecision.Requested));
            Assert.Equal(old, await Read());
        }
        using var manual = _store.BeginTarget("demo", "普通任务", _when);
        var html = await Read();
        Assert.Contains("已请求派发", html);
        Assert.Contains("准备中", html);
        Assert.DoesNotContain("助手已启动", html);
        Assert.False(File.Exists(_store.HistoryFilePath));
    }
}

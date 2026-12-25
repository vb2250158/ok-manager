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
}

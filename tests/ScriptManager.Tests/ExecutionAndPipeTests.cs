using System.Diagnostics;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class ExecutionAndPipeTests : IDisposable
{
    private readonly string _tempRoot;

    public ExecutionAndPipeTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerExecTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Theory]
    [InlineData("ScriptManager.App.exe", "ScriptManager.Agent.exe")]
    [InlineData("ScriptManager.App.Compat.exe", "ScriptManager.Agent.Compat.exe")]
    [InlineData("dotnet.exe", "ScriptManager.Agent.exe")]
    public void PublishedAgentMatchesTheRunningHost(string app, string expected)
    {
        var exe = Path.Combine(_tempRoot, app);
        foreach (var name in new[] { "ScriptManager.Agent.exe", "ScriptManager.Agent.Compat.exe" })
            File.WriteAllText(Path.Combine(_tempRoot, name), "");
        Assert.Equal(Path.Combine(_tempRoot, "agent", "ScriptManager.Agent.exe"),
            new AppPaths(_tempRoot, exe).AgentExecutablePath);
        File.WriteAllText(Path.Combine(_tempRoot, "ScriptManager.Agent.dll"), "");
        Assert.Equal(Path.Combine(_tempRoot, expected), new AppPaths(_tempRoot, exe).AgentExecutablePath);
    }

    [Fact]
    public async Task JobObject_TerminatesEntireProcessTreeOnDispose()
    {
        using var job = new JobObject();
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c ping -n 30 127.0.0.1 >nul",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        job.AssignProcess(proc);
        Assert.False(proc.HasExited);

        job.Dispose();

        await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(proc.HasExited);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(new DateTime(2027, 1, 2, 3, 50, 0, DateTimeKind.Local));
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    [Fact]
    public async Task LaunchWaitExpiresLocallyWithoutStoppingQueueOrUsingTheUpdatedClockAsAuthority()
    {
        var clock = new Clock();
        var day = new ProjectGameDay(new(2027, 1, 1), 4, clock);
        using var queue = new CancellationTokenSource();
        await Assert.ThrowsAsync<InvalidOperationException>(() => day.PrepareAsync(_ =>
        {
            clock.Now = clock.Now.AddMinutes(11);
            return Task.FromResult(1);
        }, queue.Token));
        Assert.False(queue.IsCancellationRequested);
        clock.Now = clock.Now.AddMinutes(-1).AddMilliseconds(-50);
        Assert.Throws<InvalidOperationException>(() => day.Check());
        day = new ProjectGameDay(new(2027, 1, 1), 4, clock);
        await Assert.ThrowsAsync<InvalidOperationException>(() => day.PrepareAsync(async token =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            return 1;
        }, queue.Token));
        Assert.False(queue.IsCancellationRequested);
        queue.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => day.PrepareAsync(_ => Task.FromResult(1), queue.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckTheClockBeforeStartAndLeaveAnInFlightHelperAlone(bool alreadyStarted)
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var runner = new MainDesktopScriptRunner(paths, logs, new Win32ProcessJobFactory());
        var clock = new Clock();
        var day = new ProjectGameDay(new(2027, 1, 1), 4, clock);
        var manifest = new ScriptManifest
        {
            Id = "echo-test", Executable = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = "/d /c echo finished>proof.txt", WorkingDirectory = _tempRoot, InstallDirectory = _tempRoot
        };
        var observed = false;
        var copy = manifest.ForGameDay(day).WithStartReceipt(_ =>
        {
            observed = true;
            if (alreadyStarted) clock.Now = clock.Now.AddMinutes(11);
        });
        Assert.Null(manifest.RequestedDay);
        logs.EntryLogged += entry =>
        {
            if (!alreadyStarted && entry.Message.StartsWith("在主桌面启动")) clock.Now = clock.Now.AddMinutes(11);
        };
        var result = await runner.RunAsync(copy);
        Assert.Equal(alreadyStarted, observed);
        Assert.Equal(alreadyStarted, result.AssistantStartedAt.HasValue);
        Assert.Equal(!alreadyStarted, result.StoppedBeforeDesktopStart);
        Assert.Equal(alreadyStarted ? 0 : -1, result.ExitCode);
        Assert.Equal(alreadyStarted, File.Exists(Path.Combine(_tempRoot, "proof.txt")));
        Assert.False(result.WasCancelled);
        Assert.False(runner.IsRunning(manifest.Id));
        Assert.Equal(0, (await runner.RunAsync(manifest)).ExitCode);
    }

    [Fact]
    public async Task MainDesktopRunner_StartFailureDoesNotProveTheHelperWasNeverRequested()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var runner = new MainDesktopScriptRunner(paths, logs, new Win32ProcessJobFactory());
        var exe = Path.Combine(_tempRoot, "not-executable.exe");
        var manifest = new ScriptManifest
        {
            Id = "bad-image", Executable = exe, WorkingDirectory = _tempRoot, InstallDirectory = _tempRoot
        };
        Assert.True((await runner.RunAsync(manifest)).StoppedBeforeDesktopStart);
        File.WriteAllText(exe, "invalid executable");
        var rejected = await runner.RunAsync(manifest);
        Assert.True(rejected.PreflightFailed);
        Assert.Null(rejected.AssistantStartedAt);
        Assert.False(rejected.DesktopStartNotAttempted);
        var cancelled = await runner.RunAsync(manifest, cancellationToken: new CancellationToken(true));
        Assert.True(cancelled.WasCancelled);
        Assert.False(cancelled.DesktopStartNotAttempted);
    }

    [Fact]
    public async Task MainDesktopRunner_StreamsLogsAndPersistsToFile()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var runner = new MainDesktopScriptRunner(paths, logs, new Win32ProcessJobFactory());

        // stdout and stderr handlers can publish concurrently.
        var captured = new System.Collections.Concurrent.ConcurrentQueue<LogEntry>();
        logs.EntryLogged += captured.Enqueue;

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var manifest = new ScriptManifest
        {
            Id = "echo-test",
            Name = "Echo Test",
            Executable = cmdPath,
            Arguments = "/c echo hello-stdout && echo hello-stderr 1>&2",
            InstallDirectory = _tempRoot
        };

        var result = await runner.RunAsync(manifest);

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.WasCancelled);
        Assert.Contains(captured, e => e.ScriptId == "echo-test" && e.Level == LogLevelKind.StdOut && e.Message.Contains("hello-stdout"));
        Assert.Contains(captured, e => e.ScriptId == "echo-test" && e.Level == LogLevelKind.StdErr && e.Message.Contains("hello-stderr"));

        var logFile = logs.GetLogFilePath("echo-test");
        Assert.True(File.Exists(logFile));
        var content = await File.ReadAllTextAsync(logFile);
        Assert.Contains("hello-stdout", content);
    }

    [Fact]
    public async Task ChildSessionPipeHost_CommunicatesWithRealAgentProcess()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var pipeHost = new ChildSessionPipeHost(logs);

        var pipeName = "OKManager.TestPipe." + Guid.NewGuid().ToString("N");
        pipeHost.StartListening(pipeName);

        // The project reference puts the matching host and DLL beside this test assembly,
        // including isolated builds. A fallback to another configuration could test stale code.
        var agentExe = Path.Combine(AppContext.BaseDirectory, "ScriptManager.Agent.exe");
        Assert.True(File.Exists(agentExe), $"Expected built agent at {agentExe}");

        // stdout and stderr handlers can publish concurrently.
        var captured = new System.Collections.Concurrent.ConcurrentQueue<LogEntry>();
        logs.EntryLogged += captured.Enqueue;

        using var agentProc = Process.Start(new ProcessStartInfo
        {
            FileName = agentExe,
            Arguments = $"--pipe \"{pipeName}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        try
        {
            var connected = await pipeHost.WaitForAgentAsync(TimeSpan.FromSeconds(10));
            Assert.True(connected, "Agent failed to connect to Named Pipe.");

            var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var manifest = new ScriptManifest
            {
                Id = "pipe-script",
                Name = "Pipe Script",
                Executable = cmdPath,
                SupportsChildSession = true
            };

            var runResult = await pipeHost.RunScriptAsync(
                manifest,
                cmdPath,
                "/c echo hello-over-named-pipe",
                _tempRoot);

            Assert.Equal(0, runResult.ExitCode);
            Assert.False(runResult.WasCancelled);
            Assert.Contains(captured, e => e.ScriptId == "pipe-script" && e.Message.Contains("hello-over-named-pipe"));

            await pipeHost.ShutdownAgentAsync();
            await agentProc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(agentProc.HasExited);
        }
        finally
        {
            if (!agentProc.HasExited)
            {
                agentProc.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact]
    public async Task ChildSessionRunner_ReturnsCancelled_WhenLoginPromptIsCancelled()
    {
        var paths = new AppPaths(_tempRoot);
        using var logs = new LogHubService(paths);
        using var pipeHost = new ChildSessionPipeHost(logs);
        var runner = new ChildSessionScriptRunner(paths, logs, pipeHost, new CancelledLoginController());

        var cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var manifest = new ScriptManifest
        {
            Id = "cancelled-login-test",
            Name = "Cancelled Login Test",
            Executable = cmdPath,
            SupportsChildSession = true
        };

        var result = await runner.RunAsync(manifest);

        Assert.True(result.WasCancelled);
        Assert.Equal(-1, result.ExitCode);
        Assert.Equal("已取消 Windows 子会话登录。", result.ErrorMessage);
    }

    private sealed class CancelledLoginController : IChildSessionController
    {
        public ChildSessionConnectionState ConnectionState => ChildSessionConnectionState.Disconnected;
        public bool IsAgentConnected => false;
        public Task EnsureConnectedWithAgentAsync(CancellationToken cancellationToken = default)
            => Task.FromException(new OperationCanceledException("已取消 Windows 子会话登录。"));
        public Task DisconnectAsync() => Task.CompletedTask;
    }

    [Fact]
    public void ChildSessionEnvironmentService_ReportsStatusWithoutThrowing()
    {
        var env = new ChildSessionEnvironmentService().CheckEnvironment();
        Assert.True(env.IsWindows64Bit);
        Assert.False(string.IsNullOrWhiteSpace(env.TermServiceStatus));
        Assert.False(string.IsNullOrWhiteSpace(env.ScheduleServiceStatus));
    }

    [Fact]
    public void ShortcutMessage_SurvivesThePipe()
    {
        var line = new AgentMessage { Type = AgentMessageType.SendShortcut, Shortcut = ChildSessionShortcuts.WindowSwitcher }.SerializeLine();
        var back = AgentMessage.DeserializeLine(line);

        Assert.NotNull(back);
        Assert.Equal(AgentMessageType.SendShortcut, back!.Type);
        Assert.Equal(ChildSessionShortcuts.WindowSwitcher, back.Shortcut);
        Assert.DoesNotContain('\n', line);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

using System.Collections.Concurrent;
using System.Diagnostics;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class MainDesktopStopTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ScriptStop_" + Guid.NewGuid().ToString("N"));
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    // Hold one real job termination open while cancellation unwinds the wait and a second
    // stop arrives. The old callback, catch and StopAsync all tried to close the same job.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyOneStopOwnsTheJobAndTheNextRunIsIndependent(bool cancelToken)
    {
        using var cts = new CancellationTokenSource();
        var paths = new AppPaths(_root);
        using var logs = new LogHubService(paths);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var warnings = new ConcurrentQueue<string>();
        logs.EntryLogged += e =>
        {
            if (e.Message == "ready") ready.TrySetResult();
            if (e.Message.StartsWith("Termination cleanup note:")) warnings.Enqueue(e.Message);
        };
        var first = new ProbeJob { PauseTermination = true };
        var other = new ProbeJob();
        var next = new ProbeJob();
        using var runner = new MainDesktopScriptRunner(paths, logs, new JobFactory(first, other, next));
        var item = Helper("one");
        var run = runner.RunAsync(item, cancellationToken: cts.Token);
        await ready.Task.WaitAsync(Limit);
        var stop = Task.Run(async () =>
        {
            if (cancelToken) cts.Cancel();
            else await runner.StopAsync(item.Id);
        });
        try
        {
            await first.InTermination.Task.WaitAsync(Limit);
            await Task.Run(() => runner.StopAsync(item.Id)).WaitAsync(Limit);
            var otherResult = await runner.RunAsync(Helper("two", quick: true)).WaitAsync(Limit);
            Assert.Equal(0, otherResult.ExitCode);
            Assert.False(otherResult.WasCancelled);
            Assert.Equal(0, other.Terminations);
            Assert.Equal(1, other.Disposals);
        }
        finally
        {
            first.Release.TrySetResult();
        }
        await stop.WaitAsync(Limit);
        var result = await run.WaitAsync(Limit);
        Assert.True(result.WasCancelled);
        Assert.Equal(-1, result.ExitCode);
        Assert.Equal(RunHistoryItemStatus.Cancelled, result.GetHistoryStatus());
        Assert.False(runner.IsRunning(item.Id));
        Assert.Equal(1, first.Terminations);
        Assert.Equal(1, first.Disposals);
        Assert.Empty(warnings);
        await runner.StopAsync(item.Id);
        var restarted = await runner.RunAsync(Helper(item.Id, quick: true)).WaitAsync(Limit);
        Assert.Equal(0, restarted.ExitCode);
        Assert.False(restarted.WasCancelled);
        Assert.Equal(0, next.Terminations);
        Assert.Equal(1, next.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDuringAssignmentIsObservedBeforeWaitingForExit(bool shutdown)
    {
        using var cts = new CancellationTokenSource();
        var paths = new AppPaths(_root);
        using var logs = new LogHubService(paths);
        var job = new ProbeJob();
        using var runner = new MainDesktopScriptRunner(paths, logs, new JobFactory(job));
        job.OnAssigned = shutdown ? runner.Dispose : cts.Cancel;
        var result = await runner.RunAsync(Helper("early"), cancellationToken: cts.Token).WaitAsync(Limit);
        Assert.True(result.WasCancelled);
        Assert.Equal(-1, result.ExitCode);
        Assert.Equal(RunHistoryItemStatus.Cancelled, result.GetHistoryStatus());
        Assert.Equal(1, job.Terminations);
        Assert.Equal(1, job.Disposals);
    }

    [Fact]
    public async Task StopAllDoesNotRetargetAReplacementRun()
    {
        var paths = new AppPaths(_root);
        using var logs = new LogHubService(paths);
        var jobs = new[] { new ProbeJob { PauseTermination = true }, new ProbeJob { PauseTermination = true } };
        var next = new ProbeJob();
        using var runner = new MainDesktopScriptRunner(paths, logs, new JobFactory(jobs[0], jobs[1], next));
        var items = new[] { Helper("left"), Helper("right") };
        var runs = items.Select(item => runner.RunAsync(item)).ToArray();
        var stopAll = Task.Run(() => runner.StopAllAsync());
        Task<ScriptRunResult> replacement;
        using var stopNext = new CancellationTokenSource();
        try
        {
            var first = await Task.WhenAny(jobs.Select(j => j.InTermination.Task)).WaitAsync(Limit);
            int other = first == jobs[0].InTermination.Task ? 1 : 0;
            jobs[other].Release.TrySetResult();
            await runner.StopAsync(items[other].Id);
            Assert.True((await runs[other].WaitAsync(Limit)).WasCancelled);
            replacement = runner.RunAsync(items[other], cancellationToken: stopNext.Token);
        }
        finally
        {
            foreach (var job in jobs) job.Release.TrySetResult();
        }
        await stopAll.WaitAsync(Limit);
        await Task.WhenAll(runs).WaitAsync(Limit);
        var stoppedByOldRequest = next.Terminations;
        stopNext.Cancel();
        Assert.True((await replacement.WaitAsync(Limit)).WasCancelled);
        Assert.Equal(0, stoppedByOldRequest);
        Assert.Equal(1, next.Terminations);
    }

    [Fact]
    public async Task OldFinallyCannotRemoveAnotherInstanceWithTheSameId()
    {
        var paths = new AppPaths(_root);
        using var logs = new LogHubService(paths);
        var old = new ProbeJob();
        using var runner = new MainDesktopScriptRunner(paths, logs, new JobFactory(old, new ProbeJob()));
        using var stopNext = new CancellationTokenSource();
        var item = Helper("same");
        Task<ScriptRunResult>? replacement = null;
        old.OnAssigned = () =>
        {
            runner.Dispose();
            replacement = runner.RunAsync(item, cancellationToken: stopNext.Token);
        };
        var previous = await runner.RunAsync(item).WaitAsync(Limit);
        var stillTracked = runner.IsRunning(item.Id);
        stopNext.Cancel();
        Assert.NotNull(replacement);
        Assert.True((await replacement.WaitAsync(Limit)).WasCancelled);
        Assert.True(previous.WasCancelled);
        Assert.True(stillTracked);
    }

    [Fact]
    public async Task FailedAssignmentReleasesTheEmptyJobAndAllowsNormalExit()
    {
        var paths = new AppPaths(_root);
        using var logs = new LogHubService(paths);
        var job = new ProbeJob { RejectAssignment = true };
        using var runner = new MainDesktopScriptRunner(paths, logs, new JobFactory(job));
        var result = await runner.RunAsync(Helper("fallback", quick: true)).WaitAsync(Limit);
        Assert.Equal(RunHistoryItemStatus.Succeeded, result.GetHistoryStatus());
        Assert.Equal(0, job.Terminations);
        Assert.Equal(1, job.Disposals);
    }

    private ScriptManifest Helper(string id, bool quick = false) => new()
    {
        Id = id, Name = id, InstallDirectory = _root,
        Executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
        Arguments = "-NoProfile -NonInteractive -Command " + (quick ? "exit 0" : "\"Write-Output ready; Start-Sleep -Seconds 30\"")
    };

    private sealed class JobFactory(params ProbeJob[] jobs) : IProcessJobFactory
    {
        private int _next;
        public IProcessJob CreateKillOnCloseJob(string? name = null) => jobs[_next++];
    }

    private sealed class ProbeJob : IProcessJob
    {
        private readonly JobObject _job = new();
        public bool PauseTermination { get; init; }
        public bool RejectAssignment { get; init; }
        public Action? OnAssigned { get; set; }
        public readonly TaskCompletionSource InTermination = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Terminations;
        public int Disposals;

        public void AssignProcess(Process process)
        {
            if (RejectAssignment) throw new InvalidOperationException("Simulate failed job assignment.");
            _job.AssignProcess(process);
            OnAssigned?.Invoke();
        }

        public void Terminate(uint exitCode = 1)
        {
            if (Interlocked.Increment(ref Terminations) == 1 && PauseTermination)
            {
                InTermination.TrySetResult();
                Release.Task.WaitAsync(Limit).GetAwaiter().GetResult();
            }
            _job.Terminate(exitCode);
        }

        public int ActiveProcessCount => _job.ActiveProcessCount;
        public IReadOnlyList<int> GetProcessIds() => _job.GetProcessIds();
        public IReadOnlyList<JobProcessInfo> GetProcesses() => _job.GetProcesses();
        public void KeepProcessesOnClose() => _job.KeepProcessesOnClose();
        public void AssignProcessHandle(IntPtr handle) => _job.AssignProcessHandle(handle);
        public void Dispose()
        {
            Interlocked.Increment(ref Disposals);
            _job.Dispose();
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

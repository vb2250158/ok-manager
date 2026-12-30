using System.Diagnostics;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class QueueInstallProcessTests
{
    private static readonly string Shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    private static Task<ProcessResult> RunAsync(string code, Action<string> onLine, TimeProvider clock,
        CancellationToken stop) =>
        ProcessRunner.RunAsync(Shell, ["-NoProfile", "-NoLogo", "-NonInteractive", "-Command", code],
            Path.GetTempPath(), onLine, new Dictionary<string, string> { ["QA_SAMPLE"] = "a b & c" },
            stop, new QueueInstallProcess(clock));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParentExitsFirst_StopOrIdleStillReapsItsChild(bool stopByUser)
    {
        var clock = new SteppedClock();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = RunAsync("""
            $info = [Diagnostics.ProcessStartInfo]::new()
            $info.FileName = (Get-Process -Id $PID).Path
            $info.Arguments = '-NoProfile -NonInteractive -Command [Threading.Thread]::Sleep(20000)'
            $info.UseShellExecute = $false
            $info.CreateNoWindow = $true
            $info.RedirectStandardOutput = $true
            $info.RedirectStandardError = $true
            [Console]::WriteLine([Diagnostics.Process]::Start($info).Id)
            """, line => { if (int.TryParse(line, out int id)) started.TrySetResult(id); }, clock, stop.Token);
        try
        {
            using var child = Process.GetProcessById(await started.Task.WaitAsync(stop.Token));
            Assert.False(child.HasExited);
            if (stopByUser)
            {
                stop.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            }
            else
            {
                // Let the shell finish starting. Each quiet sample advances by one entire idle window.
                while (!run.IsCompleted)
                {
                    clock.Advance(InstallerService.QueueNetworkTimeout);
                    await Task.WhenAny(run, Task.Delay(60, stop.Token));
                    stop.Token.ThrowIfCancellationRequested();
                }
                await Assert.ThrowsAsync<QueueInstallStalledException>(() => run);
            }
            Assert.True(child.HasExited);
        }
        finally { stop.Cancel(); }
    }

    [Fact]
    public async Task ProgressRenewsIdleWindowAndPreservesArgumentsEnvironmentAndBothStreams()
    {
        var clock = new SteppedClock();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await RunAsync("""
            [Console]::OutputEncoding = [Text.Encoding]::UTF8
            for ($i=0; $i -lt 6; $i++) {
                [Console]::WriteLine(('进度 "A B" ' + $i))
                [Threading.Thread]::Sleep(90)
            }
            [Console]::Error.WriteLine($env:QA_SAMPLE)
            exit 23
            """, line =>
            {
                if (line.StartsWith("进度", StringComparison.Ordinal))
                    clock.Advance(InstallerService.QueueNetworkTimeout / 2);
            }, clock, stop.Token);
        Assert.Equal(23, result.ExitCode);
        Assert.Equal(Enumerable.Range(0, 6).Select(i => $"进度 \"A B\" {i}"), GitCli.SplitLines(result.StdOut));
        Assert.Equal("a b & c", result.StdErr);
        Assert.Equal(3 * InstallerService.QueueNetworkTimeout.Ticks, clock.GetTimestamp());
    }

    [Fact]
    public async Task OneBudgetSpansCommands_RecoveryHasItsOwnDeadline_AndStopWins()
    {
        var clock = new SteppedClock();
        var install = new QueueInstallProcess(clock).ForInstallation(15);
        var unlimited = new QueueInstallProcess(clock).ForInstallation(null);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task<ProcessResult> Command(IQueueInstallProcess runner) => ProcessRunner.RunAsync(
            Path.Combine(Environment.SystemDirectory, "where.exe"), ["where.exe"], Environment.SystemDirectory,
            cancellationToken: stop.Token, queueInstall: runner);

        clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(0, (await Command(install)).ExitCode);
        clock.Advance(TimeSpan.FromMinutes(1));
        await Assert.ThrowsAsync<QueueInstallStalledException>(() => Command(install));
        Assert.Equal(0, (await Command(install.ForExternalTimeout())).ExitCode);
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, (await Command(unlimited)).ExitCode);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Command(install));
    }

    [Theory]
    [InlineData("[Console]::Out.Write((\"tick`n\" * 800))")]
    [InlineData("[Console]::Out.Write('no newline')")]
    public async Task StopInOutputCallbackEndsBatchAndWinsOverSuccessfulExit(string command)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int count = 0;
        var run = RunAsync(command, _ =>
        {
            count++;
            stop.Cancel();
        }, new SteppedClock(), stop.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal(1, count);
    }

    private sealed class SteppedClock : TimeProvider
    {
        private long _now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _now);
        public void Advance(TimeSpan step) => Interlocked.Add(ref _now, step.Ticks);
    }
}

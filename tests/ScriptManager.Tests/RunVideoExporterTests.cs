using System.Diagnostics;
using System.Text.Json;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class RunVideoExporterTests : IDisposable
{
    private readonly AppPaths _paths = new(Path.Combine(Path.GetTempPath(), $"Video QA & {Guid.NewGuid():N}"));
    private readonly LogHubService _logs;
    private readonly ScriptManifest _manifest = new() { Id = "demo", Name = "Demo", Executable = "helper.exe" };
    private readonly RunMonitorOptions _options = new(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1), KeepAllFrames: true);
    private string Profile => Path.Combine(_paths.BaseDirectory, "custom", "run-video.json");
    private string Log => File.ReadAllText(_logs.GetLogFilePath("demo"));

    public RunVideoExporterTests()
    {
        _logs = new(_paths);
        Directory.CreateDirectory(Path.GetDirectoryName(Profile)!);
    }

    private static void Capture(RunCapture capture)
    {
        Directory.CreateDirectory(capture.FramesDirectory);
        for (int n = 1; n <= 2; n++)
        {
            var name = $"{n:D5}-game.jpg";
            RunReportTests.SaveSample(Path.Combine(capture.FramesDirectory, name), 60 * n);
            capture.OnFrame!(new(n, DateTimeOffset.Now, "game", name, 160, 90, .1, null));
        }
    }

    private (string Path, Guid Id) Report()
    {
        using var monitor = new RunMonitor(_manifest, ExecutionSessionMode.MainDesktop, "helper",
            RunMonitor.NewReportDirectory(_paths, "demo", DateTimeOffset.Now), _options, _logs);
        Capture(monitor.Capture);
        return (monitor.Finish(new("demo", 0, false)), monitor.ReportId);
    }

    private void EnableFixture()
    {
        string Stub(string name)
        {
            var path = Path.Combine(_paths.BaseDirectory, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
            return path;
        }
        Stub("tools/export-run-video.py");
        Stub("ffprobe.exe");
        File.WriteAllText(Profile, JsonSerializer.Serialize(new { python = Stub("python.exe"), ffmpeg = Stub("ffmpeg.exe") }));
    }

    [Fact]
    public async Task DisabledOrMixedReportDoesNotLaunchAndMissingOutputIsNotSuccess()
    {
        var (path, id) = Report();
        var original = File.ReadAllBytes(path);
        var calls = new List<ProcessStartInfo>();
        var exporter = new RunVideoExporter(start => { calls.Add(start); return Task.FromResult(true); });
        await exporter.ScheduleAsync(_paths, path, id, "demo", _logs);
        EnableFixture();
        await exporter.ScheduleAsync(_paths, path, Guid.NewGuid(), "demo", _logs);
        File.WriteAllText(path, RunReportWriter.ReportMeta(Guid.NewGuid()));
        await exporter.ScheduleAsync(_paths, path, id, "demo", _logs);
        Assert.Empty(calls);
        File.WriteAllBytes(path, original);
        await exporter.ScheduleAsync(_paths, path, id, "demo", _logs);
        var start = Assert.Single(calls);
        Assert.False(start.UseShellExecute);
        Assert.True(start.CreateNoWindow);
        Assert.Contains(Path.GetDirectoryName(path)!, start.ArgumentList);
        Assert.Contains(id.ToString("D"), start.ArgumentList);
        Assert.Contains("编码或文件校验失败", Log);
        Assert.DoesNotContain("已校验采样回放", Log);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task SlowEncoderIsSerialBoundedAndReleasesTheSlotAfterFailure()
    {
        EnableFixture();
        var (path, id) = Report();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int active = 0, calls = 0, max = 0;
        var exporter = new RunVideoExporter(async _ =>
        {
            Interlocked.Increment(ref calls);
            max = Math.Max(max, Interlocked.Increment(ref active));
            await gate.Task;
            Interlocked.Decrement(ref active);
            throw new IOException("private-canary");
        });
        Task Export() => exporter.ScheduleAsync(_paths, path, id, "demo", _logs);
        var pending = Enumerable.Range(0, RunVideoExporter.Capacity + 1).Select(_ => Export()).ToArray();
        gate.SetResult();
        await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(RunVideoExporter.Capacity, calls);
        Assert.Equal(1, max);
        Assert.Contains("队列已满", Log);
        Assert.DoesNotContain("private-canary", Log);
        await Export();
        Assert.Equal(RunVideoExporter.Capacity + 1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyInternalGapsRequestBoundSegments(bool internalGap)
    {
        EnableFixture();
        using var monitor = new RunMonitor(_manifest, ExecutionSessionMode.MainDesktop, "helper",
            RunMonitor.NewReportDirectory(_paths, "demo", DateTimeOffset.Now), _options, _logs);
        Directory.CreateDirectory(monitor.Capture.FramesDirectory);
        foreach (var n in new[] { 3, 4, 5, 6, 7, 8, 9, 10 })
        {
            if (internalGap && n == 6) continue;
            var name = $"{n:D5}-game.jpg";
            RunReportTests.SaveSample(Path.Combine(monitor.Capture.FramesDirectory, name));
            monitor.AddFrame(new(n, DateTimeOffset.Now, "game", name, 160, 90, .1, null));
        }
        var path = monitor.Finish(new("demo", 2, false));
        var original = File.ReadAllBytes(path);
        var calls = new List<ProcessStartInfo>();
        var exporter = new RunVideoExporter(start => { calls.Add(start); return Task.FromResult(true); });
        await exporter.ScheduleAsync(_paths, path, monitor.ReportId, "demo", _logs);
        var args = Assert.Single(calls).ArgumentList;
        Assert.Equal(internalGap, args.Contains("--managed-parts"));
        Assert.DoesNotContain("--split-at-gaps", args);
        Assert.Contains(monitor.ReportId.ToString("D"), args);
        Assert.Contains("编码或文件校验失败", Log);
        Assert.DoesNotContain("已校验", Log);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ManagedExportRequiresTheOriginalReplayAndKeepsItsInputsStable()
    {
        EnableFixture();
        var (path, id) = Report();
        var directory = Path.GetDirectoryName(path)!;
        var manifest = Path.Combine(directory, "evidence.json");
        var replay = Path.Combine(directory, "replay.html");
        var original = File.ReadAllBytes(replay);
        int started = 0;
        bool busy = false;
        bool InUse(string file)
        {
            try
            {
                using var other = File.Open(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                return false;
            }
            catch (IOException) { return true; }
        }
        var exporter = new RunVideoExporter(_ =>
        {
            started++;
            busy = InUse(replay) && InUse(manifest) && !InUse(path);
            return Task.FromResult(false);
        });
        File.AppendAllText(replay, " ");
        await exporter.ScheduleAsync(_paths, path, id, "demo", _logs);
        Assert.Equal(0, started);
        Assert.Contains("回放页与本次清单不一致", Log);
        File.WriteAllBytes(replay, original);
        await exporter.ScheduleAsync(_paths, path, id, "demo", _logs);
        Assert.Equal(1, started);
        if (OperatingSystem.IsWindows()) Assert.True(busy);
        Assert.False(InUse(replay) || InUse(manifest));
    }

    private sealed class Runner : IScriptSessionRunner
    {
        public ExecutionSessionMode SessionMode => ExecutionSessionMode.MainDesktop;
        public bool IsRunning(string scriptId) => false;
        public Task StopAsync(string scriptId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<ScriptRunResult> RunAsync(ScriptManifest manifest, string? argumentsOverride = null,
            CancellationToken cancellationToken = default, RunCapture? capture = null)
        {
            Capture(capture!);
            return Task.FromResult(new ScriptRunResult(manifest.Id, 0, false));
        }
    }

    [Fact]
    public async Task CoordinatorPreservesResultAndHtmlWhenEncoderIsUnavailable()
    {
        File.WriteAllText(Profile, """{"python":"private-canary","ffmpeg":"missing.exe"}""");
        var warning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _logs.EntryLogged += entry => { if (entry.Message.Contains("未生成 MP4")) warning.TrySetResult(); };
        var coordinator = new ScriptExecutionCoordinator([new Runner()], _logs, _paths, () => _options);
        var result = await coordinator.RunAsync(_manifest, ExecutionSessionMode.MainDesktop);
        await warning.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var directory = Path.GetDirectoryName(result.ReportPath!)!;
        Assert.Equal(RunHistoryItemStatus.Succeeded, result.GetHistoryStatus());
        Assert.Contains(result.ReportId!.Value.ToString("D"), File.ReadAllText(result.ReportPath!));
        Assert.True(File.Exists(Path.Combine(directory, "replay.html")));
        Assert.Contains("unverified", File.ReadAllText(Path.Combine(directory, "evidence.json")));
        Assert.Empty(Directory.GetFiles(directory, "*.mp4"));
        Assert.DoesNotContain("private-canary", Log);
    }

    public void Dispose()
    {
        _logs.Dispose();
        Directory.Delete(_paths.BaseDirectory, true);
    }
}

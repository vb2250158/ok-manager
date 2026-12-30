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

    private async Task<(RunHistoryItem Row, List<RunHistoryEntry> History)> PendingReport()
    {
        EnableFixture();
        var (path, id) = Report();
        var row = new RunHistoryItem
        {
            ScriptId = "demo", ScriptName = "Demo", ReportPath = path, ReportId = id,
            StartedAt = DateTimeOffset.Now.AddMinutes(-1), EndedAt = DateTimeOffset.Now,
            Status = RunHistoryItemStatus.Succeeded
        };
        var history = new RunHistoryStoreService(_paths);
        await history.AddAsync(new() { StartedAt = row.StartedAt, EndedAt = row.EndedAt, Items = [row] });
        Assert.NotNull(await history.GetAccountProgressPathAsync());
        return (row, history.ReadCleanupHistory());
    }

    [Fact]
    public async Task AWaitingOwnerExcludesRecoveryAndAnInterruptedJobIsConsumedOnce()
    {
        var (row, history) = await PendingReport();
        var path = row.ReportPath!;
        var id = row.ReportId!.Value;
        var calls = 0;
        Task<bool> Fail(ProcessStartInfo start)
        {
            Interlocked.Increment(ref calls);
            Assert.True(start.CreateNoWindow);
            Assert.False(start.UseShellExecute);
            Assert.Contains(id.ToString("D"), start.ArgumentList);
            return Task.FromResult(false);
        }
        Task Resume() => new RunVideoExporter(Fail).ResumePendingAsync(_paths, history, _logs, () => true);
        await Resume(); // A missing movie alone is never consent to export an older report.
        using (var active = RunVideoExporter.MarkQueued(_paths, path, id, "demo"))
        {
            Assert.NotNull(active);
            var marker = Path.Combine(Path.GetDirectoryName(path)!, RunVideoExporter.PendingName);
            Assert.ThrowsAny<IOException>(() => File.Move(marker, marker + ".old"));
            await Resume();
            Assert.Equal(0, calls);
        }
        await Task.WhenAll(Resume(), Resume());
        await Resume();
        Assert.Equal(1, calls);
        Assert.Contains("编码或文件校验失败", Log);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(path)!, RunVideoExporter.PendingName)));
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public async Task ADelayedCleanupDoesNotExtendOneReportsLifetime(int ticks, int expected)
    {
        var (row, history) = await PendingReport();
        var directory = Path.GetDirectoryName(row.ReportPath!)!;
        var start = RunMonitor.ReadDetachedManifest(directory, row.ScriptId)!.StartedAt;
        using (var lease = RunVideoExporter.MarkQueued(_paths, row.ReportPath!, row.ReportId!.Value, row.ScriptId))
            Assert.NotNull(lease);
        using var busy = File.OpenRead(row.ReportPath!);
        var calls = 0;
        var exporter = new RunVideoExporter(_ => { calls++; return Task.FromResult(false); });
        await exporter.ResumePendingAsync(_paths, history, _logs, () => true, () => start.AddTicks(ticks));
        Assert.Equal(expected, calls);
        Assert.Equal(expected == 0, File.Exists(Path.Combine(directory, RunVideoExporter.PendingName)));
    }

    [Fact]
    public async Task AnItemCanExpireWhileWaitingForTheEncoder()
    {
        var (row, history) = await PendingReport();
        var directory = Path.GetDirectoryName(row.ReportPath!)!;
        var cutoff = RunMonitor.ReadDetachedManifest(directory, row.ScriptId)!.StartedAt;
        using (var lease = RunVideoExporter.MarkQueued(_paths, row.ReportPath!, row.ReportId!.Value, row.ScriptId))
            Assert.NotNull(lease);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var exporter = new RunVideoExporter(async _ => { calls++; await gate.Task; return false; });
        var (path, id) = Report();
        var active = exporter.ScheduleAsync(_paths, path, id, "demo", _logs);
        var waiting = exporter.ResumePendingAsync(_paths, history, _logs, () => true, () => cutoff);
        Assert.False(waiting.IsCompleted);
        cutoff = cutoff.AddTicks(1);
        gate.SetResult();
        await Task.WhenAll(active, waiting).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, calls);
        Assert.True(File.Exists(Path.Combine(directory, RunVideoExporter.PendingName)));
    }

    [Theory]
    [InlineData("off")]
    [InlineData("disabled")]
    [InlineData("settings")]
    [InlineData("manifest")]
    [InlineData("replay")]
    [InlineData("header")]
    [InlineData("history")]
    [InlineData("duration")]
    [InlineData("undefined-status")]
    [InlineData("duplicate")]
    [InlineData("cancelled")]
    [InlineData("different-id")]
    [InlineData("different-path")]
    [InlineData("different-script")]
    [InlineData("bad-marker")]
    [InlineData("locked-marker")]
    [InlineData("missing-image")]
    [InlineData("replay.mp4")]
    [InlineData("replay-segment.mp4")]
    [InlineData("replay-recovered-local.mp4")]
    [InlineData("replay-parts")]
    public async Task PendingExportRequiresTheSameUserSettingsAndUniqueOriginalEvidence(string change)
    {
        var (original, history) = await PendingReport();
        var row = history.Single().Items.Single();
        var path = original.ReportPath!;
        var directory = Path.GetDirectoryName(path)!;
        var marker = Path.Combine(directory, RunVideoExporter.PendingName);
        using (var lease = RunVideoExporter.MarkQueued(_paths, path, original.ReportId!.Value, "demo"))
            Assert.NotNull(lease);
        var existing = Path.Combine(directory, change);
        switch (change)
        {
            case "off": File.Delete(Profile); break;
            case "settings": File.AppendAllText(Profile, " "); break;
            case "manifest": File.AppendAllText(Path.Combine(directory, "evidence.json"), " "); break;
            case "replay": File.AppendAllText(Path.Combine(directory, "replay.html"), " "); break;
            case "header": File.WriteAllText(path, RunReportWriter.ReportMeta(Guid.NewGuid())); break;
            case "history": row.ExitCode = 3; break;
            case "duration": row.EndedAt = row.StartedAt; break;
            case "undefined-status": row.Status = (RunHistoryItemStatus)999; break;
            case "duplicate": history.Add(new() { Items = [row] }); break;
            case "cancelled": row.Status = RunHistoryItemStatus.Cancelled; break;
            case "different-id": row.ReportId = Guid.NewGuid(); break;
            case "different-path": row.ReportPath = Path.Combine(directory, "frames", "..", "report.html"); break;
            case "different-script": row.ScriptId = "wrong"; break;
            case "bad-marker": File.WriteAllText(marker, "private-canary"); break;
            case "missing-image": File.Delete(Path.Combine(directory, "frames", "00002-game.jpg")); break;
            case "replay-parts": Directory.CreateDirectory(existing); break;
            default:
                if (change.EndsWith(".mp4", StringComparison.Ordinal)) File.WriteAllText(existing, "original");
                break;
        }
        using var held = change == "locked-marker" ? File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        var calls = 0;
        var exporter = new RunVideoExporter(_ => { calls++; return Task.FromResult(true); });
        await exporter.ResumePendingAsync(_paths, history, _logs, () => change != "disabled");
        Assert.Equal(0, calls);
        if (change.EndsWith(".mp4", StringComparison.Ordinal)) Assert.Equal("original", File.ReadAllText(existing));
        if (File.Exists(_logs.GetLogFilePath("demo"))) Assert.DoesNotContain("private-canary", Log);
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

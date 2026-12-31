using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class RunReportTests : IDisposable
{
    private static readonly RunMonitorOptions Options = new(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2));
    private readonly string _tempRoot;
    private readonly AppPaths _paths;
    private readonly LogHubService _logs;

    public RunReportTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ScriptManagerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _paths = new AppPaths(_tempRoot);
        _paths.EnsureDirectoriesExist();
        _logs = new LogHubService(_paths);
    }

    private RunMonitor NewMonitor(ScriptManifest? manifest = null) => new(
        manifest ?? new ScriptManifest { Id = "demo", Name = "Demo", GameWindow = new GameWindowSpec { Process = "Game.exe" } },
        ExecutionSessionMode.MainDesktop,
        "\"demo.exe\" --run",
        Path.Combine(_tempRoot, "report"),
        Options,
        _logs);

    private static RunFrame Frame(int seq, DateTimeOffset time, string kind, double change)
        => new(seq, time, kind, $"{seq:D5}-{kind}.jpg", 1280, 720, change, kind);

    internal static void SaveSample(string path, int shade = 120)
    {
        using var image = new System.Drawing.Bitmap(160, 90);
        using (var graphics = System.Drawing.Graphics.FromImage(image))
            graphics.Clear(System.Drawing.Color.FromArgb(shade, 90, 190));
        image.Save(path, System.Drawing.Imaging.ImageFormat.Jpeg);
    }

    private static LogEntry Line(DateTimeOffset time, LogLevelKind level, string message)
        => new(time.ToUniversalTime(), "demo", level, "stdout", message);

    [Fact]
    public void CommitSamples_KeepTheFirstWarningAndLowestReadingWithoutFramesOrOutput()
    {
        var entries = new List<LogEntry>();
        _logs.EntryLogged += entries.Add;
        using var monitor = NewMonitor();
        var readings = new Queue<int>([20713, 17928, 6399, 626, 3756]);
        monitor.TrackCommit(() => new(readings.Dequeue(), 65375));
        var time = monitor.StartedAt;
        for (var i = 1; i <= 3; i++) monitor.CheckSilence(time.AddSeconds(i));
        var path = monitor.Finish(new ScriptRunResult("demo", 3, false));
        monitor.CheckSilence(time.AddMinutes(10));
        Assert.Empty(readings);
        Assert.Empty(monitor.Frames);
        Assert.Equal(RunIssueKind.Failed, Assert.Single(monitor.Issues).Kind);
        var warning = Assert.Single(entries);
        Assert.Equal(LogLevelKind.Warning, warning.Level);
        Assert.Equal(RunMonitor.LogSource, warning.Source);
        Assert.Contains("剩余 6399 MiB", warning.Message);
        var html = File.ReadAllText(path);
        Assert.Contains("失败：退出码 3", html);
        Assert.DoesNotContain("系统可用提交量", html[..html.IndexOf("日志末尾", StringComparison.Ordinal)]);
        Assert.Equal(2, html.Split("系统可用提交量").Length);
        Assert.Contains("起始 20713，采样最低 626，结束 3756", html);
        Assert.Contains($"首次偏低 {time.AddSeconds(2):HH:mm:ss}（剩余 6399，上限 65375）", html);
    }

    [Fact]
    public void CommitSamples_KeepMissingEndpointsDistinctAndDoNotChangeSuccess()
    {
        using var monitor = NewMonitor();
        var count = 0;
        monitor.TrackCommit(() => ++count switch
        {
            1 => null,
            2 => new(1200, 6000),
            _ => throw new IOException()
        });
        monitor.CheckSilence(monitor.StartedAt.AddSeconds(5));
        var path = monitor.Finish(new ScriptRunResult("demo", 0, false));
        Assert.Empty(monitor.Issues);
        Assert.Equal(3, count);
        Assert.Contains("起始 未采到，采样最低 1200，结束 未采到", File.ReadAllText(path));
    }

    [Fact]
    public void CommitSamples_KeepDispatchAdvisorySingleAndSurviveFullLog()
    {
        using var monitor = NewMonitor();
        var entries = new List<LogEntry>();
        _logs.EntryLogged += entries.Add;
        monitor.TrackCommit(() => new(100, 1000));
        var line = Line(monitor.StartedAt, LogLevelKind.Info, "progress");
        for (var i = 0; i < 20000; i++) monitor.AddLog(line);
        monitor.CheckSilence(monitor.StartedAt.AddSeconds(5));
        var path = monitor.Finish(new ScriptRunResult("demo", 0, false));
        Assert.Empty(entries);
        Assert.Empty(monitor.Issues);
        Assert.Contains("起始 100，采样最低 100，结束 100，首次偏低", File.ReadAllText(path));
    }

    [Fact]
    public void CommitSamples_NeverInventReadingsWhenUnavailable()
    {
        using var monitor = NewMonitor();
        monitor.TrackCommit(() => throw new InvalidOperationException());
        var path = monitor.Finish(new ScriptRunResult("demo", 0, false));
        Assert.Null(monitor.CommitSummary);
        Assert.Empty(monitor.Issues);
        Assert.DoesNotContain("系统可用提交量", File.ReadAllText(path));
    }

    [Fact]
    public void StillGameScreen_IsFlaggedAfterStuckTime_AndClosedWhenItMoves()
    {
        using var monitor = NewMonitor();
        var t0 = DateTimeOffset.Now;

        monitor.AddFrame(Frame(1, t0, RunFrameKinds.Game, -1));
        for (var i = 1; i <= 12; i++) // 12 × 10 s = 2 min without change
            monitor.AddFrame(Frame(i + 1, t0.AddSeconds(i * 10), RunFrameKinds.Game, 0.001));

        var issue = Assert.Single(monitor.Issues);
        Assert.Equal(RunIssueKind.StillScreen, issue.Kind);
        Assert.True(issue.IsOpen);
        Assert.Equal(t0, issue.Start);

        monitor.AddFrame(Frame(14, t0.AddSeconds(130), RunFrameKinds.Game, 0.4));
        Assert.False(Assert.Single(monitor.Issues).IsOpen);
    }

    [Fact]
    public void StillAppWindow_DoesNotCount_WhenTheGameIsCaptured()
    {
        using var monitor = NewMonitor();
        var t0 = DateTimeOffset.Now;
        for (var i = 0; i <= 20; i++)
        {
            monitor.AddFrame(Frame(i + 1, t0.AddSeconds(i * 10), RunFrameKinds.App, i == 0 ? -1 : 0));
            monitor.AddFrame(Frame(i + 1, t0.AddSeconds(i * 10), RunFrameKinds.Game, i == 0 ? -1 : 0.3));
        }

        Assert.Empty(monitor.Issues);
    }

    [Fact]
    public void ErrorLines_AreDetectedAndMerged()
    {
        Assert.True(RunMonitor.IsErrorLine(Line(DateTimeOffset.Now, LogLevelKind.StdErr, "2026-11-30 | ERROR | 首次使用请先打开图形界面")));
        Assert.True(RunMonitor.IsErrorLine(Line(DateTimeOffset.Now, LogLevelKind.StdOut, "[11:47:38 ERR] 传送失败")));
        Assert.True(RunMonitor.IsErrorLine(Line(DateTimeOffset.Now, LogLevelKind.StdOut, "[2026-12-02 11:52:46.564][ERR][TaskQueueViewModel] 任务出错")));
        Assert.True(RunMonitor.IsErrorLine(Line(DateTimeOffset.Now, LogLevelKind.StdOut, "System.Exception: 传送失败")));
        Assert.True(RunMonitor.IsErrorLine(Line(DateTimeOffset.Now, LogLevelKind.StdOut, "Traceback (most recent call last):")));
        Assert.True(RunMonitor.IsErrorLine(Line(DateTimeOffset.Now, LogLevelKind.StdOut, "  ValueError: bad value")));
        Assert.False(RunMonitor.IsErrorLine(Line(DateTimeOffset.Now, LogLevelKind.StdOut, "WARNING hwnd_window:No default audio endpoint, skip mute. Exception: (-2147023728, 'Element not found.')")));
        Assert.False(RunMonitor.IsErrorLine(Line(DateTimeOffset.Now, LogLevelKind.StdOut, "no errors found, error count 0")));
        Assert.False(RunMonitor.IsErrorLine(Line(DateTimeOffset.Now, LogLevelKind.Info, "ERROR in an info line from the manager")));

        using var monitor = NewMonitor();
        var t0 = DateTimeOffset.Now;
        monitor.AddLog(Line(t0, LogLevelKind.StdErr, "ERROR first"));
        monitor.AddLog(Line(t0.AddSeconds(2), LogLevelKind.StdErr, "ERROR second"));
        monitor.AddLog(Line(t0.AddSeconds(60), LogLevelKind.StdErr, "ERROR later"));

        var issues = monitor.Issues;
        Assert.Equal(2, issues.Count);
        Assert.Equal(2, issues[0].Count);
        Assert.Equal("ERROR first", issues[0].Message);
    }

    [Fact]
    public void MaaEnd_TracksSilenceOnlyAfterChildTaskStarts()
    {
        var manifest = new ScriptManifest { Id = "maaend", Arguments = "--autostart --quit-after-run -i daily" };
        using var monitor = new RunMonitor(manifest, ExecutionSessionMode.ChildSession, "MaaEnd.exe",
            _tempRoot, Options, _logs);
        monitor.CheckSilence(DateTimeOffset.Now.AddMinutes(51));
        Assert.Empty(monitor.Issues);
        monitor.Capture.OnStarted!.Invoke();
        monitor.CheckSilence(DateTimeOffset.Now.AddMinutes(51));
        Assert.Equal(RunIssueKind.SilentLog, Assert.Single(monitor.Issues).Kind);
        using var gui = new RunMonitor(new ScriptManifest { Id = "maaend" },
            ExecutionSessionMode.ChildSession, "MaaEnd.exe", _tempRoot, Options, _logs);
        Assert.Null(gui.Capture.OnStarted);
    }

    [Fact]
    public void SilentLog_IsFlaggedOnlyForProgramsThatPrintOutput()
    {
        using var quiet = NewMonitor();
        quiet.CheckSilence(DateTimeOffset.Now.AddHours(1));
        Assert.Empty(quiet.Issues);

        using var monitor = NewMonitor();
        var t0 = DateTimeOffset.Now;
        monitor.AddLog(Line(t0, LogLevelKind.StdOut, "working"));
        monitor.CheckSilence(t0.AddMinutes(1));
        Assert.Empty(monitor.Issues);

        monitor.CheckSilence(t0.AddMinutes(3));
        Assert.Equal(RunIssueKind.SilentLog, Assert.Single(monitor.Issues).Kind);

        monitor.AddLog(Line(t0.AddMinutes(4), LogLevelKind.StdOut, "back"));
        Assert.False(Assert.Single(monitor.Issues).IsOpen);
    }

    [Fact]
    public void Maa_OnlyFreshTaskProgressDefersSilenceAndAnActualHangStillWarns()
    {
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_tempRoot, "debug")).FullName, "gui.log");
        static string Log(DateTimeOffset at, string text) =>
            $"[{at:yyyy-MM-dd HH:mm:ss.fff}][INF][TaskQueueViewModel]     <2> {text}\r\n";
        var now = DateTimeOffset.Now;
        File.WriteAllText(file, Log(now.AddMinutes(2), "开始行动 1~10 次, -60理智"));
        using var monitor = NewMonitor(new ScriptManifest { Id = "maa", AppAdapter = ScriptAppAdapter.Maa, InstallDirectory = _tempRoot });
        monitor.AddLog(Line(now, LogLevelKind.StdErr, "one-time native warning"));
        File.AppendAllText(file, Log(now.AddHours(-1), "开始行动 11~20 次") + Log(now.AddMinutes(2), "更新窗口位置"));
        monitor.CheckSilence(now.AddMinutes(3));
        Assert.True(Assert.Single(monitor.Issues).IsOpen);

        File.AppendAllText(file, Log(now.AddMinutes(3), "开始行动 21~30 次, -60理智"));
        monitor.CheckSilence(now.AddMinutes(4));
        Assert.False(Assert.Single(monitor.Issues).IsOpen);

        File.Move(file, file + ".old");
        File.WriteAllText(file, Log(now.AddMinutes(5), "完成任务: 理智作战"));
        monitor.CheckSilence(now.AddMinutes(6));
        Assert.Single(monitor.Issues);
        monitor.CheckSilence(now.AddMinutes(8));
        Assert.Equal(2, monitor.Issues.Count);
    }

    [Fact]
    public void SilentLog_IsNotFlagged_WhileScreenIsActivelyChanging()
    {
        using var monitor = NewMonitor();
        var t0 = DateTimeOffset.Now;
        monitor.AddLog(Line(t0, LogLevelKind.StdErr, "one-time onnxruntime warning"));
        monitor.AddFrame(Frame(1, t0, RunFrameKinds.App, -1));
        monitor.AddFrame(Frame(2, t0.AddMinutes(2), RunFrameKinds.App, 0.25));

        // 3 minutes since the last stderr line (> 2 min StuckAfter), but screen changed 1 minute ago.
        monitor.CheckSilence(t0.AddMinutes(3));
        Assert.Empty(monitor.Issues);

        // Once both log and screen have been inactive for > 2 minutes, SilentLog is flagged.
        monitor.CheckSilence(t0.AddMinutes(5));
        Assert.Equal(RunIssueKind.SilentLog, Assert.Single(monitor.Issues).Kind);
    }

    [Fact]
    public void FramesToKeep_ThinsQuietStretches_ButKeepsIssuesAndTheEnd()
    {
        var t0 = DateTimeOffset.Now;
        var frames = Enumerable.Range(1, 360) // one hour at 10 s
            .Select(i => Frame(i, t0.AddSeconds((i - 1) * 10), RunFrameKinds.Game, 0.3))
            .ToList();
        var error = new RunIssue { Kind = RunIssueKind.Error, Start = t0.AddSeconds(1005), End = t0.AddSeconds(1005) };
        var failed = new RunIssue { Kind = RunIssueKind.Failed, Start = t0.AddHours(1), End = t0.AddHours(1) };

        var keep = RunMonitor.SelectFramesToKeep(frames, new[] { error, failed }, t0, t0.AddHours(1), false, TimeSpan.FromSeconds(10));

        Assert.Contains(1, keep);
        Assert.Contains(360, keep);
        Assert.Contains(101, keep); // the tick before the error (1000 s)
        Assert.Contains(102, keep); // and after it (1010 s)
        Assert.Contains(357, keep); // last ticks of a failed run
        Assert.InRange(keep.Count, 30, 45);
    }

    [Fact]
    public void MaaNikki_Utf8OutputSurvivesReportGenerationAndManualEncodingWins()
    {
        var script = Path.Combine(_tempRoot, "MaaNikki.exe");
        File.WriteAllBytes(script, []);
        var project = new CustomProjectDefinition { Id = "custom-nikki", Name = "Nikki", ScriptPath = script };
        var manifest = ManifestService.CreateQueueRunManifest(CustomScriptService.CreateManifest(project));
        var encoding = ProcessOutputEncoding.Resolve(manifest.OutputEncoding, out var unknown);
        Assert.False(unknown);
        Assert.NotNull(encoding);
        const string summary = "本轮队列结束：完成 14 项（含跳过 9 项）";
        using var monitor = NewMonitor(manifest);
        var message = encoding.GetString(System.Text.Encoding.UTF8.GetBytes(summary));
        monitor.AddLog(new LogEntry(DateTimeOffset.UtcNow, manifest.Id, LogLevelKind.StdOut, "stdout", message));
        var path = monitor.Finish(new ScriptRunResult(manifest.Id, 0, false));
        Assert.Contains(summary, File.ReadAllText(path, new System.Text.UTF8Encoding(false, true)));
        project.OutputEncoding = "ansi";
        Assert.Equal("ansi", CustomScriptService.CreateManifest(project).OutputEncoding);
    }

    [Fact]
    public void Finish_WritesReportWithIssues_AndDeletesUnkeptFrames()
    {
        var monitor = NewMonitor();
        Directory.CreateDirectory(monitor.Capture.FramesDirectory);
        for (var i = 1; i <= 100; i++)
        {
            var frame = Frame(i, DateTimeOffset.Now, RunFrameKinds.Game, i == 1 ? -1 : 0.5);
            SaveSample(Path.Combine(monitor.Capture.FramesDirectory, frame.FileName), i);
            monitor.AddFrame(frame);
            if (i == 50) monitor.AddLog(Line(frame.Time, LogLevelKind.StdErr, "ERROR <boom> & co"));
        }

        var path = monitor.Finish(new ScriptRunResult("demo", 1, false));

        var html = File.ReadAllText(path);
        Assert.Contains("Demo", html);
        Assert.Contains("ERROR &lt;boom&gt; &amp; co", html);
        Assert.Contains("失败：退出码 1", html);
        Assert.Contains("frames/00050-game.jpg", html);
        var left = Directory.GetFiles(monitor.Capture.FramesDirectory).Length;
        Assert.InRange(left, 5, 99);
        Assert.True(File.Exists(Path.Combine(monitor.ReportDirectory, "replay.html")));
        Assert.True(File.Exists(Path.Combine(monitor.ReportDirectory, "evidence.json")));
    }

    [Fact]
    public void Finish_WithKeepAllFrames_PreservesEveryScreenshotForReplay()
    {
        using var monitor = new RunMonitor(
            new ScriptManifest { Id = "all", Name = "All frames" },
            ExecutionSessionMode.MainDesktop,
            "all.exe",
            Path.Combine(_tempRoot, "all"),
            Options with { KeepAllFrames = true },
            _logs);
        Directory.CreateDirectory(monitor.Capture.FramesDirectory);
        for (var i = 1; i <= 12; i++)
        {
            var frame = Frame(i, DateTimeOffset.Now, RunFrameKinds.Game, 0.5);
            SaveSample(Path.Combine(monitor.Capture.FramesDirectory, frame.FileName), i);
            monitor.AddFrame(frame);
        }

        monitor.Finish(new ScriptRunResult("all", 0, false));

        Assert.Equal(12, Directory.GetFiles(monitor.Capture.FramesDirectory, "*.jpg").Length);
        Assert.Contains("evidence.json", Directory.GetFiles(monitor.ReportDirectory).Select(Path.GetFileName));
        Assert.Contains("replay.html", Directory.GetFiles(monitor.ReportDirectory).Select(Path.GetFileName));
        var evidence = File.ReadAllText(Path.Combine(monitor.ReportDirectory, "evidence.json"));
        Assert.Contains("\"FrameCount\": 12", evidence);
    }

    [Fact]
    public void GameWindowSpec_MatchesProcessAndTitleAlternatives()
    {
        var spec = new GameWindowSpec { Process = "StarRail.exe" };
        Assert.True(spec.Matches("starrail.exe", "崩坏：星穹铁道"));
        Assert.True(spec.Matches("StarRail", null));
        Assert.False(spec.Matches("Other.exe", "崩坏：星穹铁道"));

        var titled = new GameWindowSpec { Title = "鸣潮|Wuthering Waves" };
        Assert.True(titled.Matches("x.exe", "Wuthering Waves  "));
        Assert.False(titled.Matches("x.exe", "Notepad"));
        Assert.False(new GameWindowSpec().Matches("x.exe", "anything"));
    }

    [Fact]
    public async Task SameSecondReports_RetainSeparateFilesAndCanBeDiscoveredAndCleaned()
    {
        var now = new DateTimeOffset(new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Local));
        string WriteReport(string text, string suffix)
        {
            var dir = Path.Combine(RunMonitor.ReportsRoot(_paths), $"demo-pc-{now:yyyyMMdd-HHmmss}{suffix}");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "report.html"), text);
            return dir;
        }

        var first = WriteReport("first", "");
        var second = WriteReport("second", "-run0001");
        Assert.Equal("demo-pc-20261205-120000", Path.GetFileName(first));
        Assert.Equal("first", File.ReadAllText(Path.Combine(first, "report.html")));
        Assert.Equal("second", File.ReadAllText(Path.Combine(second, "report.html")));

        var history = new RunHistoryStoreService(_paths);
        var entries = history.Load(now);
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Equal("demo-pc", Assert.Single(entry.Items).ScriptId));
        Assert.Equal(Path.Combine(second, "report.html"), Assert.Single(entries[0].Items).ReportPath);
        Directory.SetLastWriteTime(second, now.AddDays(8).LocalDateTime);
        var export = LogExportService.ExportLatestLogs(_paths, downloadsDirectoryOverride: _tempRoot);
        Assert.Equal(DateOnly.FromDateTime(now.LocalDateTime), export.ExportedDate);
        Assert.Equal(2, export.IncludedReportCount);

        var unrelated = Directory.CreateDirectory(first + "-2026");
        File.WriteAllText(Path.Combine(unrelated.FullName, "report.html"), "unrelated");
        Assert.Equal((0, 2, 0), await history.CleanAsync(ReportRange.All, now));
        Assert.True(Directory.Exists(unrelated.FullName));
    }

    [Fact]
    public void SameSecondReports_KeepTheNewestForTheRightScriptAndExpireByStartTime()
    {
        var now = new DateTimeOffset(new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Local));
        var first = Directory.CreateDirectory(Path.Combine(RunMonitor.ReportsRoot(_paths),
            $"demo-{now:yyyyMMdd-HHmmss}")).FullName;
        var second = Directory.CreateDirectory(first + "-run0001").FullName;
        var other = Directory.CreateDirectory(RunMonitor.NewReportDirectory(_paths, "demo-pc", now)).FullName;
        Assert.NotEqual(first, second);
        Assert.True(Directory.Exists(second));

        RunMonitor.PruneOldReports(_paths, "demo", keep: 1);
        Assert.False(Directory.Exists(first));
        Assert.True(Directory.Exists(second));
        Assert.True(Directory.Exists(other));

        // Upstream resumes from the existing number if the first folder was already pruned.
        var third = Directory.CreateDirectory(first + "-RUN0002").FullName;
        RunMonitor.PruneOldReports(_paths, "demo", keep: 1);
        Assert.NotEqual(first, third);
        Assert.False(Directory.Exists(second));
        Assert.True(Directory.Exists(third));

        Directory.SetLastWriteTime(third, now.AddDays(8).LocalDateTime);
        RunMonitor.DeleteExpiredReports(_paths, now.AddDays(8).LocalDateTime);
        Assert.False(Directory.Exists(third));
    }

    [Fact]
    public void SameSecondReports_SkipAnExistingNumberDespiteWindowsCasing()
    {
        var now = new DateTimeOffset(new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Local));
        var first = Path.Combine(RunMonitor.ReportsRoot(_paths), $"pc-{now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(first);
        var existing = Directory.CreateDirectory(first + "-RUN0001");

        Assert.True(RunMonitor.TryParseReportName(existing.Name, out var id, out _));
        Assert.Equal("pc", id);
        var next = RunMonitor.NewReportDirectory(_paths, "pc", now);

        Assert.NotEqual(first, next, StringComparer.OrdinalIgnoreCase);
        Assert.NotEqual(existing.FullName, next, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void PruneOldReports_KeepsNewestOfThatProjectOnly()
    {
        var root = RunMonitor.ReportsRoot(_paths);
        foreach (var name in new[] { "demo-20261101-000000", "demo-20261102-000000", "demo-20261103-000000", "demo2-20261101-000000" })
            Directory.CreateDirectory(Path.Combine(root, name));

        RunMonitor.PruneOldReports(_paths, "demo", keep: 2);

        var left = Directory.GetDirectories(root).Select(Path.GetFileName).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "demo-20261102-000000", "demo-20261103-000000", "demo2-20261101-000000" }, left);
    }

    [Fact]
    public void DeleteExpiredReports_RemovesReportsOlderThanSevenDaysOfEveryProject()
    {
        var root = RunMonitor.ReportsRoot(_paths);
        foreach (var name in new[] { "demo-20261122-235959", "demo-20261123-000001", "demo2-20261101-000000", "demo2-20261129-120000" })
            Directory.CreateDirectory(Path.Combine(root, name));
        var unnamed = Directory.CreateDirectory(Path.Combine(root, "something-else"));
        unnamed.LastWriteTime = new DateTime(2026, 11, 1);

        RunMonitor.DeleteExpiredReports(_paths, now: new DateTime(2026, 11, 30, 0, 0, 0));

        var left = Directory.GetDirectories(root).Select(Path.GetFileName).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "demo-20261123-000001", "demo2-20261129-120000" }, left);
    }

    private sealed class FakeCapturer : IWindowCapturer
    {
        public int AppCalls;
        public int GameCalls;

        public WindowCaptureResult? CaptureProcessWindow(IReadOnlyCollection<int> processIds, GameWindowSpec? exclude, string jpegPath)
        {
            Interlocked.Increment(ref AppCalls);
            return null;
        }

        public WindowCaptureResult? CaptureMatchingWindow(GameWindowSpec spec, string jpegPath)
        {
            Interlocked.Increment(ref GameCalls);
            SaveSample(jpegPath);
            return new WindowCaptureResult("Game", 1280, 720, [95, 130, 120]);
        }
    }

    [Fact]
    public async Task Coordinator_RunsWithScreenshots_AndReturnsReportPath()
    {
        var capturer = new FakeCapturer();
        using var runner = new MainDesktopScriptRunner(_paths, _logs, new Win32ProcessJobFactory(), capturer);
        var coordinator = new ScriptExecutionCoordinator(new IScriptSessionRunner[] { runner }, _logs, _paths,
            () => new RunMonitorOptions(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5)));
        var manifest = new ScriptManifest
        {
            Id = "demo",
            Name = "Demo",
            InstallDirectory = Environment.SystemDirectory,
            Executable = "cmd.exe",
            Arguments = "/c echo started & ping -n 7 127.0.0.1 >nul & echo ERROR something broke & exit /b 2",
            GameWindow = new GameWindowSpec { Process = "Game.exe" }
        };

        var result = await coordinator.RunAsync(manifest, ExecutionSessionMode.MainDesktop);

        Assert.Equal(2, result.ExitCode);
        Assert.NotNull(result.ReportPath);
        Assert.NotNull(result.ReportId);
        Assert.NotEqual(Guid.Empty, result.ReportId.Value);
        Assert.True(File.Exists(result.ReportPath));
        Assert.Equal(0, capturer.AppCalls);
        Assert.True(capturer.GameCalls >= 2, $"captured {capturer.GameCalls} times");
        var html = await File.ReadAllTextAsync(result.ReportPath!);
        Assert.Contains(result.ReportId.Value.ToString("D"), html);
        Assert.Contains("ERROR something broke", html);
        Assert.Contains("-game.jpg", html);
        Assert.DoesNotContain("-app.jpg", html);
    }

    [Fact]
    public async Task Coordinator_SamplesOnlyExactStdoutHintBeforeFirstTimerTick()
    {
        var capturer = new FakeCapturer();
        using var runner = new MainDesktopScriptRunner(_paths, _logs, new Win32ProcessJobFactory(), capturer);
        var coordinator = new ScriptExecutionCoordinator([runner], _logs, _paths,
            () => new RunMonitorOptions(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)));
        var manifest = new ScriptManifest
        {
            Id = "demo", Name = "Demo", InstallDirectory = Environment.SystemDirectory, Executable = "cmd.exe",
            Arguments = "/d /c echo OK_MANAGER_CAPTURE_NOW&echo OK_MANAGER_CAPTURE_NOW&ping -n 2 127.0.0.1 >nul",
            GameWindow = new GameWindowSpec { Process = "Game.exe" }
        };
        var result = await coordinator.RunAsync(manifest, ExecutionSessionMode.MainDesktop);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(1, capturer.GameCalls);
        var html = File.ReadAllText(result.ReportPath!);
        Assert.Contains("00001-game.jpg", html);
        Assert.Contains("领取未核验", html);
    }

    [Fact]
    public async Task SameSecondReports_HaveIndependentIdentitiesBeforeWriting()
    {
        var now = DateTimeOffset.Now;
        var folders = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ =>
            Task.Run(() => RunMonitor.NewReportDirectory(_paths, "demo-pc", now))));

        Assert.Equal(12, folders.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(folders, path => Assert.Matches(@"^demo-pc~[0-9a-f]{32}-\d{8}-\d{6}$", Path.GetFileName(path)));
    }

    [Fact]
    public void SameSecondReports_MixedNamesKeepTiesAndCannotSpoofLegacyRuns()
    {
        var now = DateTimeOffset.Now;
        var first = Path.Combine(RunMonitor.ReportsRoot(_paths), $"demo-pc-{now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(first);
        var last = Directory.CreateDirectory(first + "-run9999");
        var report = Path.Combine(last.FullName, "report.html");
        File.WriteAllText(report, "preserve");
        var next = Directory.CreateDirectory(RunMonitor.NewReportDirectory(_paths, "demo-pc", now));
        Assert.False(RunMonitor.TryParseReportName(next.Name + "-run0001", out _, out _));
        Assert.False(RunMonitor.TryParseReportName(Path.GetFileName(first) + "-run0000", out _, out _));
        Assert.False(RunMonitor.TryParseReportName(Path.GetFileName(first) + "-run10000", out _, out _));

        RunMonitor.PruneOldReports(_paths, "demo-pc", keep: 1);
        Assert.Equal("preserve", File.ReadAllText(report));
        Assert.Equal(3, Directory.GetDirectories(RunMonitor.ReportsRoot(_paths)).Length);
    }

    [Fact]
    public async Task Coordinator_WritesNoReport_WhenReportsAreOff()
    {
        using var runner = new MainDesktopScriptRunner(_paths, _logs, new Win32ProcessJobFactory(), new FakeCapturer());
        var coordinator = new ScriptExecutionCoordinator(new IScriptSessionRunner[] { runner }, _logs, _paths, () => null);
        var manifest = new ScriptManifest
        {
            Id = "demo", Name = "Demo", InstallDirectory = Environment.SystemDirectory, Executable = "cmd.exe", Arguments = "/c exit 0"
        };

        var result = await coordinator.RunAsync(manifest, ExecutionSessionMode.MainDesktop);

        Assert.Null(result.ReportPath);
        Assert.False(Directory.Exists(RunMonitor.ReportsRoot(_paths)));
    }

    public void Dispose()
    {
        _logs.Dispose();
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

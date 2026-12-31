using System.Security.Cryptography;
using System.Text.Json;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class RunEvidenceWriterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"RunEvidence-{Guid.NewGuid():N}");
    private readonly AppPaths _paths;
    private readonly LogHubService _logs;
    private readonly DateTimeOffset _start = DateTimeOffset.Now;

    public RunEvidenceWriterTests()
    {
        _paths = new AppPaths(_root);
        _logs = new LogHubService(_paths);
    }

    private RunMonitor Start(bool replay = true, bool keepAll = true) => new(
        new ScriptManifest { Id = "demo", Name = "Demo", GameWindow = new() { Process = "demo.exe" } },
        ExecutionSessionMode.MainDesktop, "tool --password private-command",
        RunMonitor.NewReportDirectory(_paths, "demo", _start),
        new RunMonitorOptions(TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(5), SaveReplay: replay, KeepAllFrames: keepAll),
        _logs);

    private static string Add(RunMonitor monitor, int n, string kind = "game", string? name = null,
        DateTimeOffset? at = null, bool save = true)
    {
        var leaf = name ?? $"{n:D5}-{kind}.jpg";
        var path = Path.Combine(monitor.Capture.FramesDirectory, leaf);
        if (save)
        {
            Directory.CreateDirectory(monitor.Capture.FramesDirectory);
            RunReportTests.SaveSample(path, n);
        }
        monitor.AddFrame(new(n, at ?? DateTimeOffset.Now, kind, leaf, 160, 90, .1, "private-window"));
        return path;
    }

    private static string FileText(RunMonitor m, string name) => File.ReadAllText(Path.Combine(m.ReportDirectory, name));

    private static RunEvidenceManifest Read(RunMonitor monitor)
    {
        var evidence = JsonSerializer.Deserialize<RunEvidenceManifest>(FileText(monitor, "evidence.json"))!;
        Assert.Equal(2, evidence.SchemaVersion);
        Assert.Equal(monitor.ReportId, evidence.ReportId);
        Assert.Equal(monitor.StartedAt, evidence.StartedAt);
        Assert.Contains(monitor.ReportId.ToString("D"), FileText(monitor, "report.html"));
        Assert.True(RunEvidenceWriter.ReplayMatches(evidence, FileText(monitor, "replay.html")));
        Assert.Equal(evidence.FrameCount, evidence.Frames.Count);
        Assert.Equal("unverified", evidence.ClaimStatus);
        return evidence;
    }

    [Fact]
    public void PartialVideoPreviewUsesOriginalSequenceWithFixedRelativeLinks()
    {
        using var monitor = Start();
        foreach (var n in new[] { 3, 4, 5, 7, 8, 9, 10, 12 }) Add(monitor, n);
        var page = monitor.Finish(new("demo", 2, false));
        var html = File.ReadAllText(page);
        const string marker = """<meta name="ok-manager-clip-preview" content="2">""";
        Assert.Contains(RunReportWriter.ReportMeta(monitor.ReportId) + marker, html);
        Assert.Contains("缺少第 1–2、6、11 帧", html);
        Assert.Contains("data-clip=\"replay-parts/part-00003-00005.mp4\"", html);
        Assert.Contains("data-clip=\"replay-parts/part-00007-00010.mp4\"", html);
        Assert.Contains("href=\"frames/00012-game.jpg\">第 12 帧原图", html);
        Assert.DoesNotContain("part-00012", html);
        Assert.DoesNotContain("href=\"replay-parts/", html);
        Assert.DoesNotContain("<video src", html);
        Assert.DoesNotContain("private-window", html);
        Assert.DoesNotContain("private-command", html);
        Assert.Contains("领取未核验", html);
        Assert.Equal(8, Read(monitor).FrameCount);

        var item = new RunHistoryItem
        {
            ScriptId = "demo", ScriptName = "Demo", ReportId = monitor.ReportId, ReportPath = page,
            StartedAt = monitor.StartedAt, EndedAt = DateTimeOffset.Now, ExitCode = 2, Status = RunHistoryItemStatus.Failed
        };
        string Index() => RunReportWriter.BuildHistoryPage(_paths, [new() { Items = [item] }], () => false)!.Body;
        Assert.Contains("/report.html#clips", Index());
        Assert.Contains("检查本机视频", Index());
        Assert.DoesNotContain("试播分段视频", Index());
        // A title or log mentioning the feature does not make an older report a clip viewer.
        File.WriteAllText(page, html.Replace(marker, "").Replace("<title>", "<title>ok-manager-clip-preview"));
        var previous = Index();
        Assert.DoesNotContain("#clips", previous);
        Assert.Contains("/report.html\"", previous);
        Assert.Contains("/replay.html\"", previous);
        Assert.Contains("截图回放（有缺口）", previous);
    }

    [Theory]
    [InlineData(1, 4, "replay.mp4", "")]
    [InlineData(2, 4, "replay-segment.mp4", "缺少第 1 帧")]
    [InlineData(1, 3, "replay-segment.mp4", "缺少第 4 帧")]
    [InlineData(2, 3, "replay-segment.mp4", "缺少第 1、4 帧")]
    public void ContinuousVideoHasOneCandidateButNoPrematurePlayLink(int first, int last, string file, string missing)
    {
        using var monitor = Start();
        for (int n = first; n <= last; n++) Add(monitor, n);
        if (last < 4) monitor.AddFrame(new(4, DateTimeOffset.Now, "gap", "", 0, 0, 0, null));
        var html = File.ReadAllText(monitor.Finish(new("demo", 0, false)));
        Assert.Contains("href=\"replay.html\"", html);
        Assert.Contains($"data-clip=\"{file}\"", html);
        Assert.DoesNotContain($"href=\"{file}\"", html);
        Assert.DoesNotContain("data-clip=\"replay-parts/", html);
        if (missing == "") Assert.DoesNotContain("缺少第", html);
        else Assert.Contains(missing, html);
    }

    [Theory]
    [InlineData("isolated")]
    [InlineData("app")]
    [InlineData("missing")]
    [InlineData("disabled")]
    public void NoSegmentPlayerForIneligibleCaptures(string scenario)
    {
        using var monitor = Start(replay: scenario != "disabled");
        Add(monitor, 1);
        if (scenario != "isolated") Add(monitor, 3);
        Add(monitor, 4, scenario == "app" ? "app" : "game", save: scenario != "missing");
        var html = File.ReadAllText(monitor.Finish(new("demo", 0, false)));
        Assert.DoesNotContain("data-clip", html);
        Assert.DoesNotContain("ok-manager-clip-preview", html);
        if (scenario == "isolated") Assert.Contains("没有连续两帧", html);
    }

    [Fact]
    public void SameSecond_HasDistinctReportsAndNoCrossRunScreenshots()
    {
        using var first = Start();
        using var second = Start();
        Assert.NotEqual(first.ReportDirectory, second.ReportDirectory);
        Assert.NotEqual(first.ReportId, second.ReportId);
        Add(first, 1);
        Add(first, 2);
        first.Finish(new("demo", 0, false));
        Add(second, 1, save: false);
        second.Finish(new("demo", 0, false));
        var firstEvidence = Read(first);
        var secondEvidence = Read(second);
        Assert.True(firstEvidence.ReplayAvailable);
        Assert.False(secondEvidence.ReplayAvailable);
        Assert.Empty(secondEvidence.Frames);
        Assert.Equal(1, secondEvidence.MissingFileCount);
        Assert.False(RunEvidenceWriter.ReplayMatches(firstEvidence, FileText(second, "replay.html")));
        var history = new RunHistoryStoreService(_paths).Load();
        Assert.Equal(2, history.Count);
        Assert.All(history, e => Assert.Equal("demo", Assert.Single(e.Items).ScriptId));
        RunMonitor.PruneOldReports(_paths, "demo", 1);
        Assert.Single(Directory.GetDirectories(RunMonitor.ReportsRoot(_paths)));
    }

    private string ReportAt(DateTimeOffset start, bool replay = true)
    {
        var report = new RunReport(new ScriptManifest { Id = "demo", Name = "Demo" },
            ExecutionSessionMode.MainDesktop, "test", start, start.AddTicks(1), new("demo", 0, false), [], [], []);
        var path = Path.Combine(RunMonitor.ReportsRoot(_paths), $"demo~{report.ReportId:N}-{start:yyyyMMdd-HHmmss}");
        RunEvidenceWriter.WriteReport(report, path, replay);
        return path;
    }

    [Fact]
    public void SameSecondPruningIgnoresLateWritesAtTheRetentionBoundary()
    {
        var start = new DateTimeOffset(DateTime.Today.AddDays(-1).AddHours(12));
        var old = ReportAt(start.AddMilliseconds(100));
        var recent = ReportAt(start.AddMilliseconds(200));
        var keep = new AppState().GetRunMonitorOptions()!.KeepReports;
        for (var i = 1; i < keep; i++) ReportAt(start.AddSeconds(i));
        Directory.SetLastWriteTimeUtc(old, Directory.GetLastWriteTimeUtc(recent).AddMinutes(1));

        RunMonitor.PruneOldReports(_paths, "demo", keep);

        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(recent));
        Assert.Equal(keep, Directory.GetDirectories(RunMonitor.ReportsRoot(_paths)).Length);
    }

    [Theory]
    [InlineData("same-time")]
    [InlineData("no-replay")]
    [InlineData("broken")]
    [InlineData("wrong-owner")]
    public void SameSecondPruningKeepsAmbiguousBoundaryButRemovesOlderReports(string scenario)
    {
        var start = new DateTimeOffset(DateTime.Today.AddDays(-1).AddHours(12));
        var old = ReportAt(start.AddSeconds(-1));
        var first = ReportAt(start);
        var second = ReportAt(scenario == "same-time" ? start : start.AddMilliseconds(1), scenario != "no-replay");
        var manifest = Path.Combine(second, "evidence.json");
        if (scenario == "broken") File.WriteAllText(manifest, "{");
        if (scenario == "wrong-owner") File.Copy(Path.Combine(first, "evidence.json"), manifest, true);

        RunMonitor.PruneOldReports(_paths, "demo", keep: 1);

        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(first));
        Assert.True(Directory.Exists(second));
    }

    [Theory]
    [InlineData("bad-verdict")]
    [InlineData("wrong-owner")]
    [InlineData("no-manifest")]
    [InlineData("normal")]
    public async Task DetachedV2CannotBorrowSuccessOrRecreateAClaim(string scenario)
    {
        using var monitor = Start(replay: scenario != "no-manifest");
        monitor.AddLog(new(DateTimeOffset.Now, "demo", LogLevelKind.StdOut, "qa", "已手动停止 · 上次运行失败"));
        monitor.Finish(new("demo", 0, false, scenario == "bad-verdict" ? "未启动" : null));
        if (scenario is "wrong-owner" or "bad-verdict")
        {
            var evidence = Read(monitor);
            var replacement = scenario == "wrong-owner" ? evidence with { ReportId = Guid.NewGuid() }
                : evidence with { ProcessSucceeded = true };
            File.WriteAllText(Path.Combine(monitor.ReportDirectory, "evidence.json"), JsonSerializer.Serialize(replacement));
        }

        var store = new RunHistoryStoreService(_paths);
        var entry = Assert.Single(store.Load());
        var item = Assert.Single(entry.Items);
        Assert.Equal(scenario == "normal" ? RunHistoryItemStatus.Succeeded : RunHistoryItemStatus.Failed, item.Status);
        Assert.Equal(scenario != "normal", entry.IsIncomplete);
        Assert.Null(item.AttemptId);
        Assert.False(RunHistoryEvidence.IsClaimed(item));
        Assert.DoesNotContain("曾核实已领", File.ReadAllText((await store.GetAccountProgressPathAsync())!));
    }

    [Fact]
    public void RetentionUsesTheRecordedInstantAcrossOffsetsAndFractionalCutoffs()
    {
        var cutoff = new DateTimeOffset(DateTime.Today.AddDays(-7).AddHours(12).AddMilliseconds(450));
        var old = ReportAt(cutoff.AddMilliseconds(-300).ToOffset(TimeSpan.FromHours(14)));
        var migrated = ReportAt(cutoff.AddMilliseconds(50).ToOffset(TimeSpan.FromHours(-5)));
        var recent = ReportAt(cutoff.AddMilliseconds(200));

        var now = cutoff.AddDays(7);
        var restored = new RunHistoryStoreService(_paths).Load(now);
        Assert.Equal(new[] { recent, migrated }, restored.Select(e => Path.GetDirectoryName(Assert.Single(e.Items).ReportPath)));
        RunMonitor.DeleteExpiredReports(_paths, now.LocalDateTime);
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(migrated));
        Assert.True(Directory.Exists(recent));
    }

    [Theory]
    [InlineData("demo")]
    [InlineData("DEMO")]
    public void CountRetentionUsesInstantsAcrossDifferentLocalFolderTimes(string scriptId)
    {
        var start = new DateTimeOffset(DateTime.Today.AddDays(-1).AddHours(12));
        var old = ReportAt(start.ToOffset(TimeSpan.FromHours(14)));
        var recent = ReportAt(start.AddHours(1).ToOffset(TimeSpan.FromHours(-5)));
        RunMonitor.PruneOldReports(_paths, scriptId, keep: 1);
        Assert.True(Directory.Exists(recent));
        Assert.False(Directory.Exists(old));
    }

    [Theory]
    [InlineData("broken-recent", false)]
    [InlineData("broken-older", false)]
    [InlineData("normalized-recent", false)]
    [InlineData("broken-recent", true)]
    [InlineData("normalized-recent", true)]
    public void CountRetentionKeepsOnlyAmbiguousBoundaryWhenOffsetIsLost(string scenario, bool localOlder)
    {
        var start = new DateTimeOffset(2026, 6, 15, 11, 0, 0, TimeSpan.Zero);
        // Use a foreign folder clock even when the host happens to be in one of these zones.
        var east = start.ToLocalTime().Offset == TimeSpan.FromHours(14) ? 13 : 14;
        var west = start.AddHours(1).ToLocalTime().Offset == TimeSpan.FromHours(-5) ? -6 : -5;
        var prior = ReportAt(start.AddDays(-3));
        var older = ReportAt(localOlder ? start.ToLocalTime() : start.ToOffset(TimeSpan.FromHours(east)));
        var recent = ReportAt(start.AddHours(1).ToOffset(TimeSpan.FromHours(west)));
        var file = Path.Combine(scenario == "broken-older" ? older : recent, "evidence.json");
        if (scenario == "normalized-recent")
        {
            var record = JsonSerializer.Deserialize<RunEvidenceManifest>(File.ReadAllText(file))!;
            File.WriteAllText(file, JsonSerializer.Serialize(record with
            {
                StartedAt = record.StartedAt.ToUniversalTime(), EndedAt = record.EndedAt.ToUniversalTime()
            }));
        }
        else File.WriteAllText(file, "{");

        RunMonitor.PruneOldReports(_paths, "demo", keep: 1);

        Assert.False(Directory.Exists(prior));
        Assert.True(Directory.Exists(older));
        Assert.True(Directory.Exists(recent));
    }

    [Fact]
    public void CountRetentionCannotAssumeTheLocalOffsetForMigratedLegacyReports()
    {
        var start = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        var migrated = start.ToOffset(TimeSpan.FromHours(start.ToLocalTime().Offset.Hours == 14 ? 12 : 14));
        var legacy = Path.Combine(RunMonitor.ReportsRoot(_paths), $"demo-{migrated:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(legacy);
        var recent = ReportAt(migrated.AddMinutes(1));

        RunMonitor.PruneOldReports(_paths, "demo", keep: 1);

        Assert.True(Directory.Exists(recent));
        Assert.True(Directory.Exists(legacy));
    }

    [Fact]
    public void CountRetentionStillBoundsLocalReportsWithoutReplay()
    {
        var start = new DateTimeOffset(DateTime.Today.AddDays(-1).AddHours(12));
        var old = ReportAt(start, replay: false);
        var recent = ReportAt(start.AddSeconds(1), replay: false);

        RunMonitor.PruneOldReports(_paths, "demo", keep: 1);

        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(recent));
    }

    [Fact]
    public void ExpiryIsolatesUnrepresentableDatesAndMismatchedStarts()
    {
        var cutoff = new DateTimeOffset(DateTime.Today.AddDays(-7).AddHours(12));
        Directory.CreateDirectory(Path.Combine(RunMonitor.ReportsRoot(_paths), "demo-00010101-000000"));
        var old = ReportAt(cutoff.AddSeconds(-10));
        var recent = ReportAt(cutoff.AddSeconds(10));
        var file = Path.Combine(recent, "evidence.json");
        var record = JsonSerializer.Deserialize<RunEvidenceManifest>(File.ReadAllText(file))!;
        var wrong = record.StartedAt.AddMonths(-1);
        File.WriteAllText(file, JsonSerializer.Serialize(record with { StartedAt = wrong, EndedAt = wrong.AddSeconds(1) }));

        RunMonitor.DeleteExpiredReports(_paths, cutoff.AddDays(7).LocalDateTime);
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(recent));
    }

    [Theory]
    [InlineData("offset")]
    [InlineData("next-second")]
    [InlineData("inconsistent")]
    public void SameSecondPruningResolvesOffsetsAndMonitorStartRollover(string scenario)
    {
        var start = new DateTimeOffset(DateTime.Today.AddDays(-1).AddHours(12));
        var first = ReportAt(start.AddMilliseconds(50));
        var second = ReportAt(start.AddMilliseconds(750));
        var file = Path.Combine(second, "evidence.json");
        var record = JsonSerializer.Deserialize<RunEvidenceManifest>(File.ReadAllText(file))!;
        var actual = scenario switch
        {
            "offset" => record.StartedAt.ToOffset(TimeSpan.FromHours(-6)),
            "next-second" => start.AddSeconds(1).AddMilliseconds(50),
            _ => start.AddMonths(-1)
        };
        File.WriteAllText(file, JsonSerializer.Serialize(record with { StartedAt = actual, EndedAt = actual.AddTicks(1) }));
        RunMonitor.PruneOldReports(_paths, "demo", keep: 1);
        Assert.True(Directory.Exists(second));
        Assert.Equal(scenario == "inconsistent", Directory.Exists(first));
    }

    [Fact]
    public void InactiveAndNormalExitDoNotInventClaimOrPlayableEvidence()
    {
        var defaults = new AppState().GetRunMonitorOptions()!;
        Assert.True(defaults.SaveReplay && defaults.KeepAllFrames);
        Assert.Equal(20, defaults.KeepReports);
        Assert.Equal(7, defaults.RetentionDays);
        using var m = Start();
        m.Finish(new("demo", 0, false));
        var evidence = Read(m);
        Assert.True(evidence.ProcessSucceeded);
        Assert.True(evidence.HasGaps);
        Assert.False(evidence.ReplayAvailable);
        Assert.Empty(evidence.Frames);
        var html = FileText(m, "report.html");
        Assert.Contains("证据不足", html);
        Assert.Contains("领取未核验", html);
        Assert.Contains("href=\"evidence.json\"", html);
        Assert.DoesNotContain("已完成", html);
        Assert.DoesNotContain("href=\"replay.html\"", html);
    }

    [Fact]
    public void FramesKeepBothTracksAndDigestsButNoCommandWindowOrAccount()
    {
        using var m = Start();
        m.AddLog(new(DateTimeOffset.Now, "demo", LogLevelKind.StdOut, "tool", "token=private-token"));
        m.AddLog(new(DateTimeOffset.Now, "demo", LogLevelKind.Error, "tool", "账号 test@example.org 123456789"));
        m.AddLog(new(DateTimeOffset.Now, "demo", LogLevelKind.StdErr, "tool", "验证码 123456"));
        var game = Add(m, 1);
        var app = Add(m, 1, RunFrameKinds.App);
        Add(m, 2);
        m.Finish(new("demo", 0, false));
        var manifest = Read(m);
        Assert.Equal(2, manifest.FrameCount);
        Assert.True(manifest.ReplayAvailable);
        Assert.False(manifest.HasGaps);
        var tick = manifest.Frames[0];
        Assert.Equal(Path.GetFileName(game), tick.GameFile);
        Assert.Equal(Path.GetFileName(app), tick.AppFile);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(game))), tick.GameSha256);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(app))), tick.AppSha256);
        foreach (var file in new[] { "report.html", "evidence.json", "replay.html" })
        {
            var text = FileText(m, file);
            Assert.DoesNotContain("private-", text);
            Assert.DoesNotContain("验证码 123456", text);
            Assert.DoesNotContain("123456789", text);
            Assert.DoesNotContain("test@example.org", text);
        }
    }

    [Theory]
    [InlineData("wrong")]
    [InlineData("empty")]
    [InlineData("truncated")]
    [InlineData("missing")]
    [InlineData("renamed")]
    [InlineData("duplicate")]
    [InlineData("prior")]
    [InlineData("future")]
    [InlineData("late")]
    public void BrokenFrameOnlyRejectsThatFile(string kind)
    {
        using var m = Start();
        Add(m, 1);
        var file = Add(m, 2, name: kind == "renamed" ? "00003-app.jpg" : null,
            at: kind switch
            {
                "prior" => m.StartedAt.AddSeconds(-1),
                "future" => m.StartedAt.AddHours(1),
                "late" => m.StartedAt,
                _ => null
            }, save: kind != "missing");
        switch (kind)
        {
            case "wrong": File.WriteAllText(file, "not an image"); break;
            case "empty": File.WriteAllBytes(file, []); break;
            case "truncated": File.WriteAllBytes(file, File.ReadAllBytes(file)[..^2]); break;
            case "duplicate": Add(m, 2, save: false); break;
        }
        Add(m, 3);
        m.Finish(new("demo", 0, false));
        var manifest = Read(m);
        Assert.Equal([1, 3], manifest.Frames.Select(t => t.Sequence));
        Assert.True(manifest.HasGaps && manifest.ReplayAvailable);
        Assert.Equal(kind == "duplicate" ? 2 : 1, manifest.MissingFileCount);
        Assert.DoesNotContain(Path.GetFileName(file), FileText(m, "report.html"));
    }

    [Fact]
    public void UntrustedPathsCannotEscapeWhenThinningOrPublishing()
    {
        using var m = Start(keepAll: false);
        var other = Path.Combine(_root, "outside.jpg");
        File.WriteAllText(other, "keep");
        Add(m, 1);
        Add(m, 2, name: other, save: false);
        Add(m, 3);
        Add(m, 4, name: "../outside.jpg", save: false);
        m.Finish(new("demo", 0, false));
        Assert.Equal("keep", File.ReadAllText(other));
        var evidence = Read(m);
        Assert.True(evidence.HasGaps);
        Assert.True(evidence.OmittedFrameCount > 0);
        Assert.DoesNotContain("outside.jpg", FileText(m, "evidence.json"));
        Assert.Throws<ArgumentException>(() => RunMonitor.NewReportDirectory(_paths, "../other", _start));
    }

    [Theory]
    [InlineData("游戏 · 短信验证码", true)]
    [InlineData("帳號登入", true)]
    [InlineData("Launcher - Sign In", true)]
    [InlineData("Game (2FA)", true)]
    [InlineData("Demo - Daily", false)]
    public void AuthenticationWindowTitlesAreExcluded(string title, bool skip)
        => Assert.Equal(skip, WindowCapturer.IsSensitiveTitle(title));

    [Fact]
    public void ScreenPixelFallbackRejectsSmallOverlaysAndPartialWindows()
    {
        System.Drawing.Rectangle client = new(0, 0, 1280, 720);
        System.Drawing.Rectangle screen = new(0, 0, 1920, 1080);
        Assert.True(WindowCapturer.IsUnobstructed(client, [screen], []));
        Assert.True(WindowCapturer.IsUnobstructed(client, [screen], [new(1280, 5, 35, 35)]));
        Assert.False(WindowCapturer.IsUnobstructed(client, [screen], [new(1230, 650, 20, 20)]));
        Assert.False(WindowCapturer.IsUnobstructed(new(-5, 0, 1280, 720), [screen], []));
    }

    [Fact]
    public void ResultFromAnotherProjectIsNeverAttached()
    {
        using var monitor = Start();
        Add(monitor, 1);
        Add(monitor, 2);
        monitor.Finish(new("other", 0, false));
        var manifest = Read(monitor);
        Assert.Empty(manifest.Frames);
        Assert.False(manifest.ProcessSucceeded);
        Assert.False(manifest.ReplayAvailable);
        Assert.True(manifest.HasGaps);
    }

    [Fact]
    public void ReplacementAfterSavingFailsDigestComparison()
    {
        using var monitor = Start();
        var image = Add(monitor, 1);
        Add(monitor, 2);
        monitor.Finish(new("demo", 0, false));
        var original = Read(monitor);
        RunReportTests.SaveSample(image, 233);
        Assert.True(RunEvidenceWriter.TryReadFrame(monitor.ReportDirectory, 1, RunFrameKinds.Game,
            Path.GetFileName(image), out var current));
        Assert.NotEqual(original.Frames[0].GameSha256, current);
        File.Delete(image);
        Assert.False(RunEvidenceWriter.TryReadFrame(monitor.ReportDirectory, 1, RunFrameKinds.Game,
            Path.GetFileName(image), out _));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void CancelErrorOrTimeoutDespiteZeroExitAreNotSuccessful(bool cancelled, bool timedOut, bool failed)
    {
        using var m = Start();
        Add(m, 1);
        m.Finish(new("demo", 0, cancelled, failed ? "launcher failed" : null) { TimedOut = timedOut });
        var evidence = Read(m);
        Assert.Single(evidence.Frames);
        Assert.False(evidence.ProcessSucceeded || evidence.ReplayAvailable);
        Assert.Equal(timedOut, evidence.TimedOut);
        Assert.DoesNotContain("脚本正常退出", FileText(m, "report.html"));
    }

    [Fact]
    public void EmptyIssueListDoesNotContradictAFailedVerdict()
    {
        var report = new RunReport(new ScriptManifest { Id = "demo", Name = "Demo" },
            ExecutionSessionMode.MainDesktop, "", _start, _start.AddSeconds(1), new("demo", 2, false), [], [], []);
        var html = RunReportWriter.Render(report);
        Assert.Contains("运行失败：退出码 2", html);
        Assert.Contains("监控未记录更多失败详情。", html);
        Assert.DoesNotContain("没有发现卡住或报错。", html);

        using var mismatch = Start();
        var other = File.ReadAllText(mismatch.Finish(new("other", 0, false)));
        Assert.Contains("项目与结果不一致", other);
        Assert.Contains("监控未记录更多失败详情。", other);

        using var failed = Start();
        var recorded = File.ReadAllText(failed.Finish(new("demo", 2, false)));
        Assert.Equal(RunIssueKind.Failed, Assert.Single(failed.Issues).Kind);
        Assert.Contains("退出码 2", recorded);
        Assert.DoesNotContain("监控未记录更多失败详情。", recorded);
        Assert.Contains("没有发现卡住或报错。", RunReportWriter.Render(report with { Result = new("demo", 0, false) }));
    }

    [Fact]
    public void DisabledReplayOrCompanionFailureProducesNoBrokenReportLinks()
    {
        foreach (var enabled in new[] { false, true })
        {
            using var m = Start(replay: enabled);
            Add(m, 1);
            if (enabled) Directory.CreateDirectory(Path.Combine(m.ReportDirectory, "replay.html"));
            m.Finish(new("demo", 0, false));
            var html = FileText(m, "report.html");
            Assert.DoesNotContain("href=\"replay.html\"", html);
            Assert.DoesNotContain("href=\"evidence.json\"", html);
            Assert.Contains("frames/00001-game.jpg", html);
            Assert.Equal(enabled, html.Contains("回放文件未能写入"));
        }
    }

    private sealed class Capturer : IWindowCapturer
    {
        public int Calls { get; private set; }
        public WindowCaptureResult? CaptureProcessWindow(IReadOnlyCollection<int> p, GameWindowSpec? e, string path)
            => throw new NotSupportedException();
        public WindowCaptureResult? CaptureMatchingWindow(GameWindowSpec spec, string path)
        {
            Calls++;
            if (Calls == 1) return null;
            if (Calls == 2) throw new IOException("window unavailable");
            if (Calls == 3) return new("blank", 160, 90, [0, 0]);
            RunReportTests.SaveSample(path);
            return new("Game", 160, 90, [133]);
        }
    }

    [Fact]
    public async Task LowSpaceBlankMissingWindowsAndFailuresResumeWithoutFillingGaps()
    {
        using var m = Start();
        Directory.CreateDirectory(m.Capture.FramesDirectory);
        var capturer = new Capturer();
        var warnings = new List<string>();
        long free = 1;
        await using var recorder = new RunFrameRecorder(capturer, m.Capture, () => [], warnings.Add, _ => free);
        await recorder.CaptureOnceAsync();
        Assert.Equal(0, capturer.Calls);
        free = 1024L * 1024 * 1024;
        for (int n = 0; n < 5; n++) await recorder.CaptureOnceAsync();
        free = 1;
        await recorder.CaptureOnceAsync();
        m.Finish(new("demo", 0, false));
        var manifest = Read(m);
        Assert.True(manifest.HasGaps && manifest.ReplayAvailable);
        Assert.Equal(7, manifest.CaptureCount);
        Assert.Equal([5, 6], manifest.Frames.Select(f => f.Sequence));
        Assert.Equal(0, manifest.MissingFileCount);
        Assert.Contains("128 MiB", Assert.Single(warnings));
    }

    private static readonly CaptureWindowIdentity BoundGame = new(12, 34, 123456789, @"D:\Sample\Game.exe");

    private sealed class BoundCapturer(Func<int, string, (WindowCaptureResult? Frame, bool Blank)> read) : IWindowCapturer
    {
        public readonly List<CaptureWindowIdentity> Bindings = [];
        public readonly List<string> Paths = [];
        public int Unbound;

        public WindowCaptureResult? CaptureBoundSample(GameWindowSpec spec, CaptureWindowIdentity identity,
            string path, out bool noPixels)
        {
            Bindings.Add(identity);
            Paths.Add(path);
            var sample = read(Paths.Count, path);
            noPixels = sample.Blank;
            return sample.Frame;
        }

        public WindowCaptureResult? CaptureProcessWindow(IReadOnlyCollection<int> ids, GameWindowSpec? skip, string path)
            => throw new NotSupportedException();
        public WindowCaptureResult? CaptureMatchingWindow(GameWindowSpec spec, string path)
        {
            Unbound++;
            return null;
        }
    }

    [Fact]
    public async Task BlankBoundSampleRecapturesFreshPixelsInTheSameSequence()
    {
        using var monitor = Start();
        var secondRead = DateTimeOffset.MinValue;
        byte[]? expected = null;
        var capturer = new BoundCapturer((n, path) =>
        {
            if (n == 2)
            {
                File.WriteAllText(path, "discard this partial capture");
                return (null, true);
            }
            RunReportTests.SaveSample(path, n * 40);
            if (n == 3)
            {
                expected = File.ReadAllBytes(path);
                secondRead = DateTimeOffset.Now;
            }
            return (new("private-window", 160, 90, [(byte)(n * 40)]), false);
        });
        await using var recorder = new RunFrameRecorder(capturer, monitor.Capture, () => [], null, _ => long.MaxValue, BoundGame);
        for (var i = 0; i < 3; ++i) await recorder.CaptureOnceAsync();
        monitor.Finish(new("demo", 0, false));
        var evidence = Read(monitor);
        Assert.False(evidence.HasGaps);
        Assert.Equal(3, evidence.CaptureCount);
        Assert.Equal([1, 2, 3], evidence.Frames.Select(f => f.Sequence));
        Assert.Equal(4, capturer.Paths.Distinct().Count());
        Assert.All(capturer.Bindings, b => Assert.Same(BoundGame, b));
        Assert.Equal(0, capturer.Unbound);
        Assert.True(evidence.Frames[1].Time >= secondRead);
        Assert.NotNull(expected);
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(monitor.Capture.FramesDirectory, "00002-game.jpg")));
        Assert.Empty(Directory.GetFiles(monitor.Capture.FramesDirectory, "*.pending"));
    }

    [Theory]
    [InlineData("rejected", 1)]
    [InlineData("io", 1)]
    [InlineData("low", 0)]
    [InlineData("low-after-blank", 1)]
    [InlineData("short-interval", 1)]
    [InlineData("still-blank", 2)]
    [InlineData("lost-binding", 2)]
    [InlineData("io-after-blank", 2)]
    [InlineData("cancel", 1)]
    [InlineData("cancel-retry", 2)]
    [InlineData("dispose", 1)]
    public async Task FailedBoundCaptureKeepsOneGapWithoutLateFiles(string reason, int calls)
    {
        using var cancel = new CancellationTokenSource();
        var frames = new List<RunFrame>();
        var capture = new RunCapture
        {
            FramesDirectory = Path.Combine(_root, "frames"),
            GameWindow = new() { Process = "Game.exe" },
            Interval = TimeSpan.FromMilliseconds(reason == "short-interval" ? 1 : 3000),
            OnFrame = frames.Add
        };
        var capturer = new BoundCapturer((n, path) =>
        {
            if (reason == "rejected" || n == 2 && reason == "lost-binding") return (null, false);
            if (reason == "io" || n == 2 && reason == "io-after-blank") throw new IOException();
            if (reason == "cancel" || n == 2 && reason == "cancel-retry")
            {
                cancel.Cancel();
                if (n == 2)
                {
                    RunReportTests.SaveSample(path);
                    return (new("private-window", 160, 90, [88]), false);
                }
            }
            return (null, true);
        });
        long Available(string _) => reason == "low" || reason == "low-after-blank" && capturer.Paths.Count > 0
            ? 1 : long.MaxValue;
        var recorder = new RunFrameRecorder(capturer, capture, () => [], null, Available, BoundGame);
        var running = recorder.CaptureOnceAsync(cancel.Token);
        if (reason == "dispose") await recorder.DisposeAsync();
        if (reason == "cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        else await running;
        await recorder.DisposeAsync();
        var gap = Assert.Single(frames);
        Assert.Equal((1, RunFrameKinds.Gap), (gap.Sequence, gap.Kind));
        Assert.Equal(calls, capturer.Paths.Count);
        Assert.Equal(0, capturer.Unbound);
        Assert.All(capturer.Bindings, b => Assert.Same(BoundGame, b));
        if (Directory.Exists(capture.FramesDirectory)) Assert.Empty(Directory.GetFiles(capture.FramesDirectory));
    }

    [Theory]
    [InlineData(true, "仍为空白")]
    [InlineData(false, "未取得图像")]
    public async Task BoundRetryReportsOnceWithoutHidingStorageErrorsOrDisclosingPrivateData(bool stillBlank, string reason)
    {
        using var monitor = Start();
        var warnings = new List<string>();
        var capturer = new BoundCapturer((n, path) =>
        {
            if (n == 5) throw new IOException($"private-window {BoundGame.Image} {path}");
            return (null, n % 2 != 0 || stillBlank);
        });
        await using var recorder = new RunFrameRecorder(capturer, monitor.Capture, () => [], warnings.Add, _ => long.MaxValue, BoundGame);
        for (var i = 0; i < 3; i++) await recorder.CaptureOnceAsync();
        Assert.Equal(5, capturer.Paths.Count);
        Assert.Collection(warnings, warning => Assert.Contains(reason, warning), warning => Assert.Contains(nameof(IOException), warning));
        Assert.DoesNotContain("private-window", string.Join("", warnings));
        Assert.DoesNotContain(BoundGame.Image, string.Join("", warnings));
        Assert.DoesNotContain(monitor.Capture.FramesDirectory, string.Join("", warnings));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("partial")]
    [InlineData("no-index")]
    [InlineData("locked")]
    [InlineData("wrong-index")]
    [InlineData("real-error")]
    [InlineData("ok")]
    public void DetachedReportsCannotDefaultToSuccessfulProcessOrClaim(string scenario)
    {
        using var monitor = Start();
        var report = monitor.Finish(new("demo", 0, false, scenario == "real-error" ? "error" : null));
        var index = Path.Combine(monitor.ReportDirectory, "evidence.json");
        if (scenario == "empty") File.WriteAllText(report, "");
        if (scenario == "partial") File.WriteAllText(report, "<html><dt>退出码</dt><dd>0</dd>");
        if (scenario == "no-index") File.Delete(index);
        if (scenario == "wrong-index") File.WriteAllText(index,
            JsonSerializer.Serialize(Read(monitor) with { ReportId = Guid.NewGuid() }));
        using var held = scenario == "locked" ? File.Open(report, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        var entry = Assert.Single(new RunHistoryStoreService(_paths).Load());
        var item = Assert.Single(entry.Items);
        Assert.Equal(scenario is not ("ok" or "real-error"), entry.IsIncomplete);
        Assert.Equal(scenario == "ok", entry.Outcome == RunHistoryOutcome.Succeeded);
        Assert.Equal(scenario == "ok", item.Status == RunHistoryItemStatus.Succeeded);
        Assert.False(RunHistoryEvidence.IsClaimed(item));
    }

    [Theory]
    [InlineData(@"running C:\Users\Sample Name\project\helper.exe")]
    [InlineData(@"running \\workstation\share\sample\project\helper.exe")]
    [InlineData("running D:/sample/tool.py")]
    public void PathsAreSuppressedInAttachedReports(string line)
        => Assert.Equal("已隐藏可能含隐私的信息", RunReportWriter.SafeText(line));

    [Fact]
    public async Task CaptureDirectoryFaultDoesNotStopTheHelperAndCanRecover()
    {
        using var monitor = Start();
        Directory.CreateDirectory(monitor.ReportDirectory);
        File.WriteAllText(monitor.Capture.FramesDirectory, "unrelated");
        var warnings = new List<string>();
        var capturer = new Capturer();
        await using var recorder = new RunFrameRecorder(capturer, monitor.Capture, () => [], warnings.Add, _ => long.MaxValue);
        recorder.Start();
        await recorder.CaptureOnceAsync();
        Assert.Single(warnings);
        Assert.Equal(0, capturer.Calls);
        Assert.Equal("unrelated", File.ReadAllText(monitor.Capture.FramesDirectory));
        File.Delete(monitor.Capture.FramesDirectory);
        for (var i = 0; i < 4; i++) await recorder.CaptureOnceAsync();
        monitor.Finish(new("demo", 0, false));
        var evidence = Read(monitor);
        Assert.True(evidence.ProcessSucceeded && evidence.HasGaps);
        Assert.Equal(5, Assert.Single(evidence.Frames).Sequence);
    }

    private sealed class SlowWindow : IWindowCapturer
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public WindowCaptureResult? CaptureProcessWindow(IReadOnlyCollection<int> p, GameWindowSpec? e, string path)
            => throw new NotSupportedException();
        public WindowCaptureResult? CaptureMatchingWindow(GameWindowSpec spec, string path)
        {
            Entered.TrySetResult();
            Resume.Task.GetAwaiter().GetResult();
            RunReportTests.SaveSample(path);
            return new("Game", 160, 90, [133]);
        }
    }

    [Fact]
    public async Task UnresponsiveWindowCannotStallTheQueueOrPublishLateFiles()
    {
        using var m = Start();
        var slow = new SlowWindow();
        var recorder = new RunFrameRecorder(slow, m.Capture, () => [], null, _ => long.MaxValue);
        recorder.Start();
        m.Capture.CaptureNow!.Invoke();
        try
        {
            await slow.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await recorder.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(recorder.Drained);
            Assert.Null(m.Capture.CaptureNow);
            m.Finish(new("demo", 0, true));
            var manifest = Read(m);
            Assert.True(manifest.HasGaps);
            Assert.Equal(1, manifest.CaptureCount);
            Assert.Empty(manifest.Frames);
        }
        finally
        {
            slow.Resume.TrySetResult();
            // The capture lock also acts as a barrier after the stalled native call returns.
            await recorder.CaptureOnceAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Empty(Directory.GetFiles(m.Capture.FramesDirectory));
        Assert.Empty(Read(m).Frames);
    }

    private sealed class MomentaryReward : IWindowCapturer
    {
        public readonly TaskCompletionSource Captured = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls;
        public WindowCaptureResult? CaptureProcessWindow(IReadOnlyCollection<int> p, GameWindowSpec? e, string path)
            => throw new NotSupportedException();

        public WindowCaptureResult? CaptureMatchingWindow(GameWindowSpec spec, string path)
        {
            var call = Interlocked.Increment(ref Calls);
            RunReportTests.SaveSample(path, call);
            if (call == 2) Captured.TrySetResult();
            return new("Game", 160, 90, [133]);
        }
    }

    [Fact]
    public async Task ExplicitSnapshotImmediatelyAfterPeriodicCaptureTakesOnlyOneExtraSample()
    {
        using var m = Start();
        var fake = new MomentaryReward();
        var recorder = new RunFrameRecorder(fake, m.Capture, () => [], null, _ => long.MaxValue);
        recorder.Start();
        await recorder.CaptureOnceAsync();
        recorder.ObserveOutput(" OK_MANAGER_CAPTURE_NOW");
        recorder.ObserveOutput("OK_MANAGER_CAPTURE_NOW ");
        recorder.ObserveOutput("[INFO] OK_MANAGER_CAPTURE_NOW");
        recorder.ObserveOutput("ok_manager_capture_now");
        Assert.False(fake.Captured.Task.IsCompleted);
        for (var i = 0; i < 1000; ++i) recorder.ObserveOutput("OK_MANAGER_CAPTURE_NOW");
        await fake.Captured.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await recorder.DisposeAsync();
        Assert.True(recorder.Drained);
        recorder.ObserveOutput("OK_MANAGER_CAPTURE_NOW");
        m.Finish(new("demo", 0, false));
        var evidence = Read(m);
        Assert.Equal(2, fake.Calls);
        Assert.Equal(2, evidence.FrameCount);
        Assert.True(evidence.Frames[1].Time - evidence.Frames[0].Time < TimeSpan.FromSeconds(2));
        Assert.False(evidence.HasGaps);
    }

    [Theory]
    [InlineData("PID")]
    [InlineData("HWND")]
    [InlineData("CREATED")]
    [InlineData("IMAGE")]
    public async Task OfficialWindowBindingCannotFallBackToAnUnboundWindow(string changed)
    {
        using var m = Start();
        var process = new System.Diagnostics.ProcessStartInfo();
        process.Environment["OK_MANAGER_CLIENT_PID"] = "12";
        process.Environment["OK_MANAGER_CLIENT_HWND"] = "34";
        process.Environment["OK_MANAGER_CLIENT_CREATED"] = "123456789";
        process.Environment["OK_MANAGER_CLIENT_IMAGE"] = @"D:\Sample\Game.exe";
        Assert.True(CaptureWindowIdentity.FromHelper(process).Matches(12, 34, 123456789, @"d:\sample\game.exe"));
        process.Environment["OK_MANAGER_CLIENT_" + changed] = changed == "IMAGE" ? @"D:\Other\Game.exe" : "123";
        Assert.False(CaptureWindowIdentity.FromHelper(process).Matches(12, 34, 123456789, @"d:\sample\game.exe"));
        process.Environment.Remove("OK_MANAGER_CLIENT_" + changed);
        Assert.False(CaptureWindowIdentity.FromHelper(process).Matches(12, 34, 123456789, @"d:\sample\game.exe"));
        var fake = new Capturer();
        await using var recorder = new RunFrameRecorder(fake, m.Capture, () => [], officialHelper: process);
        await recorder.CaptureOnceAsync();
        Assert.Equal(0, fake.Calls);
        m.Finish(new("demo", 0, false));
        Assert.True(Read(m).HasGaps);
        Assert.DoesNotContain("Sample", FileText(m, "evidence.json"));
    }

    public void Dispose()
    {
        _logs.Dispose();
        Directory.Delete(_root, true);
    }
}

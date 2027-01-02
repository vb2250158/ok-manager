using System.Diagnostics;
using System.Text.Json;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherSilverRestartTests
{
    private static readonly Window Client = new(11, 22, 33, Path.GetFullPath("game/SilverPalaceClient-Win64-Shipping.exe"));
    private static readonly string Nonce = Guid.NewGuid().ToString("N");
    private static readonly string Proof = new('b', 64);
    private static readonly string Line = $"{SilverUpdateReply.Marker} 11 22 33 {Nonce} {Proof} 123 98765";
    private static readonly OfficialLauncherProfile Profile = new(Path.GetFullPath("bin/Launcher.exe"), Client.Image,
        Path.GetFullPath("bin/1.2.3.4/SilverPalaceLauncherCN.exe"), UiLauncherSha256: new string('A', 64))
    { RestartAfterSilverUpdate = true };
    private static readonly DateTimeOffset Time = new(new DateTime(2030, 3, 8, 3, 59, 59, DateTimeKind.Local));
    private static readonly DailyAttemptScope Scope = new("ok-spa", "AutoDailyTask",
        QueueAttempt.KeyFor(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop)), Guid.NewGuid().ToString("N"),
        DailyResetSchedule.GetLogicalDate(Time, 4), 4);

    private static SilverUpdateReply Read(params string[] lines)
    {
        var reply = new SilverUpdateReply(Client, Nonce);
        foreach (var line in lines) reply.Observe(line);
        return reply;
    }

    [Fact]
    public void OnlyOneBoundTerminalReceiptAfterACompleteDrain()
    {
        var reply = Read("startup", "OK_MANAGER_CAPTURE_NOW", Line, "");
        Assert.True(reply.Accept(75, true, true, 0));
        foreach (var code in new[] { -1, 0, 1, 2, 73 }) Assert.False(reply.Accept(code, true, true, 0));
        Assert.False(reply.Accept(75, false, true, 0));
        Assert.False(reply.Accept(75, true, false, 0));
        Assert.False(reply.Accept(75, true, true, null));
        Assert.False(reply.Accept(75, true, true, 1));
        Assert.False(Read().Accept(75, true, true, 0));
        Assert.False(Read("更新已完成，请重新启动游戏").Accept(75, true, true, 0));
        Assert.False(Read(Line, Line).Accept(75, true, true, 0));
        Assert.False(Read(Line, "later").Accept(75, true, true, 0));
        foreach (var conflict in new[] { "OK_MANAGER_WORKER_RETURNED ok-spa", "OK_MANAGER_CLIENT_IDLE",
                     "OK_MANAGER_SP_WINDOW handoff changed", "OK_MANAGER_PENDING prepared",
                     "OK_MANAGER_RELEASE_IDLE_V1 123 98765 finished", " " + Line })
            Assert.False(Read(conflict, Line).Accept(75, true, true, 0));
        foreach (var invalid in new[] { Line.Replace(Nonce, Guid.NewGuid().ToString("N")), Line.Replace(Proof, "a"),
                     Line.Replace(Proof, Proof.ToUpperInvariant()), Line.Replace("11 22 33", "12 22 33"),
                     Line.Replace("11 22 33", "11 23 33"), Line.Replace("11 22 33", "11 22 34"), Line + " ",
                     Line.Replace("123 98765", "4294967296 98765"), Line.Replace("123 98765", "123 +98765") })
            Assert.False(Read(invalid).Accept(75, true, true, 0));
    }

    private const string Handoff = "OK_MANAGER_SP_WINDOW handoff ";
    private const string Dispatch = "OK_MANAGER_SP_WINDOW dispatch ";
    private const string Capture = "OK_MANAGER_CAPTURE_NOW";

    [Theory]
    [InlineData("hidden", null)]
    [InlineData("hung", null)]
    [InlineData(null, "hidden")]
    [InlineData(null, "hung")]
    [InlineData("hidden", "hidden")]
    [InlineData("hidden", "hung")]
    [InlineData("hung", "hidden")]
    [InlineData("hung", "hung")]
    public void RecoveredWindowBeforeCaptureStillNeedsTheBoundUpdateReceipt(string? first, string? second)
    {
        var lines = new List<string>();
        if (first != null) lines.AddRange([Handoff + first, Handoff + "recovered"]);
        lines.Add("starting");
        if (second != null) lines.AddRange([Dispatch + second, Dispatch + "recovered"]);
        lines.Add(Capture);
        Assert.False(Read([.. lines]).Accept(75, true, true, 0));
        var reply = Read([.. lines, Line]);
        Assert.True(reply.Accept(75, true, true, 0));
        Assert.True(reply.Fresh(98765, 123));
        Assert.False(reply.Fresh(98765, 124));
        Assert.False(reply.Fresh(103766, 123));
        Assert.False(reply.Accept(0, true, true, 0));
        Assert.False(reply.Accept(75, false, true, 0));
        Assert.False(reply.Accept(75, true, false, 0));
        Assert.False(reply.Accept(75, true, true, 1));
        Assert.False(Read([.. lines, Line.Replace("11 22 33", "11 23 33")]).Accept(75, true, true, 0));
        Assert.False(Read([.. lines, Line, "later"]).Accept(75, true, true, 0));
    }

    [Fact]
    public void InterruptedOrOutOfOrderWindowDiagnosticsCannotAuthorizeRestart()
    {
        const string hidden = Handoff + "hidden", ready = Handoff + "recovered";
        const string hung = Dispatch + "hung", restored = Dispatch + "recovered";
        string[][] invalid =
        [
            [hidden], [hung], [ready], [restored], [hidden, restored], [hung, ready],
            [hidden, "", ready], [hidden, "startup", ready], [hidden, Capture, ready],
            [hidden, hung, ready, restored], [hidden, ready, hidden, ready], [hung, restored, hung, restored],
            [hung, restored, hidden, ready], [Capture, hidden, ready], [Capture, hung, restored],
            [Handoff + "changed", ready], [Dispatch + "gone", restored], [" " + hidden, ready],
            [hidden, ready + " "], [hidden + " extra", ready], [hidden, ready, "OK_MANAGER_PENDING prepared"],
            ["OK_MANAGER_SP_WINDOW sdk hung", "OK_MANAGER_SP_WINDOW sdk recovered"],
            ["OK_MANAGER_SP_WINDOW world hidden", "OK_MANAGER_SP_WINDOW world recovered"],
            ["OK_MANAGER_SP_WINDOW device hidden", "OK_MANAGER_SP_WINDOW device recovered"]
        ];
        foreach (var lines in invalid)
            Assert.False(Read([.. lines, Capture, Line]).Accept(75, true, true, 0), string.Join(" / ", lines));
        Assert.False(Read(hidden, ready, Line).Accept(75, true, true, 0));
        Assert.False(Read(Capture, Line, hidden, ready).Accept(75, true, true, 0));
    }

    [Theory]
    [InlineData(98764, 123, false)]
    [InlineData(98765, 123, true)]
    [InlineData(103765, 123, true)]
    [InlineData(103766, 123, false)]
    [InlineData(98765, 124, false)]
    public void FreshnessIsMeasuredFromTheGameFrame(int now, int input, bool fresh) =>
        Assert.Equal(fresh, Read(Line).Fresh((ulong)now, (uint)input));

    [Fact]
    public void TheRecordingMustCoverTheUpdate()
    {
        var reply = Read(Line);
        Assert.False(reply.HasRecentFrame(0));
        Assert.False(reply.HasRecentFrame(93764));
        Assert.True(reply.HasRecentFrame(93765));
        Assert.True(reply.HasRecentFrame(103765));
        Assert.False(reply.HasRecentFrame(103766));
    }

    [Fact]
    public void OnlyTheSameOwnedLauncherCanBeReleasedAfterASecondVerifiedClick()
    {
        var config = Profile with { CloseStartedClient = true, CloseOwnedLauncher = true };
        var host = new Window(81, 82, 83, Profile.UiLauncherPath!);
        var opened = new StartupOrigin(host, 85);
        var owned = new SilverSession(config, host);
        Assert.Same(owned, SilverRestart.Transfer(config, opened, Client, owned)!.OwnedSilver);
        Assert.Null(SilverRestart.Transfer(config, opened, Client, null)!.OwnedSilver);
        Assert.Null(SilverRestart.Transfer(config, opened, Client, owned with { Host = host with { Pid = 35 } })!.OwnedSilver);
        Assert.Null(SilverRestart.Transfer(config with { CloseOwnedLauncher = false }, opened, Client, owned)!.OwnedSilver);
        Assert.Null(SilverRestart.Transfer(config with { CloseStartedClient = false }, opened, Client, owned));
        Assert.Null(SilverRestart.Transfer(config, null, Client, owned));
    }

    [Fact]
    public async Task InheritedSwitchesAreRemovedAndReentryCannotRequestAnotherCheck()
    {
        var helper = new ProcessStartInfo("python.exe");
        helper.Environment[SilverUpdateReply.Check] = "1";
        helper.Environment[SilverUpdateReply.Scope] = "old";
        helper.Environment[SilverUpdateReply.Resume] = "old";
        Assert.Null(await PrepareHelperAsync("ok-spa", null, helper, default));
        Assert.False(helper.Environment.ContainsKey(SilverUpdateReply.Check));
        Assert.False(helper.Environment.ContainsKey(SilverUpdateReply.Scope));
        Assert.False(helper.Environment.ContainsKey(SilverUpdateReply.Resume));
        var reply = Read(Line);
        reply.Bind(helper, false);
        Assert.Equal(Nonce, helper.Environment[SilverUpdateReply.Scope]);
        Assert.Equal("1", helper.Environment[SilverUpdateReply.Check]);
        Assert.False(helper.Environment.ContainsKey(SilverUpdateReply.Resume));
        reply.Bind(helper, true);
        Assert.Equal(Nonce, helper.Environment[SilverUpdateReply.Scope]);
        Assert.False(helper.Environment.ContainsKey(SilverUpdateReply.Check));
        Assert.Equal(Proof, helper.Environment[SilverUpdateReply.Resume]);
        Assert.Throws<InvalidOperationException>(() => Read().Bind(helper, true));
    }

    [Theory]
    [InlineData("-t 1 -e --headless", true)]
    [InlineData("-t 1 -e --headless -r 1920x1080", true)]
    [InlineData("-t 1 -e --headless -t 2", false)]
    [InlineData("-t 1 -e --headless -r 0x720", false)]
    [InlineData("-t 2 -e --headless", false)]
    [InlineData("-t 1 -e --headlessX", false)]
    public void OnlyTheBoundDailyCommand(string tail, bool allowed)
    {
        var file = Path.GetFullPath("custom/attach-only/ok-spa.py");
        var helper = new ProcessStartInfo("python.exe", $"-I -B -X utf8 -u \"{file}\" {tail}")
        { RedirectStandardOutput = true };
        Assert.Equal(allowed, SilverRestart.DailyEntry(helper, file));
        Assert.False(SilverRestart.DailyEntry(helper, file + ".other"));
    }

    [Fact]
    public void ExplicitMainDesktopDailyOnlyOnTheSameGameDay()
    {
        var capture = new RunCapture { FramesDirectory = Path.GetFullPath("frames"), OnFrame = _ => { },
            GameWindow = new() { Process = Path.GetFileName(Client.Image) } };
        var ordinary = new ScriptManifest { Id = "ok-spa" }.WithStartReceipt(_ => { }, Scope);
        var daily = ordinary.ForOfficialClient();
        Assert.True(SilverRestart.Eligible(daily, Profile, capture, Time));
        Assert.False(SilverRestart.Eligible(ordinary, Profile, capture, Time));
        Assert.False(SilverRestart.Eligible(daily, Profile, capture, Time.AddSeconds(1)));
        Assert.False(SilverRestart.Eligible(daily, Profile, null, Time));
        Assert.False(SilverRestart.Eligible(daily, Profile with { UiLauncherSha256 = null }, capture, Time));
        Assert.False(SilverRestart.Eligible(daily, Profile with { RestartAfterSilverUpdate = false }, capture, Time));
        Assert.False(JsonSerializer.Deserialize<OfficialLauncherProfile>("{}")!.RestartAfterSilverUpdate);
        foreach (var other in new[] { Scope with { ScriptId = "ok-ap" }, Scope with { AccountKey = null },
                     Scope with { TargetKey = "child" }, Scope with { TaskName = "Other" } })
            Assert.False(SilverRestart.Eligible(daily.WithStartReceipt(_ => { }, other), Profile, capture, Time));
    }

    [Fact]
    public void OldWorkersAndChangedBindingsCannotAuthorizeAContinuation()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(root.FullName);
            string FilePath(string folder, string name) =>
                Path.Combine(Directory.CreateDirectory(Path.Combine(root.FullName, "custom", folder)).FullName, name);
            var launcher = FilePath("official-launchers", "ok-spa.json");
            var config = JsonSerializer.Serialize(Profile, AgentMessage.JsonOptions);
            File.WriteAllText(launcher, config, System.Text.Encoding.UTF8);
            var claims = FilePath("claim-profiles", "ok-spa.json");
            File.WriteAllText(claims, JsonSerializer.Serialize(new DailyClaimProfile("ok-spa", 4,
                [new(Scope.TargetKey, true, Scope.AccountKey!, null)], ["AutoDailyTask"], null, null, null)));
            var entry = FilePath("attach-only", "ok-spa.py");
            File.WriteAllText(entry, "pass");
            var worker = FilePath("attach-only", "manager_attach.py");
            File.WriteAllText(worker, "# OK_MANAGER_SPA_UPDATE_PROOF_V10\n");
            Assert.Null(SilverRestart.Binding(paths, Scope, Profile));
            File.WriteAllText(worker, "pass\r\n# OK_MANAGER_SPA_UPDATE_PROOF_V1\r\n");
            var binding = SilverRestart.Binding(paths, Scope, Profile);
            Assert.NotNull(binding);
            File.WriteAllText(launcher, config);
            var withoutBom = SilverRestart.Binding(paths, Scope, Profile);
            Assert.NotNull(withoutBom);
            Assert.NotEqual(binding, withoutBom);
            binding = withoutBom;
            Assert.Null(SilverRestart.Binding(paths, Scope with { AccountKey = Guid.NewGuid().ToString("N") }, Profile));
            Assert.Null(SilverRestart.Binding(paths, Scope with { ResetHour = 5 }, Profile));
            Assert.Equal(binding, SilverRestart.Binding(paths, Scope with { ResetHour = 0 }, Profile, 0));
            Assert.Null(SilverRestart.Binding(paths, Scope with { ResetHour = 5 }, Profile, 0));
            Assert.Null(SilverRestart.Binding(paths, Scope with { AccountKey = "wrong", ResetHour = 0 }, Profile, 0));
            Assert.Null(SilverRestart.Binding(paths, Scope, Profile with { RestartAfterSilverUpdate = false }));
            File.AppendAllText(entry, "\npass");
            Assert.NotEqual(binding, SilverRestart.Binding(paths, Scope, Profile));
            File.WriteAllText(claims, "{}");
            Assert.Null(SilverRestart.Binding(paths, Scope, Profile));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void OnlyAStableExitOfBothProcessesAllowsStartingAndAnySuccessorBlocksFurtherStarts()
    {
        var state = new SilverRestart.Reentry();
        for (var i = 0; i < 6; i++)
        {
            Assert.False(state.MayStart(false, false, false, false));
            Assert.False(state.MayStart(true, false, true, false));
        }
        Assert.False(state.MayStart(true, false, false, false));
        Assert.False(state.MayStart(true, false, false, false));
        Assert.True(state.MayStart(true, false, false, false));
        foreach (var bootstrap in new[] { true, false })
        {
            var self = new SilverRestart.Reentry();
            Assert.False(self.MayStart(true, !bootstrap, false, bootstrap));
            for (var i = 0; i < 6; i++) Assert.False(self.MayStart(true, false, false, false));
        }
        var next = Client with { Pid = 55, Handle = 66, Created = 77 };
        Assert.True(SilverRestart.NewWindow(Client, next));
        Assert.False(SilverRestart.NewWindow(Client, next with { Pid = Client.Pid }));
        Assert.False(SilverRestart.NewWindow(Client, next with { Handle = Client.Handle }));
        Assert.False(SilverRestart.NewWindow(Client, next with { Created = Client.Created }));
        Assert.False(SilverRestart.NewWindow(Client, next with { Image = Profile.LauncherPath }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReusedOfficialWindowGetsAtMostOneStartAndCancellationNeverClicks(bool cancel)
    {
        using var stop = new CancellationTokenSource();
        var host = new Window(81, 82, 83, Profile.UiLauncherPath!);
        var button = new SilverButton(Profile, host, 10, 20, 200, 80);
        var next = Client with { Pid = 55, Handle = 66, Created = 100 };
        var starts = 0;
        int index = 0;
        Observation Inspect()
        {
            if (cancel) stop.Cancel();
            return ++index <= 4 ? new(Step.Start, Silver: button) : new(Step.Ready, Client: next);
        }
        Task<Window> Work() => WaitForClientAsync(Inspect, _ => Task.CompletedTask, _ => { }, stop.Token,
            press: (current, _) => { Assert.Equal(button, current); starts++; return true; });
        if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(Work);
        else Assert.Equal(next, await Work());
        Assert.Equal(cancel ? 0 : 1, starts);
    }

    [Fact]
    public void ThinnedReportStillKeepsBothSidesOfTheRestartAcrossAGap()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var paths = new AppPaths(folder.FullName);
            using var logs = new LogHubService(paths);
            using var monitor = new RunMonitor(new ScriptManifest { Id = "ok-spa", Name = "Demo" },
                ExecutionSessionMode.MainDesktop, "demo", RunMonitor.NewReportDirectory(paths, "ok-spa", DateTimeOffset.Now),
                new(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), KeepAllFrames: false), logs);
            Directory.CreateDirectory(monitor.Capture.FramesDirectory);
            foreach (var i in new[] { 1, 2, 3, 5, 6, 7 })
            {
                var name = $"{i:D5}-game.jpg";
                using var bitmap = new System.Drawing.Bitmap(160, 90);
                bitmap.Save(Path.Combine(monitor.Capture.FramesDirectory, name), System.Drawing.Imaging.ImageFormat.Jpeg);
                monitor.AddFrame(new(i, DateTimeOffset.Now, RunFrameKinds.Game, name, 160, 90, .1, null));
            }
            monitor.Capture.BeforeRestart = 3;
            monitor.Finish(new("ok-spa", 0, false));
            var json = File.ReadAllText(Path.Combine(monitor.ReportDirectory, "evidence.json"));
            var evidence = JsonSerializer.Deserialize<RunEvidenceManifest>(json)!;
            Assert.Equal(monitor.ReportId, evidence.ReportId);
            Assert.Equal(new[] { 1, 3, 5, 7 }, evidence.Frames.Select(f => f.Sequence));
            Assert.True(RunEvidenceWriter.ReplayMatches(evidence,
                File.ReadAllText(Path.Combine(monitor.ReportDirectory, "replay.html"))));
        }
        finally { folder.Delete(true); }
    }

    private sealed class Images : IWindowCapturer
    {
        public WindowCaptureResult? CaptureProcessWindow(IReadOnlyCollection<int> ids, GameWindowSpec? spec, string path)
            => throw new NotSupportedException();
        public WindowCaptureResult? CaptureMatchingWindow(GameWindowSpec spec, string path) => throw new NotSupportedException();
        public WindowCaptureResult? CaptureBoundWindow(GameWindowSpec spec, CaptureWindowIdentity identity, string path)
        {
            File.WriteAllText(path, identity.ProcessId.ToString());
            return new("", 16, 16, [100]);
        }
    }

    [Fact]
    public async Task BothWindowIdentitiesUseOneMonotonicRecordingWithoutOverwritingTheFirst()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var frames = new List<RunFrame>();
            var capture = new RunCapture { GameWindow = new() { Process = "game.exe" },
                OnFrame = frames.Add, FramesDirectory = folder.FullName };
            RunFrameRecorder Recorder(int pid) => new(new Images(), capture, () => [], null, _ => long.MaxValue,
                new(pid, 22, 33, Client.Image));
            await using var first = Recorder(11);
            await using var second = Recorder(55);
            await first.CaptureOnceAsync();
            await first.CaptureOnceAsync();
            Assert.Throws<InvalidOperationException>(() => second.ContinueAfter(first));
            await first.DisposeAsync();
            second.ContinueAfter(first);
            await second.CaptureOnceAsync();
            Assert.Equal(new[] { 1, 2, 3 }, frames.Select(f => f.Sequence));
            Assert.Equal(2, first.LastGameSequence);
            Assert.Equal(3, second.LastGameSequence);
            Assert.Equal("11", File.ReadAllText(Path.Combine(folder.FullName, frames[1].FileName)));
            Assert.Equal("55", File.ReadAllText(Path.Combine(folder.FullName, frames[2].FileName)));
        }
        finally { folder.Delete(true); }
    }
}

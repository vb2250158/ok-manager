using System.Diagnostics;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherWeGameResourceTests
{
    private const string Tag = "a1b2c3d4";
    private const string Id = Tag + " 9 31";
    private const string Progress = "OK_MANAGER_NK_PROGRESS " + Id + " ";
    private const string Ready = "OK_MANAGER_NK_READY " + Id;
    private const string Restart = "OK_MANAGER_NK_RESTART_REQUIRED " + Id;
    private static readonly Window First = new(9, 19, 31, "nikke.exe");
    private static readonly Window Next = new(10, 20, 44, "nikke.exe");
    private static readonly Window Owner = new(5, 0, 6, "wegame.exe");
    private static readonly Window Browser = new(7, 17, 41, "browser.exe");

    [Theory]
    [InlineData(2, "Unconfirmed")]
    [InlineData(90, "PermitRejected")]
    [InlineData(91, "ContextRejected")]
    [InlineData(92, "FirstFrameRejected")]
    [InlineData(93, "LobbyRecheckRejected")]
    [InlineData(94, "ReadyStoreRejected")]
    [InlineData(95, "ReplyRejected")]
    public void FailureHintsAreNeitherReadyNorChildOutput(int code, string reason)
    {
        var messages = new List<string>();
        using (var trace = new ResourceTrace(messages.Add, default, true))
        {
            trace.At(ResourceStage.Receipt);
            trace.Exited(code);
        }
        Assert.Matches($@"^event=WG_Resource stage=Receipt reason={reason} elapsedMs=[0-9]+ exit={code}$",
            Assert.Single(messages));
        var reply = new ResourceReply(Tag, First, true);
        Assert.True(reply.Consume(Ready, () => { }));
        Assert.Throws<InvalidOperationException>(() => reply.RestartRequired(new ProcessResult(code, "", "")));
    }

    [Fact]
    public void OnlyObservationFailuresHaveObserverHints()
    {
        var messages = new List<string>();
        using (var trace = new ResourceTrace(messages.Add, default, false))
        {
            trace.At(ResourceStage.Receipt);
            trace.Exited(92);
        }
        Assert.Contains("reason=Unconfirmed ", Assert.Single(messages));
        using (var ready = new ResourceTrace(messages.Add, default, true)) ready.Complete();
        Assert.Single(messages);
        using var brokenSink = new ResourceTrace(_ => throw new Exception(), default, true);
    }

    [Fact]
    public void ResourceReadyConsumesOnlyThisRunsForegroundRequest()
    {
        var profile = new OfficialLauncherProfile(Owner.Image, First.Image, HandoffForeground: true);
        var handoff = new DesktopHandoff(profile);
        Assert.Same(profile, handoff.Requested);
        handoff.ResourceReady();
        Assert.Null(handoff.Requested);
        Assert.True(profile.HandoffForeground);
        Assert.Same(profile, new DesktopHandoff(profile).Requested);
        Assert.Null(new DesktopHandoff(profile with { HandoffForeground = false }).Requested);
        Assert.Null(new DesktopHandoff(null).Requested);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(27)]
    public void HeldInputPreventsResourceHandoff(int held)
    {
        var quiet = new ResourceQuiet(() => 17, key => (short)(key == held ? -1 : 0));
        Assert.Throws<InvalidOperationException>(quiet.Check);
    }

    [Fact]
    public void OneInterveningInputOrAnUnavailableSampleRejectsTheOriginalHandoff()
    {
        Assert.Throws<InvalidOperationException>(() => new ResourceQuiet(() => null, _ => 0));
        uint? tick = uint.MaxValue;
        var quiet = new ResourceQuiet(() => tick, _ => 0);
        quiet.Check();
        tick = 0;
        Assert.Throws<InvalidOperationException>(quiet.Check);
        Assert.Throws<InvalidOperationException>(quiet.Check);
        var next = new ResourceQuiet(() => tick, _ => 0);
        next.Check();
        tick = null;
        Assert.Throws<InvalidOperationException>(next.Check);
    }

    [Theory]
    [InlineData(100, 100, 1200100, 150000)]
    [InlineData(150099, 100, 1200100, 1)]
    [InlineData(150100, 100, 1200100, 0)]
    [InlineData(1199999, 1199999, 1200000, 1)]
    [InlineData(1200000, 1199999, 1200000, 0)]
    [InlineData(56, 57, 60, 0)]
    public void AnObservationCannotResetTheFullBudget(int now, int last, int deadline, int remaining) =>
        Assert.Equal(remaining, ResourceGuardMilliseconds((ulong)now, (ulong)last, (ulong)deadline));

    [Fact]
    public void OnlyTheVersionedDedicatedEntryAcceptsPreparation()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "custom", "attach-only"));
            var file = Path.Combine(folder.FullName, "custom-ok-nikke-cn.py");
            var helper = new ProcessStartInfo(Path.Combine(root.FullName, "python.exe"),
                "-I -B -X utf8 -u \"" + file + "\"") { UseShellExecute = false };
            foreach (var first in new[] { "", "# old", " # OK_MANAGER_NK_RESOURCE_PROBE_V1" })
            {
                File.WriteAllText(file, first + "\npass");
                Assert.Null(OpenWeGameProbe(helper));
            }
            foreach (var version in new[] { "V1", "V11", "V2x", "V3" })
            {
                File.WriteAllText(file, "# OK_MANAGER_NK_RESOURCE_PROBE_" + version + "\npass");
                Assert.Throws<InvalidOperationException>(() => OpenWeGameProbe(helper));
            }
            File.WriteAllText(file, "# OK_MANAGER_NK_RESOURCE_PROBE_V2\npass");
            using (var locked = OpenWeGameProbe(helper))
            {
                Assert.NotNull(locked);
                Assert.Throws<IOException>(() => File.WriteAllText(file, "changed"));
            }
            helper.Arguments += " --extra";
            Assert.Null(OpenWeGameProbe(helper));
        }
        finally
        {
            var folder = Path.Combine(root.FullName, "custom", "attach-only");
            File.Delete(Path.Combine(folder, "custom-ok-nikke-cn.py"));
            Directory.Delete(folder);
            Directory.Delete(Path.Combine(root.FullName, "custom"));
            root.Delete();
        }
    }

    [Fact]
    public void NewProbeAndActualHelperCannotInheritOldClientOrProbeContext()
    {
        var initial = ResourceEnvironment(Owner, First, null, Tag, 145, 20818);
        var replacement = ResourceEnvironment(Owner, Next, First, Tag, 145, 20818);
        Assert.False(initial.ContainsKey("OK_MANAGER_NK_PREVIOUS_PID"));
        Assert.Equal("20818", initial["OK_MANAGER_NK_PREPARE_DAY"]);
        Assert.Equal("20818", replacement["OK_MANAGER_NK_PREPARE_DAY"]);
        Assert.False(initial.ContainsKey("OK_MANAGER_NK_READY_TAG"));
        Assert.Equal("0", initial["OK_MANAGER_NK_REENTRY"]);
        Assert.Equal("1", replacement["OK_MANAGER_NK_REENTRY"]);
        Assert.Equal("9", replacement["OK_MANAGER_NK_PREVIOUS_PID"]);
        Assert.Equal("31", replacement["OK_MANAGER_NK_PREVIOUS_CREATED"]);
        Assert.Equal("10", replacement["OK_MANAGER_CLIENT_PID"]);
        Assert.Equal("20", replacement["OK_MANAGER_CLIENT_HWND"]);
        Assert.Equal("44", replacement["OK_MANAGER_CLIENT_CREATED"]);
        foreach (var field in new[] { "SCRIPT_ID", "LAUNCHER_PID", "LAUNCHER_CREATED", "LAUNCHER_IMAGE",
            "PROBE_OWNER", "STARTUP_UPDATE_TAG", "STARTUP_DEADLINE_MS" })
            Assert.Equal(initial["OK_MANAGER_" + field], replacement["OK_MANAGER_" + field]);
        var actual = ClientEnvironment("custom-ok-nikke-cn", Next);
        Assert.Equal(5, actual.Count);
        Assert.Equal("10", actual["OK_MANAGER_CLIENT_PID"]);
    }

    [Theory]
    [InlineData("download 0 21000")]
    [InlineData("download 1.1 21000")]
    [InlineData("download 301 21502")]
    [InlineData("download -1 21501")]
    [InlineData("download 21502 21501")]
    [InlineData("download 34 21501")]
    [InlineData("download 1 21501")]
    [InlineData("download 35 21501 extra")]
    [InlineData("download 1 0")]
    [InlineData("prompt 35 21501")]
    [InlineData("verify 35 21501")]
    [InlineData("unpack 1 2147483648")]
    public void InvalidProgressNeverExtendsTheWatchdog(string value)
    {
        int advanced = 0;
        var reply = new ResourceReply(Tag, First, false);
        Assert.True(reply.Consume(Progress + "download 34 21501", () => advanced++));
        Assert.False(reply.Consume(Progress + value, () => advanced++));
        Assert.False(reply.Consume(Ready, () => advanced++));
        Assert.Throws<InvalidOperationException>(() => reply.RestartRequired(new(0, "", "")));
        Assert.Equal(1, advanced);
    }

    [Theory]
    [InlineData("wrongtag")]
    [InlineData("oldpid")]
    [InlineData("oldtime")]
    [InlineData("ambiguous")]
    [InlineData("noise")]
    [InlineData("stderr")]
    [InlineData("tail")]
    [InlineData("exit")]
    [InlineData("reentry")]
    [InlineData("missing")]
    [InlineData("backwards")]
    public void IncompleteOrConflictingOutputCannotRestart(string condition)
    {
        var reply = new ResourceReply(Tag, First, condition == "reentry");
        bool Read(string line) => reply.Consume(line, () => { });
        if (condition == "backwards")
        {
            Assert.True(Read(Progress + "unpack 12 17000"));
            Assert.False(Read(Progress + "download 110 21501"));
        }
        if (condition != "missing")
            Read(condition switch
            {
                "wrongtag" => Restart.Replace(Tag, "other"),
                "oldpid" => Restart.Replace(" 9 ", " 10 "),
                "oldtime" => Restart + "0",
                "noise" => Restart + " extra",
                _ => Restart
            });
        if (condition == "ambiguous") Assert.False(Read(Ready));
        var result = new ProcessResult(condition == "exit" ? 0 : 73, condition == "tail" ? Ready : "",
            condition == "stderr" ? Ready : "");
        Assert.Throws<InvalidOperationException>(() => reply.RestartRequired(result));
    }

    [Fact]
    public void TwoDistinctCountersCannotBeMistakenForFinalCompletion()
    {
        int advanced = 0;
        var reply = new ResourceReply(Tag, First, false);
        foreach (var progress in new[] { "download 501 21501", "download 21427 21501",
            "unpack 458 20444", "unpack 20444 20444" })
            Assert.True(reply.Consume(Progress + progress, () => advanced++));
        Assert.Throws<InvalidOperationException>(() => reply.RestartRequired(new(73, "", "")));
        Assert.True(reply.Consume(Restart, () => advanced++));
        Assert.True(reply.RestartRequired(new(73, "", "")));
        Assert.Equal(4, advanced);
        var next = new ResourceReply(Tag, Next, true);
        Assert.True(next.Consume("OK_MANAGER_NK_READY " + Tag + " 10 44", () => advanced++));
        Assert.False(next.RestartRequired(new(0, "", "")));
    }

    [Fact]
    public void ClientMustBeDistinctAndBornAfterExit()
    {
        Assert.True(Replacement(First, Next, 38));
        foreach (var bad in new[] { Next with { Created = 38 }, Next with { Created = 35 },
            Next with { Pid = First.Pid }, Next with { Handle = First.Handle }, Next with { Handle = 0 },
            Next with { Image = "other.exe" } })
            Assert.False(Replacement(First, bad, 38));
        Assert.False(Replacement(First, Next, 26));
    }

    [Theory]
    [InlineData("start")]
    [InlineData("lateClient")]
    [InlineData("cancel")]
    [InlineData("hidden")]
    [InlineData("automatic")]
    public void ReentryAllowsAtMostOneExistingPageStart(string mode)
    {
        int clicks = 0;
        var state = new WeGameReentry(100);
        using var stop = new CancellationTokenSource();
        bool clear = true;
        Observation Read(Step step, long now, bool running = false) =>
            state.Inspect(running, now, () => step == Step.Ready ? new(step, Client: Next) :
                new(step, () => clicks++, LauncherOwner: Owner), () => clear, stop.Token);
        Assert.True(state.Pin(Browser));
        Assert.False(state.Pin(Browser with { Created = 42 }));
        Assert.Null(Read(Step.Start, 109).Invoke);
        Assert.Null(Read(Step.Start, 5099).Invoke);
        foreach (var step in new[] { Step.Launch, Step.Select, Step.Restore, Step.Update })
            Assert.Null(Read(step, 5200).Invoke);
        if (mode is "hidden" or "automatic")
        {
            Assert.Null(Read(Step.Start, 5300, true).Invoke);
            if (mode == "automatic") Assert.Equal(Next, Read(Step.Ready, 5400, true).Client);
            else Assert.Throws<InvalidOperationException>(() => Read(Step.Start, 5400));
        }
        else
        {
            var planned = Read(Step.Start, 5300);
            Assert.Equal(Step.Start, planned.Step);
            if (mode == "cancel")
            {
                stop.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(planned.Invoke!);
            }
            else if (mode == "lateClient")
            {
                clear = false;
                Assert.Throws<InvalidOperationException>(planned.Invoke!);
            }
            else
            {
                planned.Invoke!();
                Assert.Throws<InvalidOperationException>(planned.Invoke);
                Assert.Null(Read(Step.Start, 5400).Invoke);
            }
        }
        Assert.Equal(mode == "start" ? 1 : 0, clicks);
    }

    [Fact]
    public void ProbeCannotReplaceAnotherDesktopRunOrAllowASecondInputOwner()
    {
        var g = new ResourceInputs(() => true);
        Assert.Throws<InvalidOperationException>(() => g.Enter(true));
        using var one = g.Enter(false);
        using (g.Enter(false)) Assert.Throws<InvalidOperationException>(() => g.Enter(true));
        using (g.Enter(true))
        {
            Assert.Throws<InvalidOperationException>(() => g.Enter(false));
            Assert.Throws<InvalidOperationException>(() => g.Enter(true));
        }
        using var after = g.Enter(false);
    }

    [Fact]
    public void ProbeUsesTheOriginalChinaGameDayEvenOnAHostWithADifferentZone()
    {
        var before = new DateTimeOffset(2026, 12, 30, 19, 59, 59, TimeSpan.Zero);
        Assert.Equal(ResourceDay(before) + 1, ResourceDay(before.AddSeconds(1)));
        Assert.Equal(ResourceDay(before), ResourceDay(before.ToOffset(TimeSpan.FromHours(-3))));
    }

    [Fact]
    public void NewBindingOrChangedLauncherBreaksTheHandoffEvenOnTheSameDay()
    {
        var root = Directory.CreateTempSubdirectory();
        var script = Path.Combine(root.FullName, "attach-only", "custom-ok-nikke-cn.py");
        var a = Path.Combine(Directory.CreateDirectory(Path.Combine(root.FullName, "claim-profiles")).FullName, "custom-ok-nikke-cn.json");
        var b = Path.Combine(Directory.CreateDirectory(Path.Combine(root.FullName, "official-launchers")).FullName, "custom-ok-nikke-cn.json");
        try
        {
            File.WriteAllText(a, "a");
            Assert.Throws<InvalidOperationException>(() => ResourceBinding.Capture(script));
            File.WriteAllText(b, "a");
            var old = ResourceBinding.Capture(script);
            Assert.Equal(old, ResourceBinding.Capture(script));
            File.WriteAllText(a, "b");
            Assert.NotEqual(old, ResourceBinding.Capture(script));
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            Assert.NotEqual(old, ResourceBinding.Capture(script));
        }
        finally
        {
            File.Delete(a);
            File.Delete(b);
            Directory.Delete(Path.GetDirectoryName(a)!);
            Directory.Delete(Path.GetDirectoryName(b)!);
            root.Delete();
        }
    }

    [Fact]
    public void ExistingUserWindowIsObservationOnlyAndCannotBecomeAResourceRestart()
    {
        var env = ResourceEnvironment(Owner, First, null, Tag, 145, 20818, observeOnly: true);
        Assert.Equal("1", env["OK_MANAGER_NK_OBSERVE_ONLY"]);
        Assert.Equal("0", ResourceEnvironment(Owner, First, null, Tag, 145, 20818)["OK_MANAGER_NK_OBSERVE_ONLY"]);
        Assert.Throws<InvalidOperationException>(() => ResourceEnvironment(Owner, Next, First, Tag, 145, 20818, true));
        var reply = new ResourceReply(Tag, First, true);
        Assert.False(reply.Consume(Restart, () => throw new Exception()));
        Assert.Throws<InvalidOperationException>(() => reply.RestartRequired(new(73, "", "")));
    }

    [Theory]
    [InlineData(5, 6, "wegame.exe", 1, true)]
    [InlineData(5, 31, "WEGAME.EXE", 1, true)]
    [InlineData(6, 6, "wegame.exe", 1, false)]
    [InlineData(5, 0, "wegame.exe", 1, false)]
    [InlineData(5, 32, "wegame.exe", 1, false)]
    [InlineData(5, 6, "other.exe", 1, false)]
    [InlineData(5, 6, "wegame.exe", 2, false)]
    public void ExistingClientNeedsExactlyOneMatchingLivePlatform(int parent, long born, string image, int count, bool ok) =>
        Assert.Equal(ok, ObservedWeGameIdentity(First, Owner with { Created = born, Image = image }, Owner.Image, parent, count));


}

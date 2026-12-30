using System.Text.Json;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherWeGameRecoveryTests
{
    private static readonly Window Client = new(123, 345, 789, "nikke.exe");
    private static readonly Window Service = new(456, 567, 678, "GameInputSvc.exe");
    private static readonly Observation Background = new(Step.Wait) { WeGameBackground = Client };
    private static readonly Observation Foreground = new(Step.Ready, Client: Client);

    [Theory]
    [InlineData("restored", "7,9")]
    [InlineData("no minimize", "none")]
    [InlineData("no restore", "7,4")]
    [InlineData("no undo", "7")]
    [InlineData("different game", null)]
    [InlineData("interrupted", null)]
    [InlineData("cancelled", null)]
    public void OnlyReportPostsOnceWithoutExposingWindowDetails(string scenario, string? posted)
    {
        using var stop = new CancellationTokenSource();
        var reports = new List<string>();
        var gate = new WeGameRecovery(1) { Report = reports.Add };
        bool Show(Window _, int command) => command switch
        {
            7 => scenario != "no minimize",
            9 => scenario is not ("no restore" or "no undo"),
            4 => scenario != "no undo",
            _ => throw new InvalidOperationException()
        };
        void Sample(Observation o) => gate.Consider(o, (_, _) => Service, () => true, _ => true, Show,
            _ => { if (scenario == "cancelled") stop.Cancel(); }, stop.Token);
        Sample(Background);
        Assert.Empty(reports);
        if (scenario == "cancelled")
            Assert.ThrowsAny<OperationCanceledException>(() => Sample(Background));
        else
        {
            Sample(scenario switch
            {
                "interrupted" => new(Step.Wait),
                "different game" => Background with { WeGameBackground = Client with { Handle = 77 } },
                _ => Background
            });
            Sample(Background);
            Sample(Foreground);
        }
        if (posted == null) Assert.Empty(reports);
        else Assert.Equal($"event=WG_Focus stage=afterStart source=hiddenGameInput posted={posted}", Assert.Single(reports));
    }

    [Fact]
    public void DiagnosticFailureCannotChangeTheActionOrGrantForeground()
    {
        var reports = 0;
        var gate = new WeGameRecovery(1)
        {
            Report = _ => { reports++; throw new InvalidOperationException(); }
        };
        var calls = new List<int>();
        void Sample(Observation o) => gate.Consider(o, (_, _) => Service, () => true, _ => true,
            (_, cmd) => { calls.Add(cmd); return true; }, _ => { }, default);
        Sample(Background);
        Sample(Background);
        Sample(Background);
        Assert.Equal([7, 9], calls);
        Assert.Equal(1, reports);
        Assert.Throws<InvalidOperationException>(() => Sample(Foreground with { Client = Client with { Created = 999 } }));
    }

    [Fact]
    public void ExistingAndBackgroundProfilesNeverOptIn()
    {
        var profile = new OfficialLauncherProfile("wegame.exe", Client.Image, WeGameVisual:
            new(1920, 1080, 144, "r", "s", "m"));
        var serialized = JsonSerializer.Serialize(profile, AgentMessage.JsonOptions);
        Assert.DoesNotContain("recoverHiddenGameInput", serialized, StringComparison.OrdinalIgnoreCase);
        Assert.False(WeGameRecovery.Enabled(JsonSerializer.Deserialize<OfficialLauncherProfile>(
            serialized, AgentMessage.JsonOptions)!, true));
        Assert.False(WeGameRecovery.Enabled(profile with { WeGameVisual = null }, true));
        profile = profile with { WeGameVisual = profile.WeGameVisual! with { RecoverHiddenGameInput = true } };
        Assert.False(WeGameRecovery.Enabled(profile, false));
        Assert.False(WeGameRecovery.Enabled(profile with { HandoffForeground = true }, true));
        Assert.True(WeGameRecovery.Enabled(JsonSerializer.Deserialize<OfficialLauncherProfile>(
            JsonSerializer.Serialize(profile, AgentMessage.JsonOptions), AgentMessage.JsonOptions)!, true));
    }

    [Fact]
    public void OnlyTheHiddenSystemServiceInOurSessionQualifies()
    {
        const string kind = "GameInputServiceWindow";
        var exe = Path.Combine(Environment.SystemDirectory, "GameInputSvc.exe");
        Assert.True(WeGameRecovery.IsGameInput(kind, exe, false, true));
        Assert.False(WeGameRecovery.IsGameInput(kind, exe, true, true));
        Assert.False(WeGameRecovery.IsGameInput(kind, exe, false, false));
        Assert.False(WeGameRecovery.IsGameInput("Other", exe, false, true));
        Assert.False(WeGameRecovery.IsGameInput(kind, Path.Combine(Path.GetTempPath(), "GameInputSvc.exe"), false, true));
        Assert.False(WeGameRecovery.IsGameInput(kind, null, false, true));
    }

    [Theory]
    [InlineData("service handle")]
    [InlineData("service process")]
    [InlineData("service created")]
    [InlineData("game handle")]
    [InlineData("game process")]
    [InlineData("game created")]
    [InlineData("lost ground")]
    [InlineData("already active")]
    [InlineData("key or mouse")]
    [InlineData("other foreground")]
    [InlineData("recheck")]
    [InlineData("deadline")]
    [InlineData("locked")]
    public void DoNotRetryAfterAChangedObservation(string change)
    {
        var gate = new WeGameRecovery(1);
        var reads = 0;
        Window? Read(Window _, bool __) => ++reads switch
        {
            2 when change == "service handle" => Service with { Handle = 777 },
            2 when change == "service process" => Service with { Pid = 778 },
            2 when change == "service created" => Service with { Created = 779 },
            2 when change == "other foreground" => null,
            3 when change == "recheck" => null,
            _ => Service
        };
        void Check(Observation o) => gate.Consider(o, Read, () => change is not ("key or mouse" or "deadline" or "locked"),
            _ => true, (_, _) => throw new Exception("must not touch any window"), _ => throw new Exception(), default);
        Check(Background);
        Check(change switch {
            "game handle" => Background with { WeGameBackground = Client with { Handle = 888 } },
            "game process" => Background with { WeGameBackground = Client with { Pid = 889 } },
            "game created" => Background with { WeGameBackground = Client with { Created = 890 } },
            "lost ground" => new(Step.Wait),
            "already active" => Foreground,
            _ => Background
        });
        Check(Background);
        Check(Background);
    }

    [Theory]
    [InlineData("ok", "7 9")]
    [InlineData("minimize failed", "7")]
    [InlineData("restore failed", "7 9 4")]
    [InlineData("recycled", "7")]
    [InlineData("switched", "7 4")]
    [InlineData("new input", "7 4")]
    [InlineData("cancel before", "")]
    [InlineData("cancel during", "7 4")]
    [InlineData("cancel after", "7 4")]
    public void UnwindOnlyOurOwnWindow(string mode, string expected)
    {
        using var cancel = new CancellationTokenSource();
        var gate = new WeGameRecovery(1);
        var shown = new List<int>();
        bool Show(Window client, int command)
        {
            Assert.Equal(Client, client);
            shown.Add(command);
            return command == 7 ? mode != "minimize failed" : mode != "restore failed";
        }
        void Sample() => gate.Consider(Background, (_, minimized) =>
        {
            if (minimized && mode == "cancel after") cancel.Cancel();
            return minimized && mode == "switched" ? null : Service;
        }, () => shown.Count == 0 || mode != "new input", _ => shown.Count == 0 || mode != "recycled", Show,
        ms =>
        {
            Assert.Equal(750, ms);
            if (mode == "cancel during") cancel.Cancel();
        }, cancel.Token);
        Sample();
        if (mode == "cancel before") cancel.Cancel();
        if (mode.StartsWith("cancel")) Assert.ThrowsAny<OperationCanceledException>(Sample);
        else { Sample(); Sample(); Sample(); }
        Assert.Equal(expected, string.Join(' ', shown));
    }

    [Fact]
    public async Task RestoredWindowNeedsTwoFreshForegroundPolls()
    {
        var host = new Window(10, 0, 20, "wegame.exe");
        var startup = new StartupOrigin(host, 100);
        var gate = new WeGameRecovery(1);
        var click = 0;
        var polls = 0;
        var calls = new List<int>();
        var result = await WaitForClientAsync(
            () => new(Step.Start, () => click++, LauncherOwner: host),
            _ => Task.CompletedTask, _ => { }, default, afterStart: () =>
            {
                Assert.InRange(++polls, 1, 6);
                var active = polls is 3 or 5 or 6;
                var o = CheckWeGameClient(startup, active ? Client : null, active ? null : Client, _ => host.Pid, (_, _) => true);
                gate.Consider(o, (_, _) => Service, () => true, _ => true, (_, cmd) =>
                {
                    calls.Add(cmd);
                    return true;
                }, _ => { }, default);
                return o;
            });
        Assert.Equal(Client, result);
        Assert.Equal(6, polls);
        Assert.Equal(1, click);
        Assert.Equal([7, 9], calls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(13)]
    [InlineData(17)]
    [InlineData(65)]
    [InlineData(87)]
    [InlineData(112)]
    [InlineData(254)]
    public void HeldKeysAndMouseButtonsKeepControl(int held)
    {
        Assert.False(WeGameRecovery.Released(key => key == held ? short.MinValue : (short)0));
        Assert.True(WeGameRecovery.Released(_ => 1)); // historical low bit, not held
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(750, false)]
    [InlineData(751, false)]
    [InlineData(1250, false)]
    [InlineData(751, true)]
    public void DelayedMinimizeCannotStrandAnOriginalWindow(int arrives, bool cancelDuring)
    {
        var gate = new WeGameRecovery(1);
        var queue = new List<int>();
        using var cancel = new CancellationTokenSource();
        bool elapsed = false;
        Window? Read(Window _, bool icon) => !icon || elapsed && arrives <= 750 ? Service : null;
        void Sample() => gate.Consider(Background, Read, () => true, _ => true, (_, command) =>
        {
            queue.Add(command);
            return true;
        }, wait =>
        {
            Assert.Equal(750, wait);
            elapsed = true;
            if (cancelDuring) cancel.Cancel();
        }, cancel.Token);
        Sample();
        if (cancelDuring) Assert.ThrowsAny<OperationCanceledException>(Sample);
        else { Sample(); Sample(); }
        Assert.Equal([7, arrives <= 750 && !cancelDuring ? 9 : 4], queue);
    }

    [Theory]
    [InlineData(3, "")]
    [InlineData(4, "7")]
    public void AnOwnerLostAtTheEndOfAReadMustNotReceiveAnyFurtherMessages(int changeAt, string expected)
    {
        var gate = new WeGameRecovery(1);
        var queue = new List<int>();
        int reads = 0;
        void Sample() => gate.Consider(Background, (_, _) => { reads++; return Service; },
            () => true, _ => reads < changeAt, (_, cmd) => {queue.Add(cmd); return true;}, _ => {}, default);
        Sample();
        Sample();
        Sample();
        Assert.Equal(expected, string.Join(' ', queue));
    }

    [Theory]
    [InlineData(1, "")]
    [InlineData(2, "7 4")]
    public void CancellationInsideTheOwnershipReadIsObservedBeforePosting(int cancelAt, string expected)
    {
        var gate = new WeGameRecovery(1);
        using var cancel = new CancellationTokenSource();
        var queue = new List<int>();
        int reads = 0;
        bool Same(Window _)
        {
            if (++reads == cancelAt) cancel.Cancel();
            return true;
        }
        void Sample() => gate.Consider(Background, (_, _) => Service, () => true, Same,
            (_, cmd) => { queue.Add(cmd); return true; }, _ => {}, cancel.Token);
        Sample();
        Assert.ThrowsAny<OperationCanceledException>(Sample);
        Assert.Equal(expected, string.Join(' ', queue));
    }

    [Theory]
    [InlineData(7, 750)]
    [InlineData(9, 0)]
    public void LastMomentInputForegroundOrDeadlineChangesCancelThePost(int cmd, int remaining)
    {
        var gate = new WeGameRecovery(1);
        Assert.True(gate.CanPost(cmd, 32, 32, 1, 1001, 1000 - remaining, false));
        Assert.False(gate.CanPost(cmd, 32, 32, 1, 1000, 1000 - remaining, false));
        Assert.False(gate.CanPost(cmd, 32, 32, 1, null, 0, false));
        Assert.False(gate.CanPost(cmd, 32, 32, null, 1000, 0, false));
        Assert.False(gate.CanPost(cmd, 32, 32, 2, 1000, 0, false));
        Assert.False(gate.CanPost(cmd, 32, 32, 1, 1000, 0, true));
        Assert.False(gate.CanPost(cmd, 32, 33, 1, 1000, 0, false));
        Assert.False(gate.CanPost(cmd, 0, 0, 1, 1000, 0, false));
    }

    [Fact]
    public void FirstReadyCannotCompleteHandoffOrDisableRecovery()
    {
        var gate = new WeGameRecovery(1);
        var queue = new List<int>();
        void Sample(Observation o) => gate.Consider(o, (_, _) => Service, () => true, _ => true,
            (_, cmd) => {queue.Add(cmd); return true;}, _ => {}, default);
        Sample(Foreground);
        Sample(Background);
        Assert.Empty(queue);
        Sample(Background);
        Sample(Background);
        Assert.Equal([7, 9], queue);
        Sample(Foreground);
        Assert.Throws<InvalidOperationException>(() => Sample(Foreground with {Client = Client with {Created=999}}));
    }
}

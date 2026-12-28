using System.Drawing;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class GameWindowFitterTests
{
    private static readonly Rectangle Monitor = new(0, 0, 1920, 1080);
    private static readonly Rectangle WorkArea = new(0, 0, 1920, 1032); // 48 px taskbar
    private static readonly GameWindowFitRule[] MaaEndRules =
        [new(new GameWindowSpec { Process = "Endfield.exe" }, ScriptId: "maaend")];
    private static readonly GameWindowFitRule[] EndfieldRules =
        [new(new GameWindowSpec { Process = "Endfield.exe" }, ScriptId: "other")];
    private static readonly GameWindowFitter.WindowCandidate Endfield = new(
        1, "Endfield.exe", "Endfield", 0, true, false, new Rectangle(-8, -31, 1936, 1071),
        WorkArea.Size, Monitor, WorkArea);
    private static readonly GameWindowFitter.WindowCandidate Shrunk =
        Endfield with { HasFrame = false, WindowRect = WorkArea };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FrameRestoredAtStartup_RetriesOnlyTheObservedOuterSize(bool recover)
    {
        var fitter = new GameWindowFitter(() => EndfieldRules, (_, _) => { });
        var restored = Endfield with
        {
            WindowRect = new Rectangle(0, 0, 1936, 1089),
            ClientSize = new Size(1920, 1050),
            WorkArea = Monitor
        };
        var stuck = restored with { HasFrame = false, ClientSize = restored.WindowRect.Size };
        var attempts = 0;
        bool Fit(GameWindowFitter.WindowCandidate window, int ms, Size result) =>
            fitter.TryFitWindow(window, EndfieldRules, ms, (_, target, script) =>
            {
                Assert.Equal("other", script);
                Assert.Equal(Monitor, target);
                attempts++;
                return result;
            });

        Assert.True(Fit(Endfield, 0, Monitor.Size));
        Assert.False(Fit(stuck, 2000, Monitor.Size)); // No failed removal yet.
        Assert.False(Fit(restored, 4000, stuck.ClientSize));
        Assert.False(Fit(stuck with { Handle = 2 }, 5000, Monitor.Size));
        Assert.False(Fit(stuck with { ProcessName = "unknown.exe" }, 5000, Monitor.Size));
        Assert.False(Fit(stuck with { WindowRect = new Rectangle(1, 0, 1936, 1089) }, 5000, Monitor.Size));
        var resized = new Rectangle(0, 0, 1940, 1090);
        Assert.False(Fit(stuck with { WindowRect = resized, ClientSize = resized.Size }, 5000, Monitor.Size));
        Assert.Equal(2, attempts);

        Assert.False(Fit(stuck, 6000, stuck.ClientSize));
        Assert.False(Fit(stuck, 8000, Monitor.Size)); // Recovery cooldown.
        Assert.Equal(3, attempts);
        Assert.Equal(recover, Fit(stuck, 10000, recover ? Monitor.Size : stuck.ClientSize));
        for (int ms = 14000; ms <= 26000; ms += 4000)
            Assert.False(Fit(stuck, ms, stuck.ClientSize));
        Assert.Equal(recover ? 4 : 1 + GameWindowFitter.MaxAttemptsPerWindow, attempts);
    }

    [Fact]
    public void MaaEnd_RepeatedWorkAreaClamp_SettlesBeforeNextTask()
    {
        var fitter = new GameWindowFitter(() => MaaEndRules, (_, _) => { });
        var targets = new List<Rectangle>();
        Size? Apply(GameWindowFitter.WindowCandidate window, Rectangle target, string? script)
        {
            Assert.Equal("maaend", script);
            targets.Add(target);
            return target.Size;
        }

        // #96: the full size is measured successfully, then clamped between polls.
        // The shell may already report the full work area again at the next poll.
        foreach (var handle in new[] { 1, 2 })
        {
            targets.Clear();
            var window = Endfield with { Handle = handle };
            for (var second = 0; second <= 146; second += 2)
            {
                if (!fitter.TryFitWindow(window, MaaEndRules, second * 1000, Apply)) continue;
                var rect = targets[^1];
                if (rect.Height > WorkArea.Height) rect = WorkArea;
                window = window with { HasFrame = false, WindowRect = rect, ClientSize = rect.Size, WorkArea = Monitor };
            }
            Assert.Equal(new[] { Monitor, new Rectangle(48, 3, 1824, 1026) }, targets);
            Assert.Equal(targets[^1], window.WindowRect);
            Assert.Equal(1280, window.ClientSize.Width * 720.0 / window.ClientSize.Height);
        }
    }

    [Theory]
    [InlineData(48, 0, 48, 1824, 1026)]
    [InlineData(60, 0, 60, 1808, 1017)]
    [InlineData(72, 0, 72, 1792, 1008)]
    [InlineData(48, 0, 96, 1744, 981)]
    [InlineData(48, 120, 0, 1792, 1008)]
    public void MaaEnd_UsesBothObservedClampAndCurrentWorkArea(
        int loss, int left, int bottom, int width, int height)
    {
        var monitor = new Rectangle(-1920, 120, 1920, 1080);
        var work = new Rectangle(monitor.X + left, monitor.Y, monitor.Width - left, monitor.Height - bottom);
        var client = monitor with { Height = monitor.Height - loss };
        var (target, _) = GameWindowFitter.EvaluateWindow("Endfield.exe", "", client, client.Size,
            monitor, work, false, false, MaaEndRules, true, monitor);

        Assert.Equal(new Size(width, height), target!.Value.Size);
        Assert.True(work.Contains(target.Value));
        Assert.True(client.Contains(target.Value));
    }

    [Fact]
    public void MaaEnd_FrameRestoredBetweenTasks_ReevaluatesTheCurrentClamp()
    {
        // The agent combines the active script rule and the synced, unlabelled game rule.
        GameWindowFitRule[] rules = [MaaEndRules[0], MaaEndRules[0] with { ScriptId = null }];
        var fitter = new GameWindowFitter(() => rules, (_, _) => { });
        var targets = new List<Size>();
        bool Fit(GameWindowFitter.WindowCandidate window, int second) =>
            fitter.TryFitWindow(window, rules, second * 1000, (_, target, _) =>
            {
                targets.Add(target.Size);
                return target.Size;
            });

        Assert.True(Fit(Endfield, 0));
        Assert.True(Fit(Shrunk, 2));
        Assert.True(Fit(Endfield, 60));
        var work = Monitor with { Height = 1008 };
        Assert.True(Fit(Shrunk with { WindowRect = work, ClientSize = work.Size, WorkArea = work }, 62));
        Assert.Equal(new[] { Monitor.Size, new Size(1824, 1026), Monitor.Size, new Size(1792, 1008) }, targets);
    }

    [Fact]
    public void MaaEnd_OnlyRetiresFullscreenRecoveryAfterMeasuredFallback()
    {
        var fitter = new GameWindowFitter(() => MaaEndRules, (_, _) => { });
        var attempts = 0;
        Size? Apply(GameWindowFitter.WindowCandidate window, Rectangle target, string? script)
        {
            Assert.Equal(new Size(1824, 1026), target.Size);
            return ++attempts == 1 ? WorkArea.Size : target.Size;
        }

        Assert.True(fitter.TryFitWindow(Endfield, MaaEndRules, 0, (_, target, _) => target.Size));
        Assert.False(fitter.TryFitWindow(Shrunk, MaaEndRules, 2000, Apply));
        Assert.False(fitter.TryFitWindow(Shrunk, MaaEndRules, 4000, Apply));
        Assert.True(fitter.TryFitWindow(Shrunk, MaaEndRules, 6000, Apply));
        // If a game insists on the old size even after accepting the fallback,
        // do not start another unbounded resize loop.
        Assert.False(fitter.TryFitWindow(Shrunk, MaaEndRules, 10000, Apply));
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void MaaEnd_PreservesOptOutMinimumSizeAndHandleChecks()
    {
        var monitor = new Rectangle(0, 0, 1280, 720);
        var client = monitor with { Height = 672 };
        Rectangle? Fit(GameWindowFitRule rule, Rectangle? last) =>
            GameWindowFitter.EvaluateWindow("Endfield.exe", "", client, client.Size,
                monitor, client, false, false, [rule], true, last).Target;

        Assert.Null(Fit(MaaEndRules[0], null));
        Assert.Null(Fit(MaaEndRules[0] with { FitToScreen = false }, monitor));
        Assert.Equal(monitor, Fit(MaaEndRules[0], monitor));
    }

    [Fact]
    public void OtherScripts_RepeatedBorderlessShrinks_StopAfterStableFit()
    {
        var fitter = new GameWindowFitter(() => EndfieldRules, (_, _) => { });
        var fits = 0;
        Size? Apply(GameWindowFitter.WindowCandidate window, Rectangle target, string? script)
        {
            Assert.Equal(fits == 0 ? Monitor : new Rectangle(48, 3, 1824, 1026), target);
            Assert.Equal("other", script);
            fits++;
            return target.Size;
        }

        // #96: the first fit removed the frame. Later the client repeatedly lost 48 px.
        Assert.True(fitter.TryFitWindow(Endfield, EndfieldRules, 0, Apply));
        foreach (var second in new[] { 2, 6, 13, 22, 35, 50 })
            Assert.Equal(second == 2, fitter.TryFitWindow(Shrunk, EndfieldRules, second * 1000, Apply));
        Assert.Equal(2, fits);
    }

    [Fact]
    public void BorderlessRecovery_IsRateLimitedAndRequiresTheSameWindow()
    {
        var fitter = new GameWindowFitter(() => EndfieldRules, (_, _) => { });
        var fits = 0;
        bool Fit(GameWindowFitter.WindowCandidate window, long nowMs) =>
            fitter.TryFitWindow(window, EndfieldRules, nowMs, (_, target, _) => { fits++; return target.Size; });

        Assert.True(Fit(Endfield, 0));
        Assert.True(Fit(Shrunk, 2000));
        Assert.False(Fit(Shrunk, 4000));
        Assert.False(Fit(Shrunk with { Handle = 2 }, 6000));
        Assert.False(Fit(Shrunk, 6000));
        Assert.Equal(2, fits);
    }

    [Fact]
    public void RepeatedFrameRestorationAndFailedRecovery_RemainBoundedPerHandle()
    {
        var fitter = new GameWindowFitter(() => EndfieldRules, (_, _) => { });
        int frames = 0, failures = 0;
        Assert.True(fitter.TryFitWindow(Endfield, EndfieldRules, 0, (_, target, _) => target.Size));
        for (var i = 1; i <= GameWindowFitter.MaxAttemptsPerWindow + 2; i++)
        {
            fitter.TryFitWindow(Endfield with { Handle = 2 }, EndfieldRules, i * 10000,
                (_, target, _) => { frames++; return target.Size; });
            fitter.TryFitWindow(Shrunk, EndfieldRules, i * 10000,
                (_, _, _) => { failures++; return null; });
        }
        Assert.Equal(GameWindowFitter.MaxAttemptsPerWindow, frames);
        Assert.Equal(GameWindowFitter.MaxAttemptsPerWindow, failures);
    }

    [Fact]
    public void ClampedClient_CountsAsFailureUntilTheMeasuredSizeMatches()
    {
        var messages = new List<string>();
        var fitter = new GameWindowFitter(() => EndfieldRules, (_, message) => messages.Add(message));
        bool Fit(GameWindowFitter.WindowCandidate window, int second, Size result) =>
            fitter.TryFitWindow(window, EndfieldRules, second * 1000, (_, _, _) => result);

        Assert.False(Fit(Endfield, 0, WorkArea.Size));
        Assert.False(Fit(Shrunk, 2, WorkArea.Size));
        Assert.False(Fit(Shrunk, 6, Monitor.Size));
        for (var i = 1; i <= GameWindowFitter.MaxAttemptsPerWindow; i++)
            Assert.False(Fit(Shrunk, 6 + 4 * i, WorkArea.Size));
        Assert.False(Fit(Shrunk, 60, Monitor.Size));
        Assert.Single(messages);
        Assert.Contains("连续调整失败", messages[0]);
    }

    [Fact]
    public void FullSizeClient_FrameOffScreen_BecomesBorderlessAtOrigin()
    {
        // 1920x1080 client + 8 px borders + 31 px caption, top-left at (-8, -31)
        var window = new Rectangle(-8, -31, 1936, 1119);
        var target = GameWindowFitter.ComputeFitTarget(window, new Size(1920, 1080), Monitor, WorkArea, hasFrame: true, isMaximized: false);
        Assert.Equal(new Rectangle(0, 0, 1920, 1080), target);
    }

    [Fact]
    public void ClientShrunkToWorkArea_IsRestoredToFullScreen()
    {
        // The game clamped its window to the work area, leaving a 1904x985 client.
        var window = new Rectangle(0, 0, 1920, 1032);
        var target = GameWindowFitter.ComputeFitTarget(window, new Size(1904, 985), Monitor, WorkArea, hasFrame: true, isMaximized: false);
        Assert.Equal(new Rectangle(0, 0, 1920, 1080), target);
    }

    [Fact]
    public void OnlyRefitAKnownGameThatShrankAfterOurFullscreenFit()
    {
        Rectangle? Fit(Rectangle window, Rectangle? previous, bool enabled = true) =>
            GameWindowFitter.EvaluateWindow("Endfield.exe", "", window, window.Size, Monitor, Monitor,
                false, false, [new GameWindowFitRule(new GameWindowSpec { Process = "Endfield.exe" }, enabled)],
                true, previous).Target;

        Assert.Equal(new Rectangle(48, 3, 1824, 1026), Fit(WorkArea, Monitor));
        Assert.Null(Fit(WorkArea, null));
        Assert.Null(Fit(WorkArea, Monitor, false));
        Assert.Null(Fit(Monitor, Monitor));
        Assert.Null(Fit(new Rectangle(0, 0, 1920, 800), Monitor));
        Assert.Null(Fit(new Rectangle(0, 48, 1920, 1032), Monitor));
    }

    [Fact]
    public void MaximizedWindow_BecomesFullScreen()
    {
        var window = new Rectangle(-8, -8, 1936, 1048);
        var target = GameWindowFitter.ComputeFitTarget(window, new Size(1920, 1001), Monitor, WorkArea, hasFrame: true, isMaximized: true);
        Assert.Equal(Monitor, target);
    }

    [Fact]
    public void SmallerWindowThatFits_IsLeftAlone()
    {
        var window = new Rectangle(100, 50, 1616, 939); // 1600x900 client
        Assert.Null(GameWindowFitter.ComputeFitTarget(window, new Size(1600, 900), Monitor, WorkArea, hasFrame: true, isMaximized: false));
    }

    [Fact]
    public void SmallerWindowPartlyOffScreen_IsLeftAlone()
    {
        var window = new Rectangle(1000, 500, 1296, 759); // 1280x720 client, would fit if moved
        Assert.Null(GameWindowFitter.ComputeFitTarget(window, new Size(1280, 720), Monitor, WorkArea, hasFrame: true, isMaximized: false));
    }

    [Fact]
    public void BorderlessOrFullscreenWindow_IsLeftAlone()
    {
        Assert.Null(GameWindowFitter.ComputeFitTarget(Monitor, new Size(1920, 1080), Monitor, WorkArea, hasFrame: false, isMaximized: false));
    }

    [Fact]
    public void TinyWindow_IsLeftAlone()
    {
        var window = new Rectangle(-50, -50, 300, 200);
        Assert.Null(GameWindowFitter.ComputeFitTarget(window, new Size(284, 161), Monitor, WorkArea, hasFrame: true, isMaximized: false));
    }

    [Fact]
    public void NonPrimaryMonitorOrigin_IsRespected()
    {
        var monitor = new Rectangle(1920, 0, 2560, 1440);
        var work = new Rectangle(1920, 0, 2560, 1392);
        var window = new Rectangle(1912, -31, 2576, 1479);
        var target = GameWindowFitter.ComputeFitTarget(window, new Size(2560, 1440), monitor, work, hasFrame: true, isMaximized: false);
        Assert.Equal(monitor, target);
    }

    [Fact]
    public void FitToScreen_RoundTripsThroughManifestAndPipe()
    {
        var spec = System.Text.Json.JsonSerializer.Deserialize<GameWindowSpec>(
            """{"process":"YuanShen.exe","fitToScreen":false}""",
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.False(spec.FitToScreen);

        var line = new AgentMessage { Type = AgentMessageType.StartScript, GameFitToScreen = false }.SerializeLine();
        Assert.False(AgentMessage.DeserializeLine(line)!.GameFitToScreen);
        Assert.Null(AgentMessage.DeserializeLine(new AgentMessage().SerializeLine())!.GameFitToScreen);

        var syncLine = new AgentMessage
        {
            Type = AgentMessageType.SyncGameWindows,
            GameWindows = new List<GameWindowSpec>
            {
                new() { Process = "YuanShen.exe" },
                new() { Process = "Custom.exe", FitToScreen = false }
            }
        }.SerializeLine();
        var decoded = AgentMessage.DeserializeLine(syncLine)!;
        Assert.Equal(AgentMessageType.SyncGameWindows, decoded.Type);
        Assert.Equal(2, decoded.GameWindows!.Count);
        Assert.Equal("YuanShen.exe", decoded.GameWindows[0].Process);
        Assert.False(decoded.GameWindows[1].FitToScreen);
    }

    [Fact]
    public void StrictOversized_MatchesUnmaximizedFullClientWindow()
    {
        var window = new Rectangle(-8, -31, 1936, 1119);
        var target = GameWindowFitter.ComputeStrictOversizedTarget(window, new Size(1920, 1080), Monitor, hasFrame: true, isMaximized: false);
        Assert.Equal(Monitor, target);
    }

    [Fact]
    public void StrictOversized_IgnoresMaximizedOrWorkAreaApps()
    {
        var maximized = new Rectangle(-8, -8, 1936, 1048);
        Assert.Null(GameWindowFitter.ComputeStrictOversizedTarget(maximized, new Size(1920, 1001), Monitor, hasFrame: true, isMaximized: true));

        var workAreaClamped = new Rectangle(0, 0, 1920, 1032);
        Assert.Null(GameWindowFitter.ComputeStrictOversizedTarget(workAreaClamped, new Size(1904, 985), Monitor, hasFrame: true, isMaximized: false));
    }

    [Fact]
    public void EvaluateWindow_HandlesManualUnknownKnownAndOptOutGames()
    {
        var rules = new List<GameWindowFitRule>
        {
            new(new GameWindowSpec { Process = "YuanShen.exe" }, FitToScreen: true, ScriptId: "bettergi"),
            new(new GameWindowSpec { Process = "StarRail.exe" }, FitToScreen: true),
            new(new GameWindowSpec { Process = "NoTouch.exe" }, FitToScreen: false)
        };

        var fullWindow = new Rectangle(-8, -31, 1936, 1119);
        var clampedWindow = new Rectangle(0, 0, 1920, 1032);

        // Manually opened unknown 1080p windowed game -> caught by strict rule.
        var unknownGame = GameWindowFitter.EvaluateWindow(
            "SomeNewGame.exe", "Game", fullWindow, new Size(1920, 1080), Monitor, WorkArea,
            hasFrame: true, isMaximized: false, rules, fitUnknownOversizedWindows: true);
        Assert.Equal(Monitor, unknownGame.Target);
        Assert.Null(unknownGame.ScriptId);

        // Normal maximized desktop app -> untouched.
        var browser = GameWindowFitter.EvaluateWindow(
            "msedge.exe", "Edge", new Rectangle(-8, -8, 1936, 1048), new Size(1920, 1001), Monitor, WorkArea,
            hasFrame: true, isMaximized: true, rules, fitUnknownOversizedWindows: true);
        Assert.Null(browser.Target);

        // Manually opened known game clamped to work area -> caught by known rule.
        var manualKnown = GameWindowFitter.EvaluateWindow(
            "StarRail.exe", "Honkai: Star Rail", clampedWindow, new Size(1904, 985), Monitor, WorkArea,
            hasFrame: true, isMaximized: false, rules, fitUnknownOversizedWindows: true);
        Assert.Equal(Monitor, manualKnown.Target);
        Assert.Null(manualKnown.ScriptId);

        // Active script's game -> attributes log to that ScriptId.
        var activeScriptGame = GameWindowFitter.EvaluateWindow(
            "YuanShen.exe", "原神", fullWindow, new Size(1920, 1080), Monitor, WorkArea,
            hasFrame: true, isMaximized: false, rules, fitUnknownOversizedWindows: true);
        Assert.Equal(Monitor, activeScriptGame.Target);
        Assert.Equal("bettergi", activeScriptGame.ScriptId);

        // Opt-out overrides even strict oversized fitting.
        var optOut = GameWindowFitter.EvaluateWindow(
            "NoTouch.exe", "NoTouch", fullWindow, new Size(1920, 1080), Monitor, WorkArea,
            hasFrame: true, isMaximized: false, rules, fitUnknownOversizedWindows: true);
        Assert.Null(optOut.Target);
    }
}

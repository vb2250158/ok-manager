using System.Security.Cryptography;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherSilverTests
{
    // Only UIA geometry and control names from the launcher trace. No real desktop access or input.
    private static SilverButton Trace()
    {
        var ui = Path.GetFullPath("fixture/1.2.3.4/SilverPalaceLauncherCN.exe");
        var profile = new OfficialLauncherProfile(Path.GetFullPath("fixture/Launcher.exe"),
            Path.GetFullPath("fixture/SilverPalaceClient-Win64-Shipping.exe"), ui);
        return new(profile, new(12, 34, 56, ui), 2520, 1354, 258, 42);
    }

    [Fact]
    public void OnlyTheObservedQtLabelOfTheBoundOfficialWindowMatches()
    {
        var b = Trace();
        bool Matches(string root = "SilverPlaceLauncher", string framework = "Qt", string label = "开始游戏",
            string control = "qctrl_components::QctrlLabel", Window? window = null, OfficialLauncherProfile? profile = null) =>
            IsSilverLabel(profile ?? b.Profile, window ?? b.Window, root, framework, label, control);
        Assert.True(Matches());
        Assert.False(Matches(root: "SilverPalaceLauncher"));
        Assert.False(Matches(framework: "Other"));
        Assert.False(Matches(label: "登录"));
        Assert.False(Matches(control: "Button"));
        Assert.False(Matches(window: b.Window with { Image = b.Profile.LauncherPath }));
        Assert.False(Matches(profile: b.Profile with { UiLauncherPath = null }));
        Assert.False(Matches(profile: b.Profile with { ClientPath = Path.GetFullPath("fixture/AzurPromilia.exe") }));
    }

    [Fact]
    public void ChangingTheUiBinaryInvalidatesTheLocalPin()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "fixture");
            var pin = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
            Assert.True(MatchesLauncherDigest(file, pin.ToLowerInvariant()));
            Assert.False(MatchesLauncherDigest(file, null));
            Assert.False(MatchesLauncherDigest(file, pin[..63]));
            File.AppendAllText(file, "new release");
            Assert.False(MatchesLauncherDigest(file, pin));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void TheCursorMoveCannotConsumeInputFromBeforeOrAfterItsOwnCall()
    {
        Assert.True(IsMoveTick(100, 100, 9000, 9001));
        Assert.True(IsMoveTick(100, 9000, 9000, 9001));
        Assert.True(IsMoveTick(100, 9001, 9000, 9001));
        Assert.False(IsMoveTick(100, 8999, 9000, 9001));
        Assert.False(IsMoveTick(100, 9002, 9000, 9001));
        Assert.True(IsMoveTick(100, 0, uint.MaxValue, 1));
        Assert.False(IsMoveTick(100, 2, uint.MaxValue, 1));
    }

    [Fact]
    public void AnOverlayAtAnyOfTheNinePointsPreventsThePress()
    {
        var b = Trace();
        var checkedPoints = new HashSet<(int X, int Y)>();
        Assert.True(b.OwnsAll((x, y) => checkedPoints.Add((x, y))));
        Assert.Equal(9, checkedPoints.Count);
        foreach (var x in new[] { 2523, 2649, 2773 })
        foreach (var y in new[] { 1357, 1375, 1393 })
        {
            Assert.Contains((x, y), checkedPoints);
            Assert.False(b.OwnsAll((i, j) => (i, j) != (x, y)));
        }
        Assert.False((b with { Width = 0 }).OwnsAll((_, _) => true));
    }

    [Theory]
    [InlineData("already", "")]
    [InlineData("activate", "activate")]
    [InlineData("restore", "activate minimize restore")]
    [InlineData("raise", "activate minimize restore raise")]
    [InlineData("denied", "activate minimize restore raise")]
    public void OnlyTheVerifiedLauncherIsRecoveredOnceBeforeTheOriginalClickChecks(string success, string sequence)
    {
        var button = Trace();
        var foreground = success == "already";
        var operations = new List<string>();
        var presses = 0;
        void Act(string name)
        {
            operations.Add(name);
            foreground = success == name;
        }
        RecoverSilverForeground(() => foreground, () => { }, () => Act("activate"),
            () => { Act("minimize"); return true; }, () => Act("restore"), () => Act("raise"),
            _ => { }, default);
        Assert.Equal(sequence, string.Join(" ", operations));
        void Click() => ClickVerifiedSilver(button, () => foreground ? button : null,
            _ => { }, (_, _) => { }, () => button.Center, () => presses++, () => { }, default);
        if (success == "denied") Assert.Throws<InvalidOperationException>(Click);
        else Click();
        Assert.Equal(success == "denied" ? 0 : 1, presses);
    }

    [Theory]
    [InlineData(1, "")]
    [InlineData(2, "activate")]
    [InlineData(3, "activate minimize restore")]
    public void AChangedWindowOrPopupStopsTheNextActivation(int change, string sequence)
    {
        var operations = new List<string>();
        int reads = 0;
        Assert.Throws<InvalidOperationException>(() => RecoverSilverForeground(() => false,
            () => { if (++reads == change) throw new InvalidOperationException("changed"); },
            () => operations.Add("activate"), () => { operations.Add("minimize"); return true; },
            () => operations.Add("restore"), () => operations.Add("raise"), _ => { }, default));
        Assert.Equal(sequence, string.Join(" ", operations));
    }

    [Fact]
    public void CancellationDuringMinimizeStillBalancesTheWindowAndDoesNotRaiseIt()
    {
        using var stop = new CancellationTokenSource();
        int minimized = 0, restored = 0, raised = 0;
        Assert.ThrowsAny<OperationCanceledException>(() => RecoverSilverForeground(() => false, () => { },
            () => { }, () => { minimized++; return true; }, () => restored++, () => raised++, _ =>
            {
                if (minimized != 0) stop.Cancel();
                stop.Token.ThrowIfCancellationRequested();
            }, stop.Token));
        Assert.Equal((1, 1, 0), (minimized, restored, raised));
    }

    [Fact]
    public void AFailedMinimizeCannotRestoreOrRaiseAnotherWindow()
    {
        int changes = 0;
        Assert.Throws<InvalidOperationException>(() => RecoverSilverForeground(() => false, () => { },
            () => { }, () => false, () => changes++, () => changes++, _ => { }, default));
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task TimeoutBeforeAButtonAndAfterOneClickCannotLookTheSame()
    {
        var button = Trace();
        foreach (var expected in new[] { SilverStage.Dialog, SilverStage.Idle, SilverStage.Client })
        {
            var progress = new SilverProgress();
            var clicks = 0;
            var seconds = 0;
            using var stop = new CancellationTokenSource();
            Observation Inspect()
            {
                progress.Launcher = button.Window.Handle;
                if (expected == SilverStage.Dialog || clicks > 0)
                    return new(Step.Wait, Reason: "private title") { SilverWait = SilverStage.Dialog };
                return new(Step.Start, Silver: button);
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(Inspect,
                _ => { if (++seconds == 180) stop.Cancel(); return Task.CompletedTask; }, _ => { }, stop.Token,
                press: (_, _) => { if (expected == SilverStage.Idle) return false; clicks++; return true; },
                silver: progress));
            Assert.Equal(expected, progress.Stage);
            Assert.Equal(expected == SilverStage.Client ? 1 : 0, clicks);
            var message = progress.Timeout(91, AppLanguage.ZhHans);
            Assert.DoesNotContain("private title", message);
            Assert.Equal(clicks == 0, message.Contains("前台"));
            Assert.Equal(clicks == 1, message.Contains("已点击一次"));
            Assert.Equal(expected == SilverStage.Idle, message.Contains("4.2"));
        }
    }

    [Fact]
    public async Task InterruptedObservationDoesNotInventAClickOrAWindow()
    {
        var progress = new SilverProgress();
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(() =>
        {
            stop.Cancel();
            return new(Step.Start, Silver: Trace());
        }, _ => Task.CompletedTask, _ => { }, stop.Token,
            press: (_, _) => throw new InvalidOperationException("stale click"), silver: progress));
        Assert.Equal(SilverStage.Inspecting, progress.Stage);
        Assert.DoesNotContain("前台", progress.Timeout(91, AppLanguage.ZhHans));
    }

    [Theory]
    [InlineData(AppLanguage.ZhHans, "启动超时", "前台", "结果未确认", "已点击一次")]
    [InlineData(AppLanguage.ZhHant, "啟動逾時", "前景", "結果未確認", "已點選一次")]
    [InlineData(AppLanguage.En, "timed out", "foreground", "click was interrupted", "Clicked Start Game once")]
    public void TimeoutsUseOneLanguageAndNeverExposeWindowIdentifiers(AppLanguage language,
        string timeout, string other, string pending, string clicked)
    {
        var progress = new SilverProgress { Launcher = 76543 };
        foreach (var stage in Enum.GetValues<SilverStage>())
        {
            progress.Stage = stage;
            var message = progress.Timeout(98765, language);
            Assert.Contains(timeout, message);
            Assert.DoesNotContain("SP_", message);
            Assert.DoesNotContain("76543", message);
            Assert.DoesNotContain("98765", message);
            Assert.Equal(stage == SilverStage.Pressing, message.Contains(pending));
            Assert.Equal(stage == SilverStage.Client, message.Contains(clicked));
            Assert.Equal(stage is not (SilverStage.Client or SilverStage.Pressing), message.Contains(other));
            Assert.DoesNotContain(other, progress.Timeout(76543, language));
            Assert.DoesNotContain(other, progress.Timeout(0, language));
        }
    }

    [Fact]
    public async Task ADelayedClientNeedsOnePressAndTwoMatchingWindowChecks()
    {
        var b = Trace();
        var progress = new SilverProgress();
        var client = new Window(123, 456, 789, b.Profile.ClientPath);
        int ticks = 0, inspections = 0, started = 0;
        var events = new List<int>();
        var actual = await WaitForClientAsync(
            () => ticks < 9 ? new(Step.Start, Silver: b) : new(Step.Ready, Client: client),
            _ => { Assert.True(++ticks < 12); return Task.CompletedTask; },
            _ => { }, default, () => started++, (button, token) =>
            {
                if (ticks == 0) return false; // User still active. Observe again without consuming the press.
                ClickVerifiedSilver(button, () => { inspections++; return b; }, events.Add,
                    (x, y) => Assert.Equal((2649, 1375), (x, y)), () => (2649, 1375),
                    () => events.Add(-1), () => events.Add(-2), token);
                return true;
            }, silver: progress);
        Assert.Equal(client, actual);
        Assert.Equal(SilverStage.Client, progress.Stage);
        Assert.Equal(10, ticks);
        Assert.Equal(1, started);
        Assert.Equal(3, inspections);
        Assert.Equal([530, 180, -1, 90, -2], events);
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 4)]
    public void AStableReflowUsesOnlyTheNewCenterAfterTwoEqualObservations(int shiftedAt, int expectedReads)
    {
        var original = Trace();
        var shifted = original with { X = 1260, Y = 677, Width = 129, Height = 21 };
        int reads = 0, downs = 0, ups = 0;
        var moves = new List<(int X, int Y)>();
        ClickVerifiedSilver(original, () => ++reads >= shiftedAt ? shifted : original, _ => { },
            (x, y) => moves.Add((x, y)), () => moves.Single(), () => downs++, () => ups++, default);
        Assert.Equal((expectedReads, 1, 1), (reads, downs, ups));
        Assert.Equal(shifted.Center, Assert.Single(moves));
    }

    [Theory]
    [InlineData("drift")]
    [InlineData("replaced")]
    [InlineData("obscured")]
    [InlineData("input")]
    [InlineData("stop")]
    public void ReflowCannotRetryOnContinuedMovementOrAChangedTarget(string condition)
    {
        var b = Trace();
        var shifted = b with { Y = 677 };
        int reads = 0, actions = 0;
        using var stop = new CancellationTokenSource();
        SilverButton? Inspect()
        {
            if (++reads == 1) return b;
            if (reads == 2) return shifted;
            if (condition == "stop") stop.Cancel();
            return condition switch
            {
                "drift" => b,
                "replaced" => shifted with { Window = b.Window with { Created = 456 } },
                "obscured" => null,
                "input" => throw new InvalidOperationException("input"),
                _ => shifted
            };
        }
        void Click() => ClickVerifiedSilver(b, Inspect, _ => { }, (_, _) => actions++, () => shifted.Center,
            () => actions++, () => actions++, stop.Token);
        if (condition == "stop") Assert.ThrowsAny<OperationCanceledException>(Click);
        else Assert.Throws<InvalidOperationException>(Click);
        Assert.Equal((3, 0), (reads, actions));
    }

    [Fact]
    public async Task AClickWithoutAClientNeverTurnsIntoSuccessOrRetries()
    {
        var b = Trace();
        using var stop = new CancellationTokenSource();
        int ticks = 0, clicks = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(
            () => new(Step.Start, Silver: b), _ =>
            {
                if (++ticks == 12) stop.Cancel();
                return Task.CompletedTask;
            }, _ => { }, stop.Token, press: (_, _) => { clicks++; return true; }));
        Assert.Equal(1, clicks);
    }

    [Theory]
    [InlineData("obscured", 1)]
    [InlineData("other-window", 2)]
    [InlineData("pid-reused", 2)]
    [InlineData("button-moved", 3)]
    [InlineData("user-input", 3)]
    [InlineData("cursor-moved", 3)]
    public void AnyChangeDuringHandoffCancelsBeforeMouseDown(string change, int at)
    {
        var b = Trace();
        int samples = 0, clicks = 0;
        SilverButton? Inspect() => ++samples != at ? b : change switch
        {
            "other-window" => b with { Window = b.Window with { Handle = 123 } },
            "pid-reused" => b with { Window = b.Window with { Created = 123 } },
            "button-moved" => b with { Y = b.Y + 1 },
            "cursor-moved" => b,
            _ => null
        };
        Assert.Throws<InvalidOperationException>(() => ClickVerifiedSilver(b, Inspect, _ => { }, (_, _) => { },
            () => change == "cursor-moved" ? (1, 2) : b.Center, () => clicks++, () => clicks++, default));
        Assert.Equal(0, clicks);
    }

    [Theory]
    [InlineData(530, 0)]
    [InlineData(180, 0)]
    [InlineData(90, 1)]
    public void UserStopAlwaysBalancesTheMouseButton(int stopAt, int expected)
    {
        var b = Trace();
        using var stop = new CancellationTokenSource();
        int down = 0, up = 0;
        Assert.ThrowsAny<OperationCanceledException>(() => ClickVerifiedSilver(b, () => b, duration =>
        {
            if (duration == stopAt) stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
        }, (_, _) => { }, () => b.Center, () => down++, () => up++, stop.Token));
        Assert.Equal(expected, down);
        Assert.Equal(down, up);
    }
}

using System.Security.Cryptography;
using System.Text.Json;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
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
    public void LauncherCleanupRequiresBothSwitchesAndSurvivesTheRealSessionBinding()
    {
        var temp = Directory.CreateTempSubdirectory("silver-binding-");
        try
        {
            var root = temp.FullName;
            var bindings = Directory.CreateDirectory(Path.Combine(root, "custom", "official-launchers")).FullName;
            var attach = Directory.CreateDirectory(Path.Combine(root, "custom", "attach-only")).FullName;
            File.WriteAllText(Path.Combine(attach, "ok-spa.py"), "");
            var manifest = new ScriptManifest
            {
                Id = "ok-spa", IsOkScript = true, Executable = "python.exe",
                Source = new() { Type = DownloadSourceType.GitCheckout }
            }.ForOfficialClient();
            var profile = Trace().Profile with { CloseStartedClient = true };
            var options = AgentMessage.JsonOptions;
            var legacy = JsonSerializer.Serialize(new
            {
                profile.LauncherPath, profile.ClientPath, profile.UiLauncherPath, profile.CloseStartedClient
            }, options);
            foreach (var json in new[] { legacy, JsonSerializer.Serialize(profile with { CloseOwnedLauncher = true }, options) })
            {
                File.WriteAllText(Path.Combine(bindings, "ok-spa.json"), json);
                var launch = new AppPaths(root).ResolveSessionLaunch(manifest, "-t 1");
                Assert.Null(launch.Error);
                var binding = Assert.IsType<OfficialLauncherProfile>(launch.OfficialLauncher);
                Assert.Equal(json != legacy, SilverSession.Enabled(manifest.Id, binding, mainDesktop: true));
                Assert.False(SilverSession.Enabled("ok-ap", binding, mainDesktop: true));
                Assert.False(SilverSession.Enabled(manifest.Id, binding with { CloseStartedClient = false }, mainDesktop: true));
                var line = new AgentMessage { ScriptId = manifest.Id, OfficialLauncher = binding }.SerializeLine();
                var remote = Assert.IsType<OfficialLauncherProfile>(AgentMessage.DeserializeLine(line)?.OfficialLauncher);
                Assert.Equal(binding, remote);
                Assert.False(SilverSession.Enabled(manifest.Id, remote, mainDesktop: false));
            }
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void AnotherRunCanRecognizeADelayedExitWithoutLockingOutAnUnrelatedTrayLauncher()
    {
        var b = Trace();
        var sent = new SilverExit(b.Window, 1000);
        var next = new SilverProgress { Closing = sent.ForRun(b.Profile, 56_000) };
        var closing = Assert.IsType<Observation>(next.AwaitClose(host => host != b.Window));
        Assert.Equal(Step.Wait, closing.Step);
        Assert.Null(closing.Invoke);
        next.Observed(closing);
        Assert.Contains("仍在退出", next.Timeout(0, AppLanguage.ZhHans));
        Assert.Null(next.AwaitClose(host => host == b.Window));
        Assert.Null(sent.ForRun(b.Profile, 91_000));
        Assert.Null(sent.ForRun(b.Profile with { UiLauncherPath = "different" }, 2_000));
        Assert.Null(new SilverProgress().AwaitClose(_ => false));
    }

    [Theory]
    [InlineData("暂停下载", false)]
    [InlineData("更新游戏", false)]
    [InlineData("立即更新", false)]
    [InlineData("", true)]
    public void AnUpdateBesideStartAlsoForbidsReleasingTheLauncher(string label, bool progress) =>
        Assert.True(SilverBusy(label, progress));

    [Fact]
    public async Task AWaitingLauncherNeverConsumesAnotherAttemptWithinTheOriginalDeadline()
    {
        var b = Trace();
        var progress = new SilverProgress();
        var ticks = 0;
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(() => SilverWaiting(b.Window),
            _ => { if (++ticks == 180) stop.Cancel(); return Task.CompletedTask; }, _ => { }, stop.Token,
            press: (_, _) => throw new InvalidOperationException("unexpected click"), silver: progress));
        Assert.Equal(180, ticks);
        Assert.Equal(SilverStage.Waiting, progress.Stage);
    }

    [Fact]
    public async Task WaitingHostIsNeverRestartedWhenItOnlyHidesOrIsStillClosing()
    {
        var b = Trace();
        var progress = new SilverProgress();
        var wait = SilverWaiting(b.Window);
        progress.Observed(wait);
        Assert.Contains("等待中", progress.Timeout(0, AppLanguage.ZhHans));
        Assert.Contains("未点击", progress.Timeout(0, AppLanguage.ZhHans));

        int ticks = 0, opened = 0, clicked = 0, updated = 0;
        var client = new Window(123, 456, 789, b.Profile.ClientPath);
        var result = await WaitForClientAsync(() =>
        {
            if (ticks < 15) return wait;
            // No visible window during a delayed exit. The original process stays alive for 55 s.
            if (opened == 0)
            {
                var hold = progress.AwaitExit(ticks < 70, host => host == b.Window && ticks >= 71);
                if (hold != null) return hold;
                Assert.True(ticks >= 71);
                return new(Step.Launch, () => opened++);
            }
            if (ticks == 72) return new(Step.Update, () => updated++);
            if (ticks < 75) return new(Step.Wait) { SilverWait = SilverStage.Update };
            if (clicked > 0) throw new InvalidOperationException("stale UIA provider");
            return new(Step.Start, Silver: b with { Window = b.Window with { Created = 100 } });
        }, _ => { Assert.True(++ticks < 80); return Task.CompletedTask; }, _ => { }, default,
        press: (_, _) => { clicked++; return true; }, afterStart: () =>
            WaitForSilverClient(ticks < 77 ? null : client), silver: progress);
        Assert.Equal(client, result);
        Assert.Equal((1, 1, 1, 78), (opened, updated, clicked, ticks));
    }

    [Theory]
    [InlineData(12, 10, 15, 12, 14, true)]
    [InlineData(0, 0, 0, 12, 14, false)]
    [InlineData(12, 10, 15, 13, 14, false)]
    [InlineData(12, 10, 15, 12, 9, false)]
    [InlineData(12, 10, 15, 12, 16, false)]
    public void OnlyANewDirectChildBornWhileOurRootWasAliveCanBeReleased(int root, long created,
        long exited, int parent, long host, bool owned) =>
        Assert.Equal(owned, SilverSession.IsChild(root, created, exited, parent, host));

    [Theory]
    [InlineData("SilverPalaceClient-Win64-Shipping.exe", false, true)]
    [InlineData("SilverPalaceLauncherCN.exe", false, true)]
    [InlineData("StarRail.exe", false, true)]
    [InlineData("Update.exe", true, true)]
    [InlineData("SilverPalaceMonitorCN.exe", true, false)]
    [InlineData("viewer.exe", false, false)]
    public void AnotherGameLauncherOrUpdateKeepsTheSessionOpen(string image, bool child, bool conflict) =>
        Assert.Equal(conflict, SilverSession.ConflictingProcess(image, child));

    [Theory]
    [InlineData("ready", true)]
    [InlineData("update", false)]
    [InlineData("waiting", false)]
    [InlineData("dialog", false)]
    [InlineData("tray", false)]
    [InlineData("changed", false)]
    [InlineData("newInput", false)]
    [InlineData("cancel", false)]
    [InlineData("cancelAfterCheck", false)]
    [InlineData("notOwned", false)]
    public async Task ReleaseRequiresTwoStableReadyFramesAndOneFinalQuietCheck(string scenario, bool posted)
    {
        var b = Trace();
        var session = new SilverSession(b.Profile, b.Window);
        var reads = 0;
        var requests = 0;
        using var stop = new CancellationTokenSource();
        Observation Inspect()
        {
            if (++reads == 1) return new(Step.Start, Silver: b);
            if (scenario == "cancel") stop.Cancel();
            return scenario switch
            {
                "update" => new(Step.Update, () => throw new InvalidOperationException("unwanted update")),
                "waiting" => SilverWaiting(b.Window),
                "dialog" => new(Step.Wait) { SilverWait = SilverStage.Dialog },
                "tray" => new(Step.Wait),
                "changed" => new(Step.Start, Silver: b with { X = b.X + 1 }),
                "notOwned" => new(Step.Start, Silver: b with { Window = b.Window with { Created = 999 } }),
                _ => new(Step.Start, Silver: b)
            };
        }
        var result = await session.TryReleaseAsync(Inspect, _ => Task.CompletedTask,
            () => { if (scenario == "cancelAfterCheck") stop.Cancel(); return scenario != "newInput"; },
            () => { requests++; return true; }, stop.Token);
        Assert.Equal(posted, result);
        Assert.Equal(posted ? 1 : 0, requests);
    }

    [Fact]
    public async Task AProviderReturningAfterTheDeadlineCannotSendALateClose()
    {
        var b = Trace();
        var session = new SilverSession(b.Profile, b.Window);
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim();
        var posts = 0;
        var release = session.TryReleaseAsync(() =>
        {
            started.TrySetResult();
            gate.Wait(TimeSpan.FromSeconds(3));
            returned.TrySetResult();
            return new(Step.Start, Silver: b);
        }, _ => Task.CompletedTask, () => true, () => { posts++; return true; }, stop.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        try { Assert.False(await release.WaitAsync(TimeSpan.FromSeconds(2))); }
        finally { gate.Set(); }
        await returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, posts);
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

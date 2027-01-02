using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using static ScriptManager.Core.Services.OfficialLauncher;
using System.Drawing;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherHoyoRouteTests
{
    private static readonly Window Host = new(100, 101, 10, "HYP.exe");
    private static readonly Window Client = new(200, 201, 20, "ZenlessZoneZero.exe");
    private static readonly Observation Ready = new(Step.Ready, Client: Client);
    private static readonly Rectangle Label = new(1560, 931, 108, 36);

    [Theory]
    [InlineData("Start", false)]
    [InlineData("Update", false)]
    [InlineData("Start", true)]
    [InlineData("Update", true)]
    public async Task RecheckHoyoActionAfterClientLookup(string name, bool recovers)
    {
        var step = Enum.Parse<Step>(name);
        var calls = new List<int>();
        var n = 0;
        var reads = 0;
        var checkedAt = 0;
        var progress = new HoyoProgress { BoundClientRunning = () => { checkedAt = n; return false; } };
        Observation Poll()
        {
            var sample = ++n;
            if (n is 5 or 6) return Ready;
            if (n > 6) throw new InvalidOperationException();
            var action = new Observation(step, () => calls.Add(-sample), LauncherOwner: Host)
            {
                Control = new(Host, step, "42.1", new(1560, 931, 108, 36))
            };
            Observation Fresh()
            {
                Assert.Equal(sample, checkedAt);
                reads++;
                return action with
                {
                    HoyoPage = new(recovers && sample > 2 ? "Tab+Route" : "Tab", () => throw new InvalidOperationException()),
                    Invoke = () => calls.Add(sample)
                };
            }
            return action with { HoyoPage = new("Tab+Route", Fresh) };
        }
        Assert.Equal(Client, await WaitForClientAsync(Poll, _ => Task.CompletedTask, _ => { },
            default, hoyo: progress));
        Assert.Equal(2, reads);
        Assert.Equal(recovers ? [4] : Array.Empty<int>(), calls);
        var receipt = step == Step.Start ? progress.Receipt!.Start : progress.Receipt!.Update;
        Assert.Equal(recovers ? HoyoAction.Submitted : HoyoAction.NotAttempted, receipt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiryOrCancellationInsideTheLastReadDoesNotSubmit(bool cancel)
    {
        using var cts = new CancellationTokenSource();
        var progress = new HoyoProgress();
        var calls = 0;
        var reads = 0;
        var sample = new Observation(Step.Start, () => calls++, LauncherOwner: Host)
        {
            Control = new(Host, Step.Start, "42.1", new(1560, 931, 108, 36))
        };
        Observation Read()
        {
            reads++;
            if (cancel) cts.Cancel();
            else progress.Deadline = Environment.TickCount64;
            return sample with { HoyoPage = new("Tab", Read) };
        }
        var current = sample with { HoyoPage = new("Tab", Read) };
        var n = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(
            () => ++n <= 2 ? current : throw new InvalidOperationException(),
            _ => Task.CompletedTask, _ => { }, cts.Token, hoyo: progress));
        Assert.Equal(1, reads);
        Assert.Equal(0, calls);
        Assert.Equal(HoyoAction.NotAttempted, progress.Receipt!.Start);
    }

    [Theory]
    [InlineData("Start")]
    [InlineData("Update")]
    public async Task AClientSeenOnlyDuringFinalInspectionPreventsLaterRetries(string name)
    {
        var step = Enum.Parse<Step>(name);
        var calls = 0;
        var lookups = 0;
        var n = 0;
        var running = false;
        var progress = new HoyoProgress { BoundClientRunning = () => { lookups++; return running; } };
        var sample = new Observation(step, () => calls++, LauncherOwner: Host)
        {
            Control = new(Host, step, "42.1", new(1560, 931, 108, 36))
        };
        Observation Read()
        {
            running = true;
            return sample with { HoyoPage = new("Tab", Read, () => throw new InvalidOperationException()) };
        }
        Observation Poll()
        {
            if (++n is 5 or 6) return Ready;
            if (n > 6) throw new InvalidOperationException();
            if (n == 3) Assert.Equal(HoyoClient.ProcessSeen, progress.Receipt!.Client);
            running = false;
            return sample with { HoyoPage = new("Tab", Read) };
        }
        Assert.Equal(Client, await WaitForClientAsync(Poll, _ => Task.CompletedTask, _ => { }, default, hoyo: progress));
        Assert.Equal(2, lookups);
        Assert.Equal(0, calls);
        Assert.Equal(HoyoAction.NotAttempted, progress.Receipt!.Start);
        Assert.Equal(HoyoAction.NotAttempted, progress.Receipt!.Update);
    }

    private sealed class HoyoClock : TimeProvider
    {
        internal DateTimeOffset Now = new(new DateTime(2027, 1, 2, 3, 59, 59, DateTimeKind.Local));
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    [Theory]
    [InlineData("refresh")]
    [InlineData("process")]
    [InlineData("button")]
    public async Task DoNotSubmitIfTheGameDayChangesAtTheActionBoundary(string edge)
    {
        var clock = new HoyoClock();
        var day = new ProjectGameDay(new(2027, 1, 1), 4, clock);
        var n = 0;
        var calls = 0;
        var checks = 0;
        void Tick(string point)
        {
            if (edge == point) clock.Now = clock.Now.AddSeconds(2);
        }
        var progress = new HoyoProgress
        {
            BoundClientRunning = () => { if (++checks == 2) Tick("process"); return false; }
        };
        var sample = new Observation(Step.Start, () => calls++, LauncherOwner: Host)
        {
            Control = new(Host, Step.Start, "42.1", new(1560, 931, 108, 36))
        };
        Observation Read()
        {
            Tick("refresh");
            return sample with { HoyoPage = new("Tab", Read, Button) };
        }
        Observation Button()
        {
            Tick("button");
            return sample with { HoyoPage = new("Tab", Read) };
        }
        var current = sample with { HoyoPage = new("Tab", Read) };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => WaitForClientAsync(
            () => ++n <= 2 ? current : Ready, _ => Task.CompletedTask, _ => { }, default,
            hoyo: progress, requestedDay: day));
        Assert.Contains("2027-01-01", error.Message);
        Assert.Equal(2, n);
        Assert.Equal(0, calls);
        Assert.Equal(HoyoAction.NotAttempted, progress.Receipt!.Start);
    }

    [Fact]
    public async Task ChangingButtonOrPageIsNotASecondConfirmation()
    {
        var shared = new Observation(Step.Start, () => { }, LauncherOwner: Host)
        {
            HoyoPage = new("Tab", () => null),
            Control = new(Host, Step.Start, "42.1", new(1560, 931, 108, 36))
        };
        var n = 0;
        var calls = new List<int>();
        Observation Poll()
        {
            var frame = ++n;
            if (frame is 5 or 6) return Ready;
            if (frame > 6) throw new InvalidOperationException();
            var source = frame == 1 ? "Tab+Route" : "Tab";
            Observation? Read() => shared with
            {
                Control = frame == 3 ? shared.Control! with { Runtime = "other" } : shared.Control,
                Invoke = () => calls.Add(frame)
            };
            return shared with { HoyoPage = new(source, Read) };
        }
        Assert.Equal(Client, await WaitForClientAsync(Poll, _ => Task.CompletedTask, _ => { },
            default, hoyo: new()));
        Assert.Empty(calls);
    }

    [Theory]
    [InlineData("LLLLCC", "L")]
    [InlineData("LMTTCC", "LT")]
    [InlineData("MLTTCC", "MT")]
    [InlineData("LFTTCC", "LFT")]
    [InlineData("LFFTTCC", "LFT")]
    [InlineData("LUFTTCC", "LUT")]
    [InlineData("LUMLTTCC", "LUT")]
    [InlineData("ULTTCC", "UT")]
    [InlineData("LRMTTCC", "L")]
    [InlineData("RMLTTCC", "")]
    public async Task TheShortcutAndTabShareOnePageRequest(string sequence, string expected)
    {
        var n = 0;
        var sent = "";
        var progress = new HoyoProgress();
        var reasons = new List<string>();
        Observation Poll() => sequence[n++] switch
        {
            'L' => HoyoPageCommand(new(Step.Launch, () => sent += "L"), true),
            'M' => HoyoPageCommand(new(Step.Select, () => sent += "M"), false),
            'F' => RecheckHoyoTarget(Host, new(Step.Select, () => sent += "F"), null),
            'U' => new(Step.Update, () => sent += "U"),
            'R' => new(Step.Wait) { ClientRunning = true },
            'T' => new(Step.Start, () => sent += "T", LauncherOwner: Host)
                { Control = new(Host, Step.Start, "42.1", new(1560, 931, 108, 36)) },
            'C' => Ready,
            _ => throw new InvalidOperationException()
        };
        Assert.Equal(Client, await WaitForClientAsync(Poll, _ => Task.CompletedTask, reasons.Add,
            default, hoyo: progress));
        Assert.Equal(expected, sent);
        Assert.Equal(sequence.Length, n);
        if (sequence.Contains('F'))
            Assert.Equal(HoyoAction.NotAttempted, progress.Receipt!.Selection);
        if (sequence == "LLLLCC")
        {
            Assert.All(reasons.Take(4), r => Assert.Equal(Loc.Get("HY_NoControls"), r));
            Assert.Equal(HoyoAction.NotAttempted, progress.Receipt!.Start);
        }
    }

    [Fact]
    public void MissingControlsNeverAuthorizeAVisualClick()
    {
        foreach (var calibrated in new[] { false, true })
        {
            var empty = HoyoShellState(calibrated, 0, false);
            Assert.NotNull(empty);
            Assert.Equal(calibrated ? Step.Wait : Step.Select, empty.Step);
            Assert.True(empty.NoHoyoControls);
            Assert.False(empty.BlankHoyoShell);
            Assert.Null(empty.Invoke);
            Assert.Null(HoyoShellState(calibrated, 1, false));
            Assert.Null(HoyoShellState(calibrated, 8, true));
            foreach (int count in new[] { 1, 7 })
            {
                var passive = HoyoShellState(calibrated, count, true);
                Assert.NotNull(passive);
                Assert.Equal(calibrated, passive.BlankHoyoShell);
                Assert.Equal(!calibrated, passive.NoHoyoControls);
                Assert.Null(passive.Invoke);
            }
        }
    }

    [Theory]
    [InlineData("Launch")]
    [InlineData("Select")]
    [InlineData("Restore")]
    [InlineData("Start")]
    [InlineData("Update")]
    public async Task AClientAppearingDuringInspectionPreventsAllFurtherInput(string step)
    {
        var n = 0;
        var calls = 0;
        var progress = new HoyoProgress { BoundClientRunning = () => n == 1 };
        Observation Poll() => ++n switch
        {
            1 => new(Enum.Parse<Step>(step), () => calls++, LauncherOwner: Host),
            2 => new(Step.Start, () => calls++),
            3 => new(Step.Launch, () => calls++),
            4 => Ready,
            5 => Ready with { Client = Client with { Created = 21 } },
            6 or 7 => Ready,
            _ => throw new InvalidOperationException()
        };
        var result = await WaitForClientAsync(Poll, _ => Task.CompletedTask, _ => { }, default, hoyo: progress);
        Assert.Equal(Client, result);
        Assert.Equal(7, n);
        Assert.Equal(0, calls);
        Assert.Equal(new HoyoLaunchReceipt(HoyoAction.NotAttempted, HoyoAction.NotAttempted,
            HoyoAction.NotAttempted, HoyoAction.NotAttempted, HoyoClient.WindowSeen), progress.Receipt);
    }

    [Fact]
    public async Task TwoObservationsMustAgreeOnTheHostAndTheVerifiedVisualTarget()
    {
        var n = 0;
        var sent = new List<int>();
        Observation Page(Window owner, Rectangle? bounds)
        {
            int sample = n;
            return RecheckHoyoTarget(owner, new(Step.Start, () => sent.Add(sample), LauncherOwner: owner), bounds);
        }
        Observation Poll() => ++n switch
        {
            1 or 3 or 5 or 7 or 9 or 11 or 12 => Page(Host, Label),
            2 => Page(Host, null),
            4 => Page(Host with { Created = 11 }, Label),
            6 => Page(Host, HoyoDx12),
            8 => Page(Host with { Handle = 222 }, Label),
            10 => Page(Host, Label with { X = Label.X + 1 }),
            13 or 14 => Ready,
            _ => throw new InvalidOperationException()
        };
        await WaitForClientAsync(Poll, _ => Task.CompletedTask, _ => { }, default, hoyo: new());
        Assert.Equal([12], sent);
        Assert.Null(RecheckHoyoTarget(Host, new(Step.Start, () => { },
            LauncherOwner: Host with { Pid = 123 }), Label).Invoke);
    }

    [Fact]
    public void ExpiredOrCoveredHoverCannotRevalidateTheLabel()
    {
        long clock = 1;
        var check = new HoverCheck(() => null, () => clock, "HY_Stale") { Moved = true };
        Assert.Null(check.Read(() => null, default));
        clock += 751;
        Assert.False(check.Fresh);
        var calls = 0;
        var blocked = new HoverCheck(() => "covered", () => clock, "HY_Stale") { Moved = true };
        Assert.Equal("covered", blocked.Read(() => { calls++; return null; }, default));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("zzz-od", "ZenlessZoneZero.exe")]
    [InlineData("m7a", "StarRail.exe")]
    public void ANewClientMustBelongToThisHoYoPlayGeneration(string id, string name)
    {
        var game = Client with { Image = name };
        var origin = new StartupOrigin(Host, 15);
        var parents = new Dictionary<int, int> { [game.Pid] = Host.Pid };
        var parentTime = Host.Created;
        bool Verify(StartupOrigin start, Window actual) => HasLaunchOrigin(start, actual, parents, _ => parentTime);
        Assert.True(OwnsHoyoClient(id, origin, game, Verify));
        Assert.False(OwnsHoyoClient(id, null, game, Verify));
        Assert.False(OwnsHoyoClient(id, origin, game with { Created = 15 }, Verify));
        Assert.False(OwnsHoyoClient(id, origin, game with { Image = "Other.exe" }, Verify));
        Assert.False(OwnsHoyoClient(id, origin, game with { Pid = 77 }, Verify));
        parentTime++;
        Assert.False(OwnsHoyoClient(id, origin, game, Verify));
        parentTime--;
        parents[game.Pid]++;
        Assert.False(OwnsHoyoClient(id, origin, game, Verify));
    }

    [Fact]
    public void TimeoutsDistinguishPageUpdateAndLaunchCallsFromLateWindows()
    {
        var progress = new HoyoProgress();
        foreach (var (step, key) in new[] { (Step.Launch, "HY_PagePending"), (Step.Select, "HY_PagePending"),
            (Step.Update, "HY_UpdatePending"), (Step.Start, "HY_StartPending") })
        {
            progress.Begin();
            progress.Mark(step, HoyoAction.Attempted);
            Assert.Equal(Loc.Get(key), progress.TimeoutReason("fallback"));
            progress.Mark(step, HoyoAction.Submitted);
            Assert.Equal("fallback", progress.TimeoutReason("fallback"));
        }
        progress.Observe(new(Step.Wait) { ClientRunning = true });
        Assert.Equal(Loc.Get("HY_ProcessOnly"), progress.TimeoutReason("fallback"));
        progress.Observe(Ready);
        Assert.Equal(Loc.Get("HY_WindowOnly"), progress.TimeoutReason("fallback"));
        foreach (var language in Enum.GetValues<AppLanguage>())
        foreach (var key in new[] { "HY_NoControls", "HY_Page", "HY_PagePending", "HY_StartPending",
            "HY_UpdatePending", "HY_ProcessOnly", "HY_WindowOnly", "HY_HostTimeoutFmt" })
            Assert.DoesNotContain("HY_", Loc.Get(key, language));
    }
}

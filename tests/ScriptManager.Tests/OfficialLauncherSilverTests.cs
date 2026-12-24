using System.Security.Cryptography;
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

    [Fact]
    public async Task ADelayedClientNeedsOnePressAndTwoMatchingWindowChecks()
    {
        var b = Trace();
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
            });
        Assert.Equal(client, actual);
        Assert.Equal(10, ticks);
        Assert.Equal(1, started);
        Assert.Equal(3, inspections);
        Assert.Equal([530, 180, -1, 90, -2], events);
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

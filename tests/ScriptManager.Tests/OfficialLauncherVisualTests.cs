using System.Drawing;
using System.Security.Cryptography;
using System.Text.Json;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherVisualTests
{
    private static readonly string Digest = new('a', 64);

    [Theory]
    [InlineData(2600u, 2603u, false)]
    [InlineData(4199u, 0u, false)]
    [InlineData(4200u, 0u, true)]
    [InlineData(3150u, uint.MaxValue - 1049u, true)]
    [InlineData(3149u, uint.MaxValue - 1049u, false)]
    public void TheVisualAndSilverLaunchersUseOneIdleClock(uint now, uint input, bool ready) =>
        Assert.Equal(ready, DesktopIdleForClick(now, input));

    [Theory]
    [InlineData(AppLanguage.En)]
    [InlineData(AppLanguage.ZhHans)]
    [InlineData(AppLanguage.ZhHant)]
    public void PageMessagesAndTimeoutAreLocalized(AppLanguage language)
    {
        var keys = new[] { "Binding", "Version", "Window", "Size", "Selected", "Start", "Changed", "Idle",
            "Visible", "Client", "Capture", "TimeoutFmt", "Hung", "Reopened", "Recovered" };
        var all = Loc.GetKeys(language);
        foreach (var suffix in keys)
        {
            var key = "EF_" + suffix;
            Assert.Contains(key, all);
            Assert.DoesNotContain('\n', Loc.Get(key, language));
            Assert.DoesNotContain('\r', Loc.Get(key, language));
        }
        var text = string.Format(Loc.Get("EF_TimeoutFmt", language), Loc.Get("EF_Visible", language));
        Assert.DoesNotContain("{0}", text);
        Assert.Contains(Loc.Get("EF_Visible", language), text);
    }

    private static EndfieldPage Sample() =>
        new(1968, 1131, 144, Digest, Digest, Digest, Enumerable.Repeat((byte)0xAA, 185).ToArray());

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(74)]
    [InlineData(1406)]
    [InlineData(1479)]
    [InlineData(1480)]
    public void BlankOrSparseTitleIsNotACalibration(int whiteCount)
    {
        var bits = new byte[185];
        for (var i = 0; i < whiteCount; i++) bits[i / 8] |= (byte)(128 >> (i % 8));
        Assert.False(IsEndfieldPage(Sample() with { WhiteTitle = bits }));
    }

    private static OfficialLauncherProfile Fixture() =>
        new(Path.GetFullPath("fixture/Launcher.exe"), Path.GetFullPath("game/Endfield.exe"),
            Path.GetFullPath("fixture/9.10.23/Games.exe"), ["--game=endfield", "--reason=4"],
            UiLauncherSha256: Digest, EndfieldPage: Sample());

    [Fact]
    public void OnlyExplicitEndfieldProfilesCanUseTheObservedPage()
    {
        var p = Fixture();
        string? Check(OfficialLauncherProfile profile) => Validate("ok-end-field", profile);
        Assert.Null(Check(p));
        Assert.Null(Check(p with { UiLauncherPath = Path.GetFullPath("fixture/2.0.1.10/Games.exe") }));
        Assert.NotNull(Check(p with { LauncherPath = p.UiLauncherPath! }));
        Assert.NotNull(Check(p with { UiLauncherPath = Path.GetFullPath("fixture/other/Games.exe") }));
        Assert.NotNull(Check(p with { UiLauncherPath = Path.GetFullPath("other/2.0.0/Games.exe") }));
        Assert.NotNull(Check(p with { UiLauncherSha256 = null }));
        Assert.NotNull(Check(p with { EndfieldPage = Sample() with { RootSha256 = "" } }));
        Assert.NotNull(Check(p with { EndfieldPage = Sample() with { WhiteTitle = [] } }));
        Assert.NotNull(Check(p with { StartButton = "启动" }));
        Assert.NotNull(Check(p with { Arguments = null }));
        Assert.NotNull(Validate("ok-spa", p with { ClientPath = Path.GetFullPath("game/SilverPalaceClient-Win64-Shipping.exe") }));
        var json = JsonSerializer.Serialize(new { p.LauncherPath, p.ClientPath, p.UiLauncherPath }, AgentMessage.JsonOptions);
        var legacy = JsonSerializer.Deserialize<OfficialLauncherProfile>(json, AgentMessage.JsonOptions)!;
        Assert.Null(legacy.EndfieldPage);
        Assert.Null(Check(legacy));
    }

    [Theory]
    [InlineData(936, 494)]
    [InlineData(-3120, -680)]
    public void PhysicalClientCoordinatesDoNotApplyDpiTwice(int x, int y)
    {
        var p = Fixture();
        var area = EndfieldAction(p.EndfieldPage!);
        var client = new Rectangle(x, y, 1968, 1131);
        var button = new SilverButton(p, new(5, 10, 22, p.UiLauncherPath!), area.X + x, area.Y + y, area.Width, area.Height);
        Assert.Equal((x + 1653, y + 979), button.Center);
        var points = new HashSet<(int, int)>();
        Assert.True(OwnsSurface(client, button, (a, b) => points.Add((a, b))));
        Assert.Equal(119, points.Count);
        foreach (var pt in points)
            Assert.False(OwnsSurface(client, button, (a, b) => pt != (a, b)));
        Assert.False(OwnsSurface(client, button with { X = client.Right - 1 }, (_, _) => true));
    }

    [Fact]
    public void OnlyEnabledActionAndSelectedPageMatchAcrossChangingBackgrounds()
    {
        // Synthetic RGB test data only. No screenshot, identity, or host fingerprint.
        var p = Sample();
        var frame = new byte[1968 * 1131 * 3];
        int At(int x, int y) => (y * 1968 + x) * 3;
        string Pin(Rectangle area)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (var y = area.Top; y < area.Bottom; y++) hash.AppendData(frame, At(area.Left, y), area.Width * 3);
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        var start = EndfieldAction(p);
        for (var i = 0; i < 1480; i += 2)
            frame.AsSpan(At(263 + i % 37 * 4, 125 + i / 37 * 4), 3).Fill(255);
        for (var y = start.Top; y < start.Bottom; y++)
        for (var x = start.Left; x < start.Right; x++)
        {
            frame[At(x, y) + 1] = 250;
            frame[At(x, y) + 2] = 255;
        }
        var mask = new byte[start.Width * start.Height];
        for (var y = 7; y < start.Height - 7; y++)
        for (var x = 12; x < start.Width - 12; x++)
        {
            if ((x + y) % 5 != 0 && !(y == start.Height / 2 && x == 14)) continue;
            frame.AsSpan(At(start.X + x, start.Y + y), 3).Clear();
            mask[y * start.Width + x] = 1;
        }
        var row = At(start.X, start.Y + start.Height / 2);
        p = p with { SelectionSha256 = Pin(new(60, 510, 98, 98)),
            StartMaskSha256 = Convert.ToHexString(SHA256.HashData(mask)) };
        string? Result() => CheckEndfieldPixels(p, 1968, 1131, 144, frame);
        Assert.Null(Result());
        frame.AsSpan(At(0, 338), 140 * 1968 * 3).Fill(185);
        Assert.Null(Result());
        Assert.NotNull(CheckEndfieldPixels(p, 1968, 1131, 96, frame));
        Assert.NotNull(CheckEndfieldPixels(p, 1312, 754, 144, frame));
        frame[At(82, 530)] ^= 1;
        Assert.NotNull(Result());
        frame[At(82, 530)] ^= 1;
        frame[At(1600, 978)] ^= 255;
        Assert.NotNull(Result());
        frame[At(1600, 978)] ^= 255;
        for (var y = start.Top; y < start.Bottom; y++)
        for (var x = start.Left; x < start.Right; x++)
            if (frame[At(x, y) + 1] > 210) frame[At(x, y)] = 77;
        Assert.Null(Result());
        Array.Copy(frame, row, frame, At(460, 340), start.Width * 3);
        Assert.NotNull(Result());
        Array.Clear(frame, At(460, 340), start.Width * 3);
        Assert.Null(Result());
        var copy = frame.ToArray();
        for (var y = start.Top; y < start.Bottom; y++)
        for (var x = start.Left; x < start.Right; x++)
            if (frame[At(x, y) + 1] > 210) frame.AsSpan(At(x, y), 3).Fill(155);
        Assert.NotNull(Result());
        frame = copy;
        frame.AsSpan(At(0, 124), 165 * 1968 * 3).Clear();
        Assert.NotNull(Result());
    }

    [Theory]
    [InlineData("other-app")]
    [InlineData("other-client")]
    [InlineData("replacement")]
    [InlineData("hover-unknown")]
    [InlineData("capture-failed")]
    [InlineData("new-input")]
    [InlineData("cancel")]
    public void AChangedObservationCannotIssueAnInput(string eventName)
    {
        var p = Fixture();
        var b = new SilverButton(p, new(7, 6, 5, p.UiLauncherPath!), 130, 80, 200, 67);
        int samples = 0, presses = 0;
        using var stop = new CancellationTokenSource();
        SilverButton? SampleAgain()
        {
            if (++samples != 3) return b;
            if (eventName == "cancel") stop.Cancel();
            return eventName switch
            {
                "replacement" => b with { Window = b.Window with { Created = 45 } },
                "new-input" => b,
                "capture-failed" => throw new InvalidOperationException(),
                _ => null
            };
        }
        void Click() => ClickVerifiedSilver(b, SampleAgain, _ => { }, (_, _) => { },
            () => eventName == "new-input" ? (1, 2) : b.Center, () => presses++, () => { }, stop.Token, "终末地");
        if (eventName == "cancel") Assert.ThrowsAny<OperationCanceledException>(Click);
        else Assert.Throws<InvalidOperationException>(Click);
        Assert.Equal(0, presses);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task ExistingOrDelayedClientHasAtMostOneRequest(bool present, int expected)
    {
        var p = Fixture();
        var actual = new Window(7, 12, 18, p.ClientPath);
        var launcher = new Window(4, 8, 11, p.UiLauncherPath!);
        int clicks = 0, polls = 0;
        var result = await WaitForClientAsync(() =>
            present || polls >= 7 ? new(Step.Ready, Client: actual) : new(Step.Start, () => clicks++, LauncherOwner: launcher),
            _ => { Assert.True(++polls < 10); return Task.CompletedTask; }, _ => { }, default);
        Assert.Equal(actual, result);
        Assert.Equal(expected, clicks);
    }

    [Fact]
    public async Task OnceSentThePageIsNeverReadAgainWhileWaitingForAStableClient()
    {
        var p = Fixture();
        var client = new Window(9, 11, 13, p.ClientPath);
        int captures = 0, clicks = 0, checks = 0;
        var messages = new List<string>();
        var result = await WaitForClientAsync(() => ++captures == 1
                ? new(Step.Start, () => clicks++, Reason: "pending")
                : throw new InvalidOperationException("The page is no longer available"),
            _ => Task.CompletedTask, messages.Add, default,
            afterStart: () => ++checks <= 3 ? new(Step.Wait, Reason: "sent")
                : new(Step.Ready, Client: client, Reason: "sent"));
        Assert.Equal((1, 1, 5), (captures, clicks, checks));
        Assert.Equal(client, result);
        Assert.All(messages.Skip(1), message => Assert.Equal("sent", message));
    }
}

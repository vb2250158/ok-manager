using System.Windows.Automation;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherApEntryTests
{
    private const string Root = @"C:\Games\A P";
    private const string Old = Root + @"\1.0.2.2\launcher.exe";
    private const string New = Root + @"\1.1.1.1\launcher.exe";
    private static readonly ApInstallation.Entry Registered =
        new("蓝色星原：旅谣", Root, $"\"{New}\",0", "1.1.1.1");
    private static readonly OfficialLauncherProfile Profile =
        new(Old, @"C:\Games\Client\AzurPromilia.exe", StartButton: "启动游戏", HandoffForeground: true);

    [Fact]
    public void ResolutionIsUniqueCaseInsensitiveAndDoesNotRewriteTheBinding()
    {
        Assert.True(ApInstallation.Eligible(Profile));
        var install = ApInstallation.Select(Old, [Registered, Registered with { Icon = New.ToUpperInvariant() }]);
        Assert.Equal(New, install.Image, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(new Version(1, 1, 1, 1), install.Version);
        var updated = Profile with { LauncherPath = install.Image };
        var handoff = new DesktopHandoff(Profile);
        handoff.UseApLauncher(updated);
        Assert.Equal(updated, handoff.Requested);
        Assert.Equal(Old, Profile.LauncherPath);
        Assert.Equal(Profile, updated with { LauncherPath = Old });
        Assert.Null(Validate("ok-ap", updated));
        var background = new DesktopHandoff(Profile with { HandoffForeground = false });
        background.UseApLauncher(updated);
        Assert.Null(background.Requested);
        Assert.True(CanObserveAp("ok-ap", updated, true, true,
            new(new(1, 2, 3, install.Image), 4), new(10, 11, 12, Profile.ClientPath)));
    }

    [Fact]
    public void AFixedDigestOrSeparateUiNeverAuthorizesARedirect()
    {
        Assert.False(ApInstallation.Eligible(Profile with { UiLauncherSha256 = new string('a', 64) }));
        Assert.False(ApInstallation.Eligible(Profile with { UiLauncherSha256 = "" }));
        Assert.False(ApInstallation.Eligible(Profile with { UiLauncherPath = Old }));
        Assert.False(ApInstallation.Eligible(Profile with { RecoverStaleApLauncher = true }));
        Assert.False(ApInstallation.Eligible(Profile with { StartButton = "开始游戏" }));
        Assert.False(ApInstallation.Eligible(Profile with { LauncherPath = Root + @"\launcher.exe" }));
    }

    [Fact]
    public void StaleOrMultipleRegistrationsAreNotSortedIntoAChoice()
    {
        var other = Registered with { Icon = Root + @"\9.0.0.0\launcher.exe", Version = "9.0.0.0" };
        foreach (var rows in new ApInstallation.Entry[][] {
            [], [other, Registered], [Registered, other],
            [Registered with { Icon = Old, Version = "1.0.2.2" }],
            [Registered with { Icon = Root + @"\0.1.2.3\launcher.exe", Version = "0.1.2.3" }],
            [Registered with { Version = "1.0.0.0" }],
            [Registered with { Name = "蓝色星原补丁" }],
            [Registered with { Location = @"C:\Games\B" }],
            [Registered with { Icon = New.Replace("A P", "A P2") }],
            [Registered with { Icon = New + " --run" }],
            [Registered with { Icon = "", Location = Root }],
            [Registered with { Icon = Root + @"\1.1.1.1\AzurPromilia.exe" }] })
        {
            var error = Assert.Throws<InvalidOperationException>(() => ApInstallation.Select(Old, rows));
            Assert.DoesNotContain(Root, error.Message);
        }
    }

    [Theory]
    [InlineData(@"\\host\Games\1.1.1.1\launcher.exe")]
    [InlineData(@"\\?\C:\Games\1.1.1.1\launcher.exe")]
    [InlineData(@"C:\Games\1.1\launcher.exe")]
    [InlineData(@"C:\Games\1.1.01.1\launcher.exe")]
    [InlineData(@"C:\Games\1.1.1.1\launcher.exe:stream")]
    [InlineData(@"C:\Games\extra\..\1.1.1.1\launcher.exe")]
    [InlineData(@"C:\Games.\1.1.1.1\launcher.exe")]
    [InlineData(@"C:\Games\1.1.1.1 \launcher.exe")]
    [InlineData(@"C:\1.1.1.1\launcher.exe")]
    [InlineData(@"C:\Games\1.1.1.1\client.exe")]
    [InlineData(@"Games\1.1.1.1\launcher.exe")]
    public void OnlyCanonicalLocalVersionDirectoriesAreCandidates(string path) =>
        Assert.Null(ApInstallation.Shape(path));

    [Fact]
    public void PublisherAndExecutableVersionMustAgreeWithTheVerifiedRegistration()
    {
        var version = new Version(1, 1, 1, 1);
        const string vendor = ApInstallation.Publisher;
        Assert.True(ApInstallation.Identity(version, version, vendor, vendor));
        Assert.False(ApInstallation.Identity(version, version, vendor + " ", vendor));
        Assert.False(ApInstallation.Identity(version, version, vendor, vendor + "x"));
        Assert.False(ApInstallation.Identity(version, version, vendor, null));
        Assert.False(ApInstallation.Identity(version, new(1, 1, 1, 2), vendor, vendor));
    }

    [Fact]
    public void PresentBindingWinsAndUnsignedSiblingIsNeverTrusted()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var launcher = Path.Combine(root.CreateSubdirectory("1.1.1.1").FullName, "launcher.exe");
            File.WriteAllText(launcher, "fixture only");
            Assert.Throws<InvalidOperationException>(() => ApInstallation.Resolve(launcher, default));
            var install = Assert.IsType<ApInstallation>(ApInstallation.Shape(launcher));
            Assert.Throws<InvalidOperationException>(() => install.Pin(null).Dispose());
            Assert.Equal("fixture only", File.ReadAllText(launcher));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void AnEmptyShellCannotContainLoginProgressOrActionableControls()
    {
        Assert.True(ApFocus.Empty(2, 2, ControlType.Pane.Id, "", false, false));
        Assert.False(ApFocus.Empty(2, 3, ControlType.Group.Id, "", false, false));
        Assert.False(ApFocus.Empty(2, 2, ControlType.Pane.Id, "", true, false));
        Assert.False(ApFocus.Empty(2, 2, ControlType.Group.Id, "", false, true));
        foreach (var kind in new[] { ControlType.Button, ControlType.Edit, ControlType.ProgressBar, ControlType.Window })
            Assert.False(ApFocus.Empty(2, 2, kind.Id, "", false, false));
        foreach (var name in new[] { "更新", "登录", "启动游戏", "公告", "确定", "支付" })
            Assert.False(ApFocus.Empty(2, 2, ControlType.Group.Id, name, false, false));
    }

    [Fact]
    public void ActivationNeverTakesFocusFromAnotherAppOrAnotherRun()
    {
        Assert.True(ApFocus.Allowed(1, 1, 2, 3, 4200));
        Assert.True(ApFocus.Allowed(2, 1, 2, 3, 4200));
        Assert.False(ApFocus.Allowed(1, 1, 2, 3, 4199));
        Assert.False(ApFocus.Allowed(0, 0, 2, 3, 9999));
        Assert.False(ApFocus.Allowed(3, 1, 2, 3, 9999));
        Assert.False(ApFocus.Allowed(4, 1, 2, 3, 9999));
        var focus = new ApFocus();
        var host = new Window(1, 2, 3, New);
        var blank = new Observation(Step.Wait, LauncherOwner: host) { BlankApShell = true };
        void Never(ApFocus.Frame _) => throw new InvalidOperationException();
        static ApFocus.Frame Read(Window host) => new(host, 1, 42);
        Assert.Null(focus.Observe(blank, Read, Never).Invoke);
        Assert.Null(focus.Observe(blank with { LauncherOwner = host with { Created = 4 } }, Read, Never).Invoke);
        Assert.Null(focus.Observe(blank with { ClientRunning = true }, Read, Never).Invoke);
        Assert.Null(focus.Observe(blank, Read, Never).Invoke);
        Assert.Null(focus.Observe(blank with { BlankApShell = false }, Read, Never).Invoke);
        Assert.Null(focus.Observe(blank, Read, Never).Invoke);
    }

    [Fact]
    public void AnInitiallyBusyDesktopDoesNotExhaustTheOnlyForegroundRequest()
    {
        var focus = new ApFocus();
        var host = new Window(11, 12, 13, New);
        var blank = new Observation(Step.Wait, LauncherOwner: host) { BlankApShell = true };
        int calls = 0;
        Observation Poll(ApFocus.Frame? frame) => focus.Observe(blank, _ => frame, _ => calls++);
        var stable = new ApFocus.Frame(host, 4, 5);
        Assert.Null(Poll(null).Invoke);
        Assert.Null(Poll(null).Invoke);
        Assert.Null(Poll(stable with { LastInput = 4 }).Invoke);
        Assert.Null(Poll(stable with { Source = 2 }).Invoke);
        Assert.Null(Poll(stable).Invoke);
        var activation = Poll(stable);
        Assert.Equal(Step.Select, activation.Step);
        activation.Invoke!();
        Assert.Null(Poll(stable).Invoke);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void AnExpiredRequestCannotObserveRegistrationsOrRedirect()
    {
        var token = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => ApInstallation.Resolve(Old, token));
        var entry = new ApEntry(Profile, null, token, long.MaxValue, null);
        Assert.Throws<OperationCanceledException>(() => entry.Inspect());
        Assert.Equal(Profile, entry.Profile);
    }

    [Fact]
    public void ConflictingRegistryRecordsReportBothVersionsButDoNotRevealTheLocation()
    {
        var other = Registered with { Icon = Root + @"\1.1.1.2\launcher.exe", Version = "1.1.1.2" };
        var error = Assert.Throws<InvalidOperationException>(() => ApInstallation.Select(Old, [Registered, other]));
        Assert.Contains("1.1.1.1", error.Message);
        Assert.Contains("1.1.1.2", error.Message);
        Assert.DoesNotContain(Root, error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForegroundRequestOnlyCausesReinspectionAndNeverStartsByItself(bool controlsReturn)
    {
        var focus = new ApFocus();
        var ap = new ApProgress();
        int activate = 0, start = 0, tick = 0;
        var host = new Window(1, 2, 3, New);
        var game = new Window(20, 21, 22, Profile.ClientPath);
        using var stop = new CancellationTokenSource();
        Observation Inspect()
        {
            var next = controlsReturn && tick >= 4
                ? ChooseAction(true, false, [], [], [() => start++]) with { LauncherOwner = host }
                : new Observation(Step.Wait, LauncherOwner: host) { BlankApShell = true };
            return focus.Observe(next, h => new(h, 1, 2), _ => activate++);
        }
        Observation Poll() => ap.Track(start == 1 ? game : null, start == 1, null, _ => false);
        var done = WaitForClientAsync(() => ap.Observe(Inspect, Poll, stop.Token, null),
            _ => { if (++tick == 12) stop.Cancel(); return Task.CompletedTask; }, _ => { }, stop.Token);
        if (controlsReturn) Assert.Equal(game, await done);
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => done);
        Assert.Equal((1, controlsReturn ? 1 : 0), (activate, start));
    }
}

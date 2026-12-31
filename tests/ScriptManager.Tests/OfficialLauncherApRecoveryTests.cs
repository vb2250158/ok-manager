using System.Text.Json;
using ScriptManager.Core.Models;
using Rect = System.Windows.Rect;
using System.Windows.Automation;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherApRecoveryTests
{
    private static readonly Window Old = new(1, 20, 100, "launcher.exe");
    private static readonly Window Fresh = new(2, 30, 300, "launcher.exe");
    private static readonly Window Game = new(3, 40, 400, "AzurPromilia.exe");
    private static readonly Rect Bounds = new(100, 100, 80, 35);

    [Fact]
    public void OnlyOptedInMainDesktopWithBoundLauncherCanRecover()
    {
        var p = new OfficialLauncherProfile(@"C:\AP\launcher.exe", @"C:\AP\AzurPromilia.exe",
            StartButton: "启动游戏", UiLauncherSha256: new('7', 64)) { RecoverStaleApLauncher = true };
        Assert.True(ApRecovery.Enabled("ok-ap", p, true));
        Assert.False(ApRecovery.Enabled("ok-ap", p, false));
        Assert.False(ApRecovery.Enabled("ok-spa", p, true));
        Assert.False(ApRecovery.Enabled("ok-ap", p with { RecoverStaleApLauncher = false, CloseOwnedLauncher = true }, true));
        Assert.False(ApRecovery.Enabled("ok-ap", p with { UiLauncherSha256 = null }, true));
        Assert.False(ApRecovery.Enabled("ok-ap", p with { UiLauncherSha256 = new('Z', 64) }, true));
        Assert.False(ApRecovery.Enabled("ok-ap", p with { StartButton = "开始游戏" }, true));
        Assert.False(ApRecovery.Enabled("ok-ap", p with { UiLauncherPath = p.LauncherPath }, true));
        Assert.False(ApRecovery.Enabled("ok-ap", p with { Arguments = ["--other"] }, true));
        Assert.False(ApRecovery.Enabled("ok-ap", p with { ClientPath = p.LauncherPath }, true));
    }

    [Fact]
    public void BoundDailyResolvesTheExplicitSwitchWithoutWritingBack()
    {
        var dir = Directory.CreateTempSubdirectory("ap-recovery-test-");
        try
        {
            string Local(string n) => Path.Combine(dir.FullName, n);
            var paths = new AppPaths(dir.FullName);
            var manifest = new ScriptManifest
            {
                Id = "ok-ap", IsOkScript = true, Executable = Local("python.exe"),
                Source = new() { Type = DownloadSourceType.GitCheckout }
            }.ForOfficialClient();
            var file = Path.Combine(Directory.CreateDirectory(Local("custom/official-launchers")).FullName, "ok-ap.json");
            var bootstrap = Path.Combine(Directory.CreateDirectory(Local("custom/attach-only")).FullName, "ok-ap.py");
            File.WriteAllText(bootstrap, "");
            var json = new Dictionary<string, object>
            {
                ["launcherPath"] = Local("Launcher/launcher.exe"), ["clientPath"] = Local("Game/AzurPromilia.exe"),
                ["startButton"] = "启动游戏", ["uiLauncherSha256"] = new string('b', 64)
            };
            void Check(bool enabled)
            {
                var text = JsonSerializer.Serialize(json);
                File.WriteAllText(file, text);
                var launch = paths.ResolveSessionLaunch(manifest, "-X utf8 -u \"main.py\" -t 1");
                Assert.Null(launch.Error);
                Assert.Contains(bootstrap, launch.Arguments);
                var profile = Assert.IsType<OfficialLauncherProfile>(launch.OfficialLauncher);
                Assert.Equal(enabled, ApRecovery.Enabled("ok-ap", profile, true));
                Assert.False(ApRecovery.Enabled("ok-ap", profile, false));
                Assert.Equal(text, File.ReadAllText(file));
            }
            Check(false);
            json["recoverStaleApLauncher"] = true;
            Check(true);
            json.Remove("uiLauncherSha256");
            Check(false);
        }
        finally { dir.Delete(true); }
    }

    private static Observation Start(Window owner, Action invoke) =>
        new(Step.Start, invoke, LauncherOwner: owner) { ApIdleGroup = true, ApBounds = Bounds };

    // Two independent launcher identities, a single original deadline, no real process, input or disk.
    private sealed class Scenario
    {
        internal long Millis;
        internal int OldStarts, NewStarts, Resets, Reopens;
        internal readonly List<long> Inspections = [];
        internal bool StaleClient, Armed = true, NewClient = true, OwnNew = true, Reopened = true;
        internal int FailSample = -1;
        internal Func<Observation, Observation> First = s => s;
        internal Func<Observation, Observation> Second = s => s;
        internal Action<int>? Delay;
        internal long Deadline = 180_000;
        internal int Duration;

        internal async Task<Window> Run()
        {
            using var cts = new CancellationTokenSource();
            var ap = new ApProgress();
            long fresh = 0;
            var recovery = new ApRecovery(200, Deadline, () => Millis, (host, rect) =>
            {
                Assert.Equal((Old, Bounds), (host, rect));
                Inspections.Add(Millis);
                return Inspections.Count != FailSample;
            }, (host, rect) =>
            {
                Reopens++;
                fresh = Millis;
                return Reopened;
            }, (h, bounds) => OwnNew && h == Fresh && bounds == Bounds, null, (_, _) => Armed);

            Observation Inspect() => Resets == 0
                ? First(Start(Old, () => OldStarts++))
                : Second(Start(Fresh, () => NewStarts++));
            Observation Poll()
            {
                bool seen = StaleClient || NewStarts == 1 && NewClient && Millis - fresh >= 7_090;
                return ap.Track(seen ? Game : null, seen, null, _ => false);
            }
            return await WaitForClientAsync(() =>
            {
                var state = ap.Observe(Inspect, Poll, cts.Token, null);
                return recovery.Observe(state, ap.Stage, () => { Resets++; ap = new ApProgress(); });
            }, _ =>
            {
                Millis += 1000;
                Delay?.Invoke(++Duration);
                if (Millis >= Deadline) cts.Cancel();
                return Task.CompletedTask;
            }, _ => { }, cts.Token);
        }
    }

    [Fact]
    public async Task ReusedWindowWaitsFullObservationThenStartsOnlyTheNewOfficialRoot()
    {
        var s = new Scenario();
        Assert.Equal(Game, await s.Run());
        Assert.Equal((1, 1, 1, 1), (s.OldStarts, s.Reopens, s.Resets, s.NewStarts));
        Assert.Equal([1_000L, 55_000, 60_000, 65_000], s.Inspections);
        Assert.Equal(74_000, s.Millis);
    }

    [Fact]
    public async Task OneDispatchCannotChainEvenWhenTheNewLaunchAlsoTimesOut()
    {
        var s = new Scenario { NewClient = false };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(s.Run);
        Assert.Equal((1, 1, 1, 1, 180_000), (s.OldStarts, s.Reopens, s.Resets, s.NewStarts, s.Millis));
    }

    [Fact]
    public async Task LateClientOnTheLastPollTakesPrecedenceOverRecovery()
    {
        var s = new Scenario();
        s.Delay = n => s.StaleClient = n >= 65;
        Assert.Equal(Game, await s.Run());
        Assert.Equal((1, 0, 0), (s.OldStarts, s.Reopens, s.NewStarts));
    }

    [Fact]
    public async Task ClientDisappearingBeforeNextPollCannotRearmRecovery()
    {
        var s = new Scenario();
        s.Delay = n => s.StaleClient = n == 62;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(s.Run);
        Assert.Equal((1, 0), (s.OldStarts, s.Reopens));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task AChangedSampleDisarmsTheWholeDispatch(int inspection)
    {
        var s = new Scenario { FailSample = inspection };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(s.Run);
        Assert.Equal(inspection, s.Inspections.Count);
        Assert.Equal((1, 0), (s.OldStarts, s.Reopens));
    }

    [Theory]
    [InlineData("cold")]
    [InlineData("restored")]
    [InlineData("update")]
    [InlineData("same-age")]
    [InlineData("no-group")]
    [InlineData("initial-input-or-coverage")]
    [InlineData("gap")]
    [InlineData("short")]
    public async Task NoOwnerOrTimeOrPriorActionCannotAuthorizeATrayExit(string reason)
    {
        var s = new Scenario();
        s.First = state => s.Duration != 0 ? state : reason switch
        {
            "cold" => new(Step.Launch, () => { }),
            "restored" => new(Step.Restore, () => { }),
            "update" => new(Step.Update, () => { }),
            "same-age" => state with { LauncherOwner = Old with { Created = 200 } },
            "no-group" => state with { ApIdleGroup = false },
            _ => state
        };
        if (reason == "initial-input-or-coverage") s.Armed = false;
        if (reason == "gap") s.Delay = n => { if (n == 63) s.Millis += 11_000; };
        if (reason == "short") s.Deadline = 109_000;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(s.Run);
        Assert.Equal((0, 0), (s.Reopens, s.NewStarts));
    }

    [Fact]
    public async Task UncertainTrayExitNeverBecomesAnOrdinarySecondStart()
    {
        var s = new Scenario { Reopened = false };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(s.Run);
        Assert.Equal((1, 1, 0, 0), (s.OldStarts, s.Reopens, s.Resets, s.NewStarts));
    }

    [Theory]
    [InlineData("borrowed")]
    [InlineData("replacement")]
    [InlineData("old")]
    [InlineData("update")]
    [InlineData("late")]
    public async Task ReentryRequiresTheExactNewRootAndAnIdleStartGroup(string issue)
    {
        var s = new Scenario { OwnNew = issue != "borrowed" };
        s.Second = state => issue switch
        {
            "replacement" => state with { LauncherOwner = Fresh with { Created = 999 } },
            "old" => state with { LauncherOwner = Old },
            "update" => new(Step.Update, () => throw new Exception("unsolicited update")),
            "late" => new(Step.Ready, Client: Game),
            _ => state
        };
        await Assert.ThrowsAsync<InvalidOperationException>(s.Run);
        Assert.Equal((1, 1, 0), (s.OldStarts, s.Reopens, s.NewStarts));
    }

    [Fact]
    public void OnlyOneOwnerTreeAndOneExplicitExitItem()
    {
        var group = new[] {Old, Fresh, Fresh with {Pid = 8}, Fresh with {Pid = 9}};
        Dictionary<int,int> tree = new() { [1] = 91, [2] = 1, [8] = 2, [9] = 1 };
        Assert.True(ApTray.OneGroup(Old, group, tree));
        Assert.False(ApTray.OneGroup(Old with { Created = 777 }, group, tree));
        Assert.False(ApTray.OneGroup(Old, group, new(tree) { [2] = 8 }));
        Assert.False(ApTray.OneGroup(Old, group, new(tree) { [2] = 41 }));
        Assert.False(ApTray.OneGroup(Old, group, new(tree) { [33] = 8 }));
        Assert.False(ApTray.OneGroup(Old, group, []));
        Assert.True(ApTray.UniqueExit(["打开主窗口", "退出启动器"]));
        Assert.False(ApTray.UniqueExit(["打开", "退出启动器", "退出启动器"]));
        Assert.False(ApTray.UniqueExit(["打开", "退出游戏"]));
        Assert.False(ApTray.UniqueExit(["打开", "立即退出启动器"]));
        Assert.False(ApTray.UniqueExit(["退出启动器"]));
        Assert.False(ApTray.UniqueExit(["打开其他应用", "退出启动器"]));
        Assert.False(ApTray.IconLabel("打开蓝色星原公告"));
        Assert.True(ApTray.IconLabel("蓝色星原"));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public void OnlyTwoFullExitReadingsPermitAnotherOfficialLaunch(bool rootGone, int goodReads)
    {
        int quit = 0, polls = 0, elapsed = 0;
        var ready = ApTray.Retired(rootGone, () => quit++, () => ++polls <= goodReads, ms => elapsed += ms);
        Assert.Equal(goodReads == 2, ready);
        Assert.Equal(rootGone ? 0 : 1, quit);
        Assert.Equal(goodReads == 0 ? 4500 : 1150, elapsed);
    }

    [Fact]
    public void InputOrLateClientDuringFinalGracePeriodAbortsRelease()
    {
        var once = 0;
        Assert.Throws<OperationCanceledException>(() => ApTray.Retired(false, () => once++, () => true,
            ms => { if (ms == 1000) throw new OperationCanceledException(); }));
        Assert.Equal(1, once);
    }

    [Fact]
    public async Task OrdinaryColdLaunchContinuesDirectlyToTheClient()
    {
        var s = new Scenario();
        s.First = state => s.Duration == 0 ? new(Step.Launch, () => { }) : state;
        s.Delay = n => s.StaleClient = n >= 7;
        Assert.Equal(Game, await s.Run());
        Assert.Equal((1, 0, 0, 0), (s.OldStarts, s.Reopens, s.Resets, s.NewStarts));
        Assert.Empty(s.Inspections);
    }

    [Fact]
    public void NewsAndUpdateActionsAreDistinct()
    {
        Assert.False(ApRecovery.Busy("更新", ControlType.ListItem));
        Assert.False(ApRecovery.Busy("更新", ControlType.Text));
        Assert.True(ApRecovery.Busy("更新", ControlType.Button));
        Assert.True(ApRecovery.Busy("", ControlType.ProgressBar));
        Assert.True(ApRecovery.Busy("暂停", ControlType.Text));
        Assert.True(ApRecovery.Busy("提示", ControlType.Window));
    }
}

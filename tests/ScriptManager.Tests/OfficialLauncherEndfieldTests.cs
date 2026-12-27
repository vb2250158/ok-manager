using System.Security.Cryptography;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherEndfieldTests
{
    private static readonly Window Old = new(73, 14, 900, "Games.exe");
    private static readonly Window Client = new(92, 36, 1020, "Endfield.exe");

    private static Observation Hung(EndfieldRecovery recovery, Window? host = null, bool bound = true) =>
        recovery.Inspect(host ?? Old, true, true, bound, _ => throw new InvalidOperationException())!;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(179)]
    public async Task ResumingTheSameWindowDoesNotRestartOrReportAFinalFailure(int stalls)
    {
        var messages = new List<string>();
        var recovery = new EndfieldRecovery(messages.Add);
        int seen = 0, actions = 0, clientReads = 0;
        var result = await WaitForClientAsync(() =>
        {
            if (++seen <= stalls) return Hung(recovery);
            Assert.Equal(stalls + 1, seen);
            Assert.Null(recovery.Inspect(Old, true, false, false, _ => false));
            return new(Step.Start, () => actions++, LauncherOwner: Old);
        }, _ => Task.CompletedTask, text => Assert.NotEqual(Loc.Get("EF_Idle"), text), default,
            afterStart: () => ++clientReads == 1 ? new(Step.Wait) : new(Step.Ready, Client: Client));
        Assert.Equal(Client, result);
        Assert.Equal((1, 3), (actions, clientReads));
        recovery.ClientReady();
        if (stalls < 3) Assert.Empty(messages);
        else Assert.Equal([Loc.Get("EF_Hung"), Loc.Get("EF_Recovered")], messages);
    }

    [Fact]
    public async Task AHiddenWindowIsNotAnExitAndOnlyOneOfficialReopenCanLeadToOnePress()
    {
        var messages = new List<string>();
        var recovery = new EndfieldRecovery(messages.Add);
        int checks = 0, launches = 0, presses = 0, clients = 0;
        var fresh = Old with { Created = 901 };
        var result = await WaitForClientAsync(() =>
        {
            ++checks;
            if (checks <= 3) return Hung(recovery);
            if (checks < 10)
            {
                var wait = recovery.Inspect(null, checks == 4, false, false,
                    original => original == Old && checks >= 6);
                if (wait != null) return wait;
                Assert.Equal(7, checks);
                Assert.Equal(EndfieldEntry.Reopen, recovery.Entry);
                return new(Step.Launch)
                {
                    TryOpenEndfield = () => { ++launches; recovery.RootOpened(); return true; }
                };
            }
            Assert.Equal(10, checks);
            Assert.Null(recovery.Inspect(fresh, true, false, false, _ => false));
            return new(Step.Start, () => ++presses, LauncherOwner: fresh);
        }, _ => Task.CompletedTask, _ => { }, default, afterStart: () =>
        {
            ++clients;
            return new(Step.Ready, Client: Client);
        });
        Assert.Equal(Client, result);
        Assert.Equal((1, 1, 2), (launches, presses, clients));
        recovery.ClientReady();
        Assert.Equal([Loc.Get("EF_Hung"), Loc.Get("EF_Reopened"), Loc.Get("EF_Recovered")], messages);
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("alive")]
    [InlineData("popup")]
    [InlineData("other-window")]
    [InlineData("pid-reused")]
    [InlineData("update-page")]
    [InlineData("already-opened")]
    [InlineData("client-seen")]
    [InlineData("transient")]
    public void NoReopenOnUncertainExitUpdateOrReplacement(string reason)
    {
        var recovery = new EndfieldRecovery(null);
        if (reason == "already-opened") recovery.RootOpened();
        if (reason == "update-page") Assert.Null(recovery.Inspect(Old, true, false, true, _ => false));
        Hung(recovery);
        if (reason != "transient")
        {
            Hung(recovery, bound: reason != "popup");
            Hung(recovery);
        }
        if (reason == "other-window") Hung(recovery, Old with { Handle = 55 });
        if (reason == "pid-reused") Hung(recovery, Old with { Created = 999 });
        if (reason == "client-seen") recovery.ClientSeen();
        for (var i = 0; i < 5; ++i)
        {
            var wait = recovery.Inspect(null, reason == "hidden", false, false, _ => reason != "alive");
            Assert.NotNull(wait);
            Assert.Equal(Step.Wait, wait.Step);
            Assert.Null(wait.Invoke);
            Assert.NotEqual(EndfieldEntry.Reopen, recovery.Entry);
        }
    }

    [Fact]
    public async Task ARejectedLastSnapshotDoesNotConsumeTheSingleLaunch()
    {
        var recovery = new EndfieldRecovery(null);
        int polls = 0, attempts = 0, launches = 0;
        var result = await WaitForClientAsync(() =>
        {
            if (++polls <= 3) return Hung(recovery);
            if (polls > 8) return new(Step.Ready, Client: Client);
            var waiting = recovery.Inspect(null, false, false, false, _ => true);
            if (polls < 7 && waiting != null) return waiting;
            return new(Step.Launch)
            {
                TryOpenEndfield = () =>
                {
                    if (++attempts == 1) return false;
                    ++launches;
                    recovery.RootOpened();
                    return true;
                }
            };
        }, _ => Task.CompletedTask, _ => { }, default);
        Assert.Equal(Client, result);
        Assert.Equal((2, 1), (attempts, launches));
    }

    [Fact]
    public async Task AnUnknownLaunchResultEndsTheAttemptWithoutReplay()
    {
        int attempts = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => WaitForClientAsync(
            () => new(Step.Launch)
            {
                TryOpenEndfield = () => { attempts++; throw new InvalidOperationException(); }
            }, _ => Task.CompletedTask, _ => { }, default));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void ColdStartAndOrdinaryTrayWakeAreSeparateFromAHiddenStalledHost()
    {
        var normal = new EndfieldRecovery(null);
        Assert.Null(normal.Inspect(null, false, false, false, _ => false));
        Assert.Equal(EndfieldEntry.Cold, normal.Entry);
        Assert.Null(normal.Inspect(null, true, false, false, _ => false));
        Assert.Equal(EndfieldEntry.Tray, normal.Entry);
        Assert.NotNull(normal.Inspect(null, false, false, false, _ => false));
        Assert.Equal(EndfieldEntry.Watch, normal.Entry);

        var next = new EndfieldRecovery(null);
        Assert.Null(next.Inspect(null, true, false, false, _ => false));
        next.RootOpened();
        Assert.NotNull(next.Inspect(null, true, false, false, _ => false));
        Assert.NotNull(next.Inspect(null, false, false, false, _ => true));
        Assert.Equal(EndfieldEntry.Watch, next.Entry);
    }

    [Fact]
    public void InterruptedSamplesDoNotConfirmAHangAndAnArrivingPageWinsOverRelaunch()
    {
        var messages = new List<string>();
        var recovery = new EndfieldRecovery(messages.Add);
        Hung(recovery);
        Hung(recovery);
        Assert.NotNull(recovery.Inspect(null, true, false, false, _ => true));
        Hung(recovery);
        Assert.Empty(messages);
        Hung(recovery);
        Hung(recovery);
        Assert.Single(messages);
        Assert.NotNull(recovery.Inspect(null, false, false, false, _ => true));
        Assert.Null(recovery.Inspect(Old with { Created = 901 }, true, false, false, _ => false));
        Assert.Equal(EndfieldEntry.Watch, recovery.Entry);
        Assert.NotNull(recovery.Inspect(null, false, false, false, _ => true));
    }

    [Fact]
    public async Task ARunningGameWinsOverAnUnresponsiveLauncherWithoutAnyAction()
    {
        var recovery = new EndfieldRecovery(null);
        int reads = 0;
        var found = await WaitForClientAsync(() =>
        {
            if (++reads <= 3) return Hung(recovery);
            recovery.ClientSeen();
            return reads == 4 ? new(Step.Wait) : new(Step.Ready, Client: Client);
        }, _ => Task.CompletedTask, _ => { }, default,
            started: () => throw new InvalidOperationException("existing game"));
        Assert.Equal(Client, found);
        Assert.Equal(6, reads);
    }

    [Fact]
    public async Task UnresponsiveWindowRetainsTheOriginalBudgetAndNeverClicks()
    {
        using var stop = new CancellationTokenSource();
        var messages = new List<string>();
        var recovery = new EndfieldRecovery(messages.Add);
        var observations = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(
            () => Hung(recovery), _ =>
            {
                if (++observations == 180) stop.Cancel();
                return Task.CompletedTask;
            }, reason => Assert.Equal(Loc.Get("EF_Hung"), reason), stop.Token));
        Assert.Equal(180, observations);
        Assert.Equal(Loc.Get("EF_Hung"), Assert.Single(messages));
    }

    [Fact]
    public void OnlyTheConfiguredTrayVersionCanBeWokenAlongsideTheRoot()
    {
        var folder = Path.GetFullPath("fixture");
        var root = Path.Combine(folder, "Launcher.exe");
        var host = Path.Combine(folder, "1.0", "Games.exe");
        var newer = Path.Combine(folder, "2.0", "Games.exe");
        var unrelated = Path.Combine(folder + "2", "1.0", "Games.exe");
        Assert.False(EndfieldConflict(host, root, host, allowTrayHost: true));
        Assert.True(EndfieldConflict(host, root, host, allowTrayHost: false));
        foreach (var tray in new[] { true, false })
        {
            Assert.True(EndfieldConflict(host, root, newer, tray));
            Assert.True(EndfieldConflict(host, root, null, tray));
            Assert.False(EndfieldConflict(host, root, unrelated, tray));
        }
    }

    [Fact]
    public void ReopenVerifiesBothBinariesAndTheLastProcessAndCancellationSnapshot()
    {
        var folder = Directory.CreateTempSubdirectory("endfield-entry-");
        try
        {
            var root = Path.Combine(folder.FullName, "Launcher.exe");
            var host = Path.Combine(folder.CreateSubdirectory("1.0").FullName, "Games.exe");
            var game = Path.Combine(folder.FullName, "Endfield.exe");
            File.WriteAllText(root, "root");
            File.WriteAllText(host, "host");
            string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            var page = new EndfieldPage(0, 0, 0, Hash(root), "", "", []);
            var profile = new OfficialLauncherProfile(root, game, host,
                ["--game=endfield", "--reason=4"], UiLauncherSha256: Hash(host), EndfieldPage: page);
            Assert.True(CanOpenEndfield(profile, page, EndfieldEntry.Reopen, (_, _) => false, default, null));
            Assert.True(CanOpenEndfield(profile, page, EndfieldEntry.Tray, (path, _) => path == host,
                default, null, _ => true));
            Assert.False(CanOpenEndfield(profile, page, EndfieldEntry.Tray, (_, _) => false,
                default, null, _ => false));
            Assert.False(CanOpenEndfield(profile, page, EndfieldEntry.Tray, (path, _) => path == game,
                default, null, _ => true));
            Assert.False(CanOpenEndfield(profile, page, EndfieldEntry.Watch, (_, _) => false, default, null));
            foreach (var active in new[] { root, host, game })
                Assert.False(CanOpenEndfield(profile, page, EndfieldEntry.Reopen, (path, _) => path == active, default, null));
            using var stop = new CancellationTokenSource();
            Assert.ThrowsAny<OperationCanceledException>(() =>
                CanOpenEndfield(profile, page, EndfieldEntry.Reopen, (_, _) => { stop.Cancel(); return false; }, stop.Token, null));
            Assert.ThrowsAny<OperationCanceledException>(() =>
                CanOpenEndfield(profile, page, EndfieldEntry.Reopen, (_, _) => false, default, Environment.TickCount64));
            File.WriteAllText(host, "updated");
            Assert.Throws<InvalidOperationException>(() =>
                CanOpenEndfield(profile, page, EndfieldEntry.Reopen, (_, _) => false, default, null));
            File.WriteAllText(root, "updated");
            Assert.Throws<InvalidOperationException>(() =>
                CanOpenEndfield(profile, page, EndfieldEntry.Cold, (_, _) => false, default, null));
        }
        finally { folder.Delete(true); }
    }
}

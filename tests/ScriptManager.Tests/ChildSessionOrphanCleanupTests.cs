using ScriptManager.Core.Models;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class ChildSessionOrphanCleanupTests : IDisposable
{
    private readonly string _tempRoot;

    public ChildSessionOrphanCleanupTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "ChildSessionOrphanTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void FilterOtherUserSessions_ExcludesServicesConsoleCurrentAndOtherUsers()
    {
        var sessions = new List<UserSessionInfo>
        {
            new(0, "", "", "Services", "Disconnected", true, false),
            new(1, "admin", "PC", "Console", "Active", false, true),
            new(2, "admin", "PC", "RDP-Tcp#1", "Active", false, true),
            new(4, "ADMIN", "pc", "", "Disconnected", true, false),
            new(5, "otheruser", "PC", "RDP-Tcp#2", "Disconnected", true, false),
            new(6, "admin", "OTHERDOMAIN", "RDP-Tcp#3", "Disconnected", true, false),
            new(7, "admin", "PC", "RDP-Tcp", "Listen", false, false),
            new(3, "admin", "PC", "RDP-Tcp#4", "Active", false, true),
        };

        var filtered = ChildSessionEnvironmentService.FilterOtherUserSessions(
            sessions,
            currentSessionId: 2,
            activeConsoleSessionId: 1,
            currentUserName: "admin",
            currentDomainName: "PC");

        Assert.Equal(new uint[] { 3, 4 }, filtered.Select(s => s.SessionId).ToArray());
    }

    [Fact]
    public async Task Logoff_WaitsUntilWindowsConfirmsTheTargetIsGone()
    {
        var statuses = new Queue<bool?>([true, null, false]);
        var exited = await ChildSessionEnvironmentService.WaitForSessionExitAsync(9, id =>
        {
            Assert.Equal(9u, id);
            return statuses.Dequeue();
        }, TimeSpan.FromSeconds(5));

        Assert.True(exited);
        Assert.Empty(statuses);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public async Task Logoff_StuckSessionOrUnavailableServiceIsNotSuccess(bool? present)
    {
        Assert.False(await ChildSessionEnvironmentService.WaitForSessionExitAsync(
            9, _ => present, TimeSpan.Zero));
    }

    [Fact]
    public async Task OwnedChildSessionTracker_CleansOrphansAndPreservesActiveAndUnownedSessions()
    {
        var filePath = Path.Combine(_tempRoot, "owned-child-sessions.json");
        var bootTime = new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero);
        var tracker = new OwnedChildSessionTracker(filePath, () => bootTime);

        tracker.RecordSession(3);
        tracker.RecordSession(4);
        tracker.RecordSession(9); // already gone

        var loggedOff = new List<uint>();
        var currentOtherSessions = new List<UserSessionInfo>
        {
            new(3, "admin", "PC", "", "Disconnected", true, false),
            new(4, "admin", "PC", "RDP-Tcp#2", "Active", false, true),
            new(7, "admin", "PC", "RDP-Tcp#7", "Disconnected", true, false),
            new(8, "admin", "PC", "RDP-Tcp#8", "Active", false, true), // unowned external RDP
        };

        var cleaned = await tracker.CleanupOrphanedSessionsAsync(
            () => currentOtherSessions,
            id =>
            {
                loggedOff.Add(id);
                return Task.FromResult(true);
            },
            activeOwnedSessionId: 4);

        Assert.Equal(new uint[] { 3 }, cleaned);
        Assert.Equal(new uint[] { 3 }, loggedOff);
        Assert.True(File.Exists(filePath)); // #4 still tracked

        tracker.ClearSession(4);
        Assert.False(File.Exists(filePath));
    }

    [Fact]
    public async Task OwnedChildSessionTracker_DiscardsEntriesAfterSystemReboot()
    {
        var filePath = Path.Combine(_tempRoot, "owned-child-sessions.json");
        var boot1 = new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero);
        var boot2 = boot1.AddHours(2);

        var trackerBeforeReboot = new OwnedChildSessionTracker(filePath, () => boot1);
        trackerBeforeReboot.RecordSession(2);

        var trackerAfterReboot = new OwnedChildSessionTracker(filePath, () => boot2);
        var loggedOff = new List<uint>();
        var cleaned = await trackerAfterReboot.CleanupOrphanedSessionsAsync(
            () => new[] { new UserSessionInfo(2, "admin", "PC", "RDP-Tcp#1", "Disconnected", true, false) },
            id =>
            {
                loggedOff.Add(id);
                return Task.FromResult(true);
            });

        Assert.Empty(cleaned);
        Assert.Empty(loggedOff);
        Assert.False(File.Exists(filePath));
    }

    [Fact]
    public async Task OwnedChildSessionTracker_KeepsFailedLogoffForRetry()
    {
        var filePath = Path.Combine(_tempRoot, "owned-child-sessions.json");
        var bootTime = new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero);
        var tracker = new OwnedChildSessionTracker(filePath, () => bootTime);
        tracker.RecordSession(6);

        var other = new[] { new UserSessionInfo(6, "admin", "PC", "", "Disconnected", true, false) };
        var first = await tracker.CleanupOrphanedSessionsAsync(() => other, _ => Task.FromResult(false));
        Assert.Empty(first);
        Assert.True(File.Exists(filePath));

        var second = await tracker.CleanupOrphanedSessionsAsync(() => other, _ => Task.FromResult(true));
        Assert.Equal(new uint[] { 6 }, second);
        Assert.False(File.Exists(filePath));
    }

    [Fact]
    public async Task FailedLogin_RetainsOwnershipWhenWtsIsUnavailableAndCleansPendingChild()
    {
        var filePath = Path.Combine(_tempRoot, "owned-child-sessions.json");
        var tracker = new OwnedChildSessionTracker(filePath);
        tracker.RecordSession(9);

        await tracker.CleanupOrphanedSessionsAsync(() => null, _ => throw new InvalidOperationException());
        Assert.True(File.Exists(filePath));

        UserSessionInfo[] sessions =
        [
            new(8, "", "", "", "Connected", false, false),
            new(9, "", "", "", "Init", false, false),
        ];
        Assert.Empty(ChildSessionEnvironmentService.FilterOtherUserSessions(sessions, 1, 1, "admin", "PC"));
        var candidates = ChildSessionEnvironmentService.FilterOtherUserSessions(
            sessions, 1, 1, "admin", "PC", childSessionId: 9);
        Assert.Equal(9u, Assert.Single(candidates).SessionId);
        var cleaned = await tracker.CleanupOrphanedSessionsAsync(
            () => candidates, _ => Task.FromResult(true), childSessionId: 9);
        Assert.Equal(9u, Assert.Single(cleaned));
        Assert.False(File.Exists(filePath));
    }

    [Theory]
    [InlineData("admin", "Disconnected", false, false, true)]
    [InlineData("admin", "Disconnected", true, true, false)]
    [InlineData("admin", "Active", true, false, false)]
    [InlineData("", "Active", true, false, false)]
    [InlineData("other", "Disconnected", true, false, false)]
    [InlineData("", "Connected", false, false, false)]
    [InlineData("", "Connected", true, true, false)]
    [InlineData("", "Connected", true, false, true)]
    public async Task AutomaticCleanup_ProtectsLiveSessionsAndRequiresEvidenceOfOwnership(
        string user, string state, bool recorded, bool liveAgent, bool shouldClose)
    {
        var tracker = new OwnedChildSessionTracker(Path.Combine(_tempRoot, "owned-child-sessions.json"));
        if (recorded) tracker.RecordSession(9);
        var session = new UserSessionInfo(9, user, "PC", "", state, state == "Disconnected", state == "Active");
        var attempts = new List<uint>();
        await tracker.CleanupOrphanedSessionsAsync(
            () => ChildSessionEnvironmentService.FilterOtherUserSessions([session], 1, 1, "admin", "PC", 9),
            id =>
            {
                attempts.Add(id);
                return Task.FromResult(true);
            },
            activeOwnedSessionId: liveAgent ? 9u : null, childSessionId: 9);

        Assert.Equal(shouldClose ? new uint[] { 9 } : [], attempts);
    }

    [Fact]
    public async Task AutomaticCleanup_RechecksTheNextSessionAfterWaitingForLogoff()
    {
        var tracker = new OwnedChildSessionTracker(Path.Combine(_tempRoot, "owned-child-sessions.json"));
        tracker.RecordSession(8);
        tracker.RecordSession(9);
        var first = new UserSessionInfo(8, "admin", "PC", "", "Disconnected", true, false);
        var second = first with { SessionId = 9 };
        var cleaned = await tracker.CleanupOrphanedSessionsAsync(() => [first, second], id =>
        {
            Assert.Equal(8u, id);
            second = second with { State = "Active", IsActive = true, IsDisconnected = false };
            return Task.FromResult(true);
        });
        Assert.Equal(8u, Assert.Single(cleaned));
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }
}

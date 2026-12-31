using System.Text.Json;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherReleaseTests
{
    private static readonly Window Client = new(51, 65, 130, "AzurPromilia.exe");
    private static readonly StartupOrigin Origin = new(new(7, 34, 50, "launcher.exe"), 100);
    private const string Proof = "OK_MANAGER_RELEASE_IDLE_V1 17 1000 finished";

    [Fact]
    public void RequiresNewMatchingClientAndLiveLaunchChain()
    {
        Assert.True(IsNewClient("ok-ap", Origin, Client));
        Assert.False(IsNewClient("ok-ap", null, Client));
        Assert.False(IsNewClient("ok-ap", Origin, Client with { Created = 100 }));
        Assert.False(IsNewClient("ok-ap", Origin, Client with { Created = 99 }));
        Assert.False(IsNewClient("okww", Origin, Client));
        Assert.False(IsNewClient("ok-nte", Origin, Client with { Image = "HTGame.exe" }));
        var chain = new Dictionary<int, int> { [51] = 9, [9] = 7 };
        Assert.True(HasLaunchOrigin(Origin, Client, chain, id => id == 7 ? 50 : 105));
        Assert.False(HasLaunchOrigin(Origin, Client, chain, id => id == 7 ? 51 : 105));
        Assert.False(HasLaunchOrigin(Origin, Client, chain, id => id == 7 ? 50 : null));
        Assert.False(HasLaunchOrigin(Origin, Client, chain, id => id == 7 ? 50 : 99));
        Assert.False(HasLaunchOrigin(Origin, Client, chain, id => id == 7 ? 50 : 131));
        chain[9] = 51;
        Assert.False(HasLaunchOrigin(Origin, Client, chain, _ => 110));
    }

    [Fact]
    public void FreshProofRequiresForegroundAndUnchangedInput()
    {
        var proof = Assert.IsType<ReleaseProof>(ReleaseProof.Parse(Proof));
        Assert.True(proof.Matches(3500, 17, true));
        Assert.False(proof.Matches(3501, 17, true));
        Assert.False(proof.Matches(999, 17, true));
        Assert.False(proof.Matches(1100, 18, true));
        Assert.False(proof.Matches(1100, 17, false));
    }

    [Theory]
    [InlineData("OK_MANAGER_CLIENT_IDLE")]
    [InlineData("OK_MANAGER_RELEASE_IDLE_V1 17 1000 no-input")]
    [InlineData("OK_MANAGER_RELEASE_IDLE_V1 17 1000 finished ")]
    [InlineData("OK_MANAGER_RELEASE_IDLE_V1 17 0 finished")]
    [InlineData("OK_MANAGER_RELEASE_IDLE_V1 -1 1000 finished")]
    [InlineData("OK_MANAGER_RELEASE_IDLE_V1 4294967296 1000 finished")]
    [InlineData("OK_MANAGER_RELEASE_IDLE_V1 17 1000  finished")]
    [InlineData("log OK_MANAGER_RELEASE_IDLE_V1 17 1000 finished")]
    public void AmbiguousSignalsDoNotPermitFailureRelease(string line) => Assert.Null(ReleaseProof.Parse(line));

    [Fact]
    public void OnlyFinalStdoutOfAnOwnedAndDrainedHelperMayProveIdle()
    {
        var unowned = new CloseRequest(Client);
        unowned.ObserveOutput(Proof);
        Assert.False(unowned.TryAcceptFailureProof(2, true));
        var owned = new CloseRequest(Client, verifiedOrigin: true);
        owned.ObserveOutput(Proof);
        owned.ObserveOutput(null);
        owned.ObserveOutput(" ");
        Assert.False(owned.Idle);
        Assert.False(owned.TryAcceptFailureProof(2, false));
        foreach (var exit in new[] { -1, 0, 3 })
            Assert.False(owned.TryAcceptFailureProof(exit, true));
        Assert.True(owned.TryAcceptFailureProof(2, true));
        owned.ObserveOutput("other_client_selected");
        Assert.False(owned.TryAcceptFailureProof(2, true));
    }

    [Theory]
    [InlineData("okww", 1, true)]
    [InlineData("ok-spa", 2, true)]
    [InlineData("ok-ap", 2, true)]
    [InlineData("ok-nte", 2, false)]
    [InlineData("m7a", 1, false)]
    [InlineData("ok-ap", 3, false)]
    public async Task ReleasingDoesNotPromoteAFailedRun(string id, int code, bool allowed)
    {
        var start = DateTimeOffset.UnixEpoch.AddSeconds(30);
        var calls = 0;
        var result = new ScriptRunResult(id, code, false)
        {
            ReportId = Guid.NewGuid(), AssistantStartedAt = start, IdleAfterFailure = true,
            RequestClose = _ => { calls++; return Task.FromResult("closed"); }
        };
        var row = new RunHistoryItem
        {
            AttemptId = Guid.NewGuid(), ReportId = result.ReportId, ScriptId = id, ExitCode = code,
            StartedAt = start.AddSeconds(-10), AssistantStartedAt = start, EndedAt = start.AddSeconds(20),
            RunCount = 1, AccountKey = "test", Status = RunHistoryItemStatus.Failed, Completed = false
        };
        Assert.Null(await result.CloseClaimedClientAsync(row, new CancellationToken(true)));
        foreach (var invalid in new[]
        {
            result with { TimedOut = true }, result with { PreflightFailed = true },
            result with { WasCancelled = true }, result with { ReportId = Guid.NewGuid() },
            result with { AssistantStartedAt = null }, result with { AssistantStartedAt = start.AddTicks(1) },
            result with { IdleAfterFailure = false, ClientIdle = true },
            result with { ExitCode = code == 1 ? 2 : 1 }
        })
            Assert.Null(await invalid.CloseClaimedClientAsync(row, default));
        row.AccountKey = null;
        Assert.Null(await result.CloseClaimedClientAsync(row, default));
        row.AccountKey = "test";
        Assert.Equal(allowed ? "closed" : null, await result.CloseClaimedClientAsync(row, default));
        Assert.Equal(allowed ? 1 : 0, calls);
        Assert.Equal(RunHistoryItemStatus.Failed, row.Status);
        Assert.False(row.Completed);
        if (allowed)
        {
            var unavailable = result with { RequestClose = _ => throw new IOException() };
            Assert.Contains("继续队列", await unavailable.CloseClaimedClientAsync(row, default));
        }
    }

    [Fact]
    public async Task ExistingNteProfilesRemainOpenEvenOnSuccess()
    {
        var result = new ScriptRunResult("ok-nte", 0, false)
        {
            ReportId = Guid.NewGuid(), ClientIdle = true, RequestClose = _ => Task.FromResult("closed")
        };
        var row = new RunHistoryItem
        {
            ReportId = result.ReportId, ScriptId = result.ScriptId, Status = RunHistoryItemStatus.Succeeded
        };
        Assert.Null(await result.CloseClaimedClientAsync(row, default));
    }

    [Fact]
    public async Task WindowDisappearanceAloneDoesNotProveProcessExit()
    {
        var requests = 0;
        var ticks = 0;
        Task<string> Close(int exitTick) => CloseWindowAsync(Client, () => ticks == 0 ? Client : null,
            () => { requests++; return true; }, _ => { ticks++; return Task.CompletedTask; }, default,
            () => ticks == exitTick);
        Assert.Contains("继续队列", await Close(16));
        Assert.Equal(15, ticks);
        Assert.Equal(1, requests);
        ticks = 0;
        Assert.Contains("已关闭", await Close(3));
        Assert.Equal(3, ticks);
        Assert.Equal(2, requests);
    }

    [Fact]
    public void ChildSessionUsesOnlyAnExplicitNewFlag()
    {
        var message = new AgentMessage { Type = AgentMessageType.ScriptExited, ExitCode = 2, ClientIdle = true };
        AgentMessage RoundTrip() => JsonSerializer.Deserialize<AgentMessage>(
            JsonSerializer.Serialize(message, AgentMessage.JsonOptions), AgentMessage.JsonOptions)!;
        Assert.Null(RoundTrip().IdleAfterFailure);
        message.IdleAfterFailure = true;
        Assert.True(RoundTrip().IdleAfterFailure);
    }

    [Fact]
    public void OnlyLowSystemCommitProducesAnAdvisory()
    {
        Assert.Null(CommitWarning("unknown-script"));
        Assert.Null(CommitWarning(89, 100, 4096));
        Assert.Null(CommitWarning(99, 100, 0));
        Assert.Null(CommitWarning(0, 0, 4096));
        Assert.Contains("继续本项", CommitWarning(90, 100, 4096));
        Assert.Contains("剩余 0 MiB", CommitWarning(101, 100, 4096));
    }
}

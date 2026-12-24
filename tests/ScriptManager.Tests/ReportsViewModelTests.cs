using ScriptManager.App.ViewModels;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class ReportsViewModelTests
{
    private static RunHistoryItem Verified() => new()
    {
        AttemptId = Guid.NewGuid(), ReportId = Guid.NewGuid(), AccountKey = Guid.NewGuid().ToString("N"),
        ScriptId = "sample", TargetKey = "desktop:MainDesktop", GameDay = new DateOnly(2026, 4, 2),
        RunCount = 2, Status = RunHistoryItemStatus.Succeeded, Completed = true, ScreenshotMatched = true,
        ClaimReason = "verified", PostClaimFile = "claimed.jpg"
    };

    [Fact]
    public void HistoryKeepsTheRecordedVerdictAfterTheReportIsRemoved()
    {
        var item = Verified();
        item.ReportPath = Path.GetTempFileName();
        var vm = new RunHistoryItemViewModel(item);
        try
        {
            Assert.True(vm.HasReport);
            Assert.True(vm.IsSucceeded);
            Assert.True(vm.IsClaimed);
            Assert.Equal(Loc.Format("Reports_GameDayAttempt", "2026-04-02", 2), vm.AttemptText);
            Assert.DoesNotContain(item.AccountKey!, vm.AttemptText + vm.ClaimText);
        }
        finally { File.Delete(item.ReportPath); }

        Assert.False(vm.HasReport);
        Assert.Equal(Loc.Get("Reports_ClaimVerified"), vm.ClaimText);
        Assert.True(RunHistoryEvidence.IsClaimed(item));
    }

    [Theory]
    [InlineData(RunHistoryItemStatus.Succeeded)]
    [InlineData(RunHistoryItemStatus.Failed)]
    [InlineData(RunHistoryItemStatus.Cancelled)]
    public void OldAndPreflightRowsHaveNeitherAnAttemptNumberNorAConfirmedReward(RunHistoryItemStatus status)
    {
        var item = new RunHistoryItem { Status = status };
        var vm = new RunHistoryItemViewModel(item);
        Assert.Empty(vm.AttemptText);
        Assert.Equal(Loc.Get("Reports_ClaimUnchecked"), vm.ClaimText);
        Assert.False(vm.IsClaimed);
        Assert.False(vm.IsClaimUnverified);
    }

    [Theory]
    [InlineData("account-unknown", RunClaimStatus.AccountUnknown, "Reports_ClaimAccountUnknown")]
    [InlineData("daily-task-unverified", RunClaimStatus.OutsideDailyTask, "Reports_ClaimOutsideDailyTask")]
    [InlineData("report-missing", RunClaimStatus.Unverified, "Reports_ClaimUnverified")]
    [InlineData("post-claim-unverified", RunClaimStatus.Unverified, "Reports_ClaimUnverified")]
    [InlineData("new-reason", RunClaimStatus.Unverified, "Reports_ClaimUnverified")]
    public void ScriptSuccessAndAttemptCountDoNotConfirmAClaim(string reason, RunClaimStatus expected, string label)
    {
        var item = Verified();
        item.ClaimReason = reason;
        item.Completed = item.ScreenshotMatched = false;
        item.PostClaimFile = null;
        var vm = new RunHistoryItemViewModel(item);
        Assert.True(vm.IsSucceeded);
        Assert.NotEmpty(vm.AttemptText);
        Assert.False(vm.IsClaimed);
        Assert.Equal(expected, RunHistoryEvidence.GetClaimStatus(item));
        Assert.Equal(Loc.Get(label), vm.ClaimText);
    }

    [Fact]
    public void MatchedImageDoesNotHideATimeout()
    {
        var item = Verified();
        item.Status = RunHistoryItemStatus.Failed;
        item.Completed = false;
        item.ClaimReason = "process-not-verified";
        item.ErrorMessage = "Timed out";
        var vm = new RunHistoryItemViewModel(item);
        Assert.True(vm.IsFailed);
        Assert.True(vm.IsClaimUnverified);
        Assert.False(vm.IsClaimed);
        Assert.Equal(item.ErrorMessage, vm.ErrorMessage);
    }

    [Fact]
    public void InconsistentOrIncompleteHistoryNeverShowsVerified()
    {
        Action<RunHistoryItem>[] corrupt =
        [
            i => i.AccountKey = null, i => i.GameDay = null, i => i.AttemptId = Guid.Empty,
            i => i.ReportId = null, i => i.TargetKey = null, i => i.RunCount = 0,
            i => i.Completed = false, i => i.ScreenshotMatched = null, i => i.PostClaimFile = null,
            i => i.ExitCode = 1, i => i.Status = RunHistoryItemStatus.Cancelled,
            i => i.ErrorMessage = "Timed out", i => i.ClaimReason = "verification-error"
        ];
        foreach (var change in corrupt)
        {
            var item = Verified();
            change(item);
            Assert.False(new RunHistoryItemViewModel(item).IsClaimed);
            Assert.False(RunHistoryEvidence.IsClaimed(item));
        }
    }
}

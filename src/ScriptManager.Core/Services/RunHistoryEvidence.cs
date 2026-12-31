using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public enum RunClaimStatus
{
    Unchecked,
    OutsideDailyTask,
    AccountUnknown,
    Unverified,
    Verified
}

/// <summary>
/// Read the verifier's recorded verdict, without re-opening images or applying today's profile
/// to an old attempt. Never use this display snapshot to decide whether to skip another run.
/// </summary>
public static class RunHistoryEvidence
{
    public static bool IsClaimed(RunHistoryItem item) => GetClaimStatus(item) == RunClaimStatus.Verified;

    // A receipt at the end can count as a launch, but no claim can follow it.
    internal static bool HasConflictingReceipt(RunHistoryItem item) => item.AssistantStartedAt is { } at &&
        (item.StartedAt == default || at < item.StartedAt || at > item.EndedAt ||
         item.ClaimReason is DailyAttemptPolicy.DispatchNotRequested or DailyAttemptPolicy.DispatchUnverified);

    public static RunClaimStatus GetClaimStatus(RunHistoryItem item)
    {
        if (item.RunCount is not > 0) return RunClaimStatus.Unchecked;
        if (item.ClaimReason == "daily-task-unverified") return RunClaimStatus.OutsideDailyTask;
        if (item.ClaimReason == "account-unknown" || string.IsNullOrWhiteSpace(item.AccountKey))
            return RunClaimStatus.AccountUnknown;

        // Legacy rows can predate launch receipts. Check recorded bounds without re-opening reports.
        if (item.AssistantStartedAt is { } dispatched &&
            (dispatched >= item.EndedAt ||
             DailyAttemptPolicy.ReadScope(item, item.EndedAt) is not { } scope ||
             DailyResetSchedule.GetLogicalDate(item.EndedAt, scope.ResetHour) != scope.GameDay))
            return RunClaimStatus.Unverified;
        return item.ClaimReason == "verified" && item.Completed == true && item.ScreenshotMatched == true &&
               item.Status == RunHistoryItemStatus.Succeeded && item.ExitCode == 0 && string.IsNullOrEmpty(item.ErrorMessage) &&
               item.GameDay.HasValue && !string.IsNullOrWhiteSpace(item.TargetKey) &&
               item.AttemptId is { } attempt && attempt != Guid.Empty &&
               item.ReportId is { } report && report != Guid.Empty && !string.IsNullOrWhiteSpace(item.PostClaimFile)
            ? RunClaimStatus.Verified
            : RunClaimStatus.Unverified;
    }
}

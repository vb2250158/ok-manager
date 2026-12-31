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
    // One project can report several accounts or targets. Names and row counts do not identify projects.
    public static bool HasMultipleProjects(RunHistoryEntry entry) =>
        entry.Items.Select(item => item.ScriptId?.Trim()).Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();

    public static bool IsClaimed(RunHistoryItem item) => GetClaimStatus(item) == RunClaimStatus.Verified;

    // A receipt at the end can count as a launch, but no claim can follow it.
    internal static bool HasConflictingReceipt(RunHistoryItem item) => item.AssistantStartedAt is { } at &&
        (item.StartedAt == default || at < item.StartedAt || at > item.EndedAt ||
         item.ClaimReason is DailyAttemptPolicy.DispatchNotRequested or DailyAttemptPolicy.DispatchUnverified
             or DailyAttemptPolicy.DesktopStartNotAttempted);

    internal static bool IsDesktopPreflight(RunHistoryItem item) =>
        FailedWithoutReceipt(item) && item.TargetKey == QueueAttempt.KeyFor(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop)) &&
        // An official-launcher error may already have a diagnostic report, even though the helper never ran.
        (item is { ReportId: null, ReportPath: null, IssueCount: 0 } ||
         item.ReportId is { } report && report != Guid.Empty && item.IssueCount >= 0 &&
         item.ReportPath is { } path && Path.IsPathFullyQualified(path) && Path.GetFileName(path) == "report.html" &&
         Path.GetFileName(Path.GetDirectoryName(path)) is { } folder && RunMonitor.ReportFolderStart(folder) != null &&
         folder.StartsWith($"{item.ScriptId}~{report:N}-", StringComparison.OrdinalIgnoreCase) &&
         RunMonitor.ReportScriptId(folder) == item.ScriptId);

    private static bool FailedWithoutReceipt(RunHistoryItem item) => item is
    {
        Status: RunHistoryItemStatus.Failed, ExitCode: -1, AttemptId: { } id, AttemptStartedAt: { } start,
        ExpectedTargetCount: > 0, AssistantStartedAt: null, RunCount: null, GameDay: null, ResetHour: null,
        AccountKey: null, Completed: null, ScreenshotMatched: null, PostClaimFile: null
    } && id != Guid.Empty && start != default && start <= item.StartedAt && item.StartedAt <= item.EndedAt &&
         !string.IsNullOrWhiteSpace(item.ScriptId) && !string.IsNullOrWhiteSpace(item.TargetKey);

    public static bool HasDispatchNotice(RunHistoryItem item) =>
        item.ClaimReason is DailyAttemptPolicy.DesktopStartNotAttempted or DailyAttemptPolicy.DispatchUnverified;

    // One attempt can have several targets. A second row for the same target,
    // even in another checkpoint, makes a negative conclusion unsafe.
    public static IReadOnlySet<RunHistoryItem> ConfirmedNonStarts(IEnumerable<RunHistoryItem> items, DateTimeOffset now) =>
        ConfirmedNonStarts(items, now, out _);

    internal static IReadOnlySet<RunHistoryItem> ConfirmedNonStarts(IEnumerable<RunHistoryItem> items,
        DateTimeOffset now, out HashSet<Guid?> repeated)
    {
        var rows = items.ToList();
        repeated = rows.Where(r => r.ReportId != null).GroupBy(r => r.ReportId)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var result = new HashSet<RunHistoryItem>();
        foreach (var attempt in rows.Where(r => r.AttemptId != null)
                     .GroupBy(r => (r.AttemptId, r.ScriptId?.Trim().ToUpperInvariant())))
        {
            if (attempt.Any(r => string.IsNullOrWhiteSpace(r.TargetKey))) continue;
            var targets = attempt.ToLookup(r => r.TargetKey!.Trim(), StringComparer.OrdinalIgnoreCase);
            foreach (var group in targets.Where(g => g.Count() == 1))
            {
                var item = group.First();
                if (item.EndedAt > now || item.ExpectedTargetCount < targets.Count || repeated.Contains(item.ReportId)) continue;
                var confirmed = item.ClaimReason switch
                {
                    DailyAttemptPolicy.DesktopStartNotAttempted => IsDesktopPreflight(item),
                    DailyAttemptPolicy.DispatchNotRequested => FailedWithoutReceipt(item) &&
                        item is { IssueCount: 0, ReportId: null, ReportPath: null },
                    _ => false
                };
                if (confirmed) result.Add(item);
            }
        }
        return result;
    }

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

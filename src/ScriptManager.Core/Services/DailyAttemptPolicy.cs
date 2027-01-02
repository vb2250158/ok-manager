using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>Filters for one explicit queue run, independent of scheduler success and process exit.</summary>
public static class DailyAttemptPolicy
{
    internal const string DispatchNotRequested = "dispatch-not-requested";
    internal const string DispatchUnverified = "dispatch-unverified";
    internal const string DesktopStartNotAttempted = "desktop-start-not-attempted";

    public static DailyAttemptScope Resolve(AppPaths paths, string scriptId, string? taskName, string targetKey,
        string? march7thAccountKey, int defaultResetHour, DateTimeOffset now) =>
        ResolveAtHour(paths, scriptId, taskName, targetKey, march7thAccountKey,
            DailyClaimVerifier.ResolveResetHour(paths, scriptId, defaultResetHour), now);

    public static DailyAttemptScope Resolve(AppPaths paths, string scriptId, string? taskName, string targetKey,
        string? march7thAccountKey, AppState state, DateTimeOffset now) =>
        ResolveAtHour(paths, scriptId, taskName, targetKey, march7thAccountKey,
            DailyClaimVerifier.ResolveResetHour(paths, scriptId, state), now);

    private static DailyAttemptScope ResolveAtHour(AppPaths paths, string scriptId, string? taskName, string targetKey,
        string? march7thAccountKey, int hour, DateTimeOffset now)
    {
        var account = DailyClaimVerifier.ResolveAccountKey(paths, scriptId, targetKey, march7thAccountKey);
        return new(scriptId, taskName, targetKey, account, DailyResetSchedule.GetLogicalDate(now, hour), hour);
    }

    // RunCount is a snapshot, not an accumulator. Recompute from unique dispatches even when
    // the pending queue and the latest saved history temporarily contain the same item.
    public static int Count(DailyAttemptScope scope, IEnumerable<RunHistoryItem> items,
        IEnumerable<ClearedAttempt>? cleared, DateTimeOffset now) =>
        items.Where(item => ReadScope(item, now) == scope)
            .Select(item => item.AttemptId!.Value)
            .Concat((cleared ?? []).Where(c => c?.Scope == scope && c.AttemptId != Guid.Empty).Select(c => c.AttemptId))
            .Distinct().Count();

    public static bool ShouldSkip(QueueRunOptions? options, DailyAttemptScope scope,
        IEnumerable<RunHistoryItem> history, IEnumerable<ClearedAttempt>? cleared, DateTimeOffset now,
        Func<RunHistoryItem, DailyClaimResult> verify)
    {
        if (options is not { Filtered: true } || string.IsNullOrWhiteSpace(scope.AccountKey) ||
            scope.GameDay != DailyResetSchedule.GetLogicalDate(now, scope.ResetHour)) return false;
        if (options.SkipIfRan is > 0 && Count(scope, history, cleared, now) >= options.SkipIfRan) return true;
        if (!options.SkipIfDone) return false;

        foreach (var item in history)
        {
            if (ReadScope(item, now) != scope || item.ReportId is not { } reportId || reportId == Guid.Empty ||
                string.IsNullOrWhiteSpace(item.ReportPath) || item.Status != RunHistoryItemStatus.Succeeded ||
                item.ExitCode != 0 || DailyResetSchedule.GetLogicalDate(item.EndedAt, scope.ResetHour) != scope.GameDay)
                continue;
            // Never trust a cached completion flag after report cleanup, a profile change or a broken replay.
            var claim = VerifySafely(item, verify);
            if (claim.Completed && claim.ScreenshotMatched && !string.IsNullOrWhiteSpace(claim.PostClaimFile))
                return true;
        }
        return false;
    }

    // A later target can take the queue across reset while its evidence is being checked.
    // Keep skips provisional until every decision is in. Never re-read a replay to finalize a skip.
    public static async Task<(List<ExecutionTarget> Remaining, List<ExecutionTarget> Skipped)> FilterTargetsAsync(
        IReadOnlyList<ExecutionTarget> targets,
        Func<ExecutionTarget, DateTimeOffset, DailyAttemptScope> resolve,
        Func<DailyAttemptScope, DateTimeOffset, Task<bool>> shouldSkip, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        var matches = new DailyAttemptScope?[targets.Count];
        for (var i = 0; i < targets.Count; i++)
        {
            var now = clock.GetLocalNow();
            var scope = resolve(targets[i], now);
            if (await shouldSkip(scope, now)) matches[i] = scope;
        }

        var remaining = new List<ExecutionTarget>();
        var skipped = new List<ExecutionTarget>();
        var finalTime = clock.GetLocalNow();
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (matches[i] is { } match && resolve(target, finalTime) == match)
                skipped.Add(target);
            else
                remaining.Add(target);
        }
        return (remaining, skipped);
    }

    /// <summary>The official launcher may spend minutes updating across the game reset.
    /// Keep the original row time for report identity and date the attempt by the process receipt.</summary>
    public static DailyAttemptScope? RecordReceipt(RunHistoryItem item, DailyAttemptScope? requested,
        ScriptRunResult result, IEnumerable<RunHistoryItem> history, IEnumerable<ClearedAttempt>? cleared)
    {
        // Keep launcher observations on this target even if no helper receipt follows.
        // They confer no attempt credit, ownership of a client or permission to retry.
        if (result.HoyoLaunch != null && requested is { ScriptId: "zzz-od" or "m7a" } &&
            item.AttemptId is { } attempt && attempt != Guid.Empty &&
            item.ScriptId == result.ScriptId && item.ScriptId == requested.ScriptId &&
            item.TaskName == requested.TaskName && item.TargetKey == requested.TargetKey &&
            item.TargetKey == QueueAttempt.KeyFor(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop)))
            item.HoyoLaunch = result.HoyoLaunch;

        // Only OnDispatch supplies a scope. Losing the child connection after sending
        // a request can also set PreflightFailed, so that flag alone cannot prove non-dispatch.
        if (requested is null)
        {
            if (item.Status == RunHistoryItemStatus.Failed && item.AttemptId != null &&
                item.ScriptId == result.ScriptId && !result.WasCancelled && !result.PreflightFailed &&
                result.AssistantStartedAt is null)
                item.ClaimReason ??= DispatchNotRequested;
            return null;
        }
        var matches = item.ScriptId == result.ScriptId && item.ScriptId == requested.ScriptId &&
            item.TaskName == requested.TaskName && item.TargetKey == requested.TargetKey;
        if (!matches || result.PreflightFailed || result.AssistantStartedAt is not { } started ||
            started < item.StartedAt || started > item.EndedAt)
        {
            item.ClaimReason = matches && result.StoppedBeforeDesktopStart &&
                item.ReportId == result.ReportId && item.ReportPath == result.ReportPath &&
                item.IssueCount == result.IssueCount && RunHistoryEvidence.IsDesktopPreflight(item)
                ? DesktopStartNotAttempted : DispatchUnverified;
            return null;
        }
        item.AssistantStartedAt = started;
        var scope = requested with { GameDay = DailyResetSchedule.GetLogicalDate(started, requested.ResetHour) };
        RecordDispatch(item, scope, history, cleared);
        return scope;
    }

    public static void RecordDispatch(RunHistoryItem item, DailyAttemptScope scope,
        IEnumerable<RunHistoryItem> history, IEnumerable<ClearedAttempt>? cleared)
    {
        item.AccountKey = scope.AccountKey;
        item.GameDay = scope.GameDay;
        item.ResetHour = scope.ResetHour;
        item.RunCount = 1;
        item.RunCount = Count(scope, history.Append(item), cleared, item.EndedAt);
    }

    public static DailyClaimResult VerifySafely(RunHistoryItem item, Func<RunHistoryItem, DailyClaimResult> verify)
    {
        if (string.IsNullOrWhiteSpace(item.AccountKey)) return new(false, false, "account-unknown");
        try { return verify(item); }
        catch (Exception) { return new(false, false, "verification-error"); }
    }

    internal static List<ClearedAttempt> PreserveCounts(IEnumerable<RunHistoryEntry> entries,
        IEnumerable<ClearedAttempt>? previous, DateTimeOffset now)
    {
        var attempts = new HashSet<ClearedAttempt>(previous ?? []);
        foreach (var item in entries.SelectMany(entry => entry.Items))
            if (ReadScope(item, now) is { } scope)
                attempts.Add(new(item.AttemptId!.Value, scope));
        return attempts.Where(a => a?.Scope is { } s &&
            DailyResetSchedule.GetLogicalDate(now, s.ResetHour) == s.GameDay).ToList();
    }

    internal static DailyAttemptScope? ReadScope(RunHistoryItem item, DateTimeOffset now)
    {
        var started = item.AssistantStartedAt ?? item.StartedAt; // Legacy records predate the helper receipt.
        if (item.ClaimReason == DesktopStartNotAttempted) return null;
        if (item.RunCount is not > 0 || item.AttemptId is not { } id || id == Guid.Empty ||
            string.IsNullOrWhiteSpace(item.TargetKey) || item.StartedAt == default ||
            started < item.StartedAt || started > item.EndedAt || item.EndedAt > now ||
            item.ResetHour is not (>= 0 and <= 23) || item.GameDay is not { } day ||
            day != DailyResetSchedule.GetLogicalDate(started, item.ResetHour.Value)) return null;
        return new(item.ScriptId, item.TaskName, item.TargetKey, item.AccountKey, day, item.ResetHour.Value);
    }
}

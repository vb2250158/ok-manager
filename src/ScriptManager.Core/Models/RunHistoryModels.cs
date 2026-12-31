using System.Text.Json.Serialization;

namespace ScriptManager.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RunHistoryOutcome
{
    Succeeded,
    PartialFailed,
    Failed,
    Cancelled
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RunHistoryItemStatus
{
    Succeeded,
    Failed,
    Cancelled
}

// Optional local evidence. Missing fields must never authorize a retry.
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HoyoAction { Unknown, NotAttempted, Attempted, Submitted }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HoyoClient { Unknown, NotSeen, ProcessSeen, WindowSeen, Confirmed, NewWindowConfirmed }

public sealed record HoyoLaunchReceipt(HoyoAction Launcher, HoyoAction Selection, HoyoAction Update,
    HoyoAction Start, HoyoClient Client);

/// <summary>A dispatch is counted only once within this exact target and game day.</summary>
public sealed record DailyAttemptScope(
    string ScriptId, string? TaskName, string TargetKey, string? AccountKey, DateOnly GameDay, int ResetHour);

/// <summary>Minimal count metadata preserved when the user cleans reports. No claim or file references.</summary>
public sealed record ClearedAttempt(Guid AttemptId, DailyAttemptScope Scope);

/// <summary>
/// Persisted record of a single app (or target) execution within a queue run or standalone run.
/// </summary>
public sealed class RunHistoryItem
{
    public string ScriptId { get; set; } = string.Empty;
    public string ScriptName { get; set; } = string.Empty;
    // Older histories have no attempt metadata. A queue entry can contain several
    // attempts of one project, and each attempt produces one row per target.
    public Guid? AttemptId { get; set; }
    public DateTimeOffset? AttemptStartedAt { get; set; }
    public int? ExpectedTargetCount { get; set; }
    public string? TargetKey { get; set; }
    public string TargetName { get; set; } = string.Empty;
    public string? TaskName { get; set; }
    public string? March7thAccountKey { get; set; }
    // AccountKey is a private, opaque target binding, never proof of a claim.
    public string? AccountKey { get; set; }
    public Guid? ReportId { get; set; }
    public DateOnly? GameDay { get; set; }
    public int? ResetHour { get; set; }
    // Null for UI opens, preflight failures and legacy rows. Claim flags are
    // observations at write time; --skip-if-done rechecks the report on disk.
    public int? RunCount { get; set; }
    public bool? Completed { get; set; }
    public bool? ScreenshotMatched { get; set; }
    public string? ClaimReason { get; set; }
    public string? PostClaimFile { get; set; }
    // StartedAt includes launcher checks and updates. Only this receipt dates actual helper execution.
    public DateTimeOffset? AssistantStartedAt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HoyoLaunchReceipt? HoyoLaunch { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    public RunHistoryItemStatus Status { get; set; }
    public int ExitCode { get; set; }
    public int IssueCount { get; set; }
    public string? ErrorMessage { get; set; }
    public string? ReportPath { get; set; }

    internal RunHistoryItem Snapshot() => (RunHistoryItem)MemberwiseClone();
}

/// <summary>
/// Persisted record of one top-level run (either a full queue run or a single-project run).
/// Retained for 7 days alongside the HTML run reports.
/// </summary>
public sealed class RunHistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public bool IsQueueRun { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsIncomplete { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    public RunHistoryOutcome Outcome { get; set; }
    public string Summary { get; set; } = string.Empty;
    public List<RunHistoryItem> Items { get; set; } = new();

    internal RunHistoryEntry Snapshot()
    {
        var copy = (RunHistoryEntry)MemberwiseClone();
        copy.Items = Items.ConvertAll(item => item.Snapshot());
        return copy;
    }
}

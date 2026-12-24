namespace ScriptManager.Core.Services;

/// <summary>Only verified local runs can produce a positive claim. Never use a cached result to skip.</summary>
public sealed record DailyClaimResult(bool Completed, bool ScreenshotMatched, string Reason, string? PostClaimFile = null);

/// <summary>One frame observed offline. Deliberately cannot be used as a run result.</summary>
public sealed record DailyFrameObservation(bool PanelMatched, bool IdentityMatched, bool ClaimedMatched, bool PendingMatched,
    bool IsReferenceFrame = false);

internal sealed record ClaimRegion(string File, int X, int Y, int Width, int Height);

internal sealed record ClaimBinding(string TargetKey, bool Enabled, string AccountKey, ClaimRegion[]? Identity);

internal sealed record DailyClaimProfile(
    string ScriptId,
    int? ResetHour,
    ClaimBinding[]? Bindings,
    string[]? DailyTasks,
    ClaimRegion[]? Panel,
    ClaimRegion[]? Claimed,
    ClaimRegion[]? Pending);

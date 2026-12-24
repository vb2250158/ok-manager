using System.Text.Json.Serialization;

namespace ScriptManager.Core.Services;

/// <summary>Only verified local runs can produce a positive claim. Never use a cached result to skip.</summary>
public sealed record DailyClaimResult(bool Completed, bool ScreenshotMatched, string Reason, string? PostClaimFile = null);

/// <summary>One frame observed offline. Deliberately cannot be used as a run result.</summary>
public sealed record DailyFrameObservation(bool PanelMatched, bool IdentityMatched, bool ClaimedMatched, bool PendingMatched,
    bool IsReferenceFrame = false);

internal sealed record ClaimRegion(string File, int X, int Y, int Width, int Height);

// Coordinates always come from Identity. In particular a variant cannot nominate an easier region.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ClaimIdentityVariant(string AccountKey, string File, string Sha256, string BaseSha256);

internal sealed record ClaimBinding(string TargetKey, bool Enabled, string AccountKey, ClaimRegion[]? Identity,
    ClaimIdentityVariant[]? IdentityVariants = null);

internal sealed record DailyClaimProfile(
    string ScriptId,
    int? ResetHour,
    ClaimBinding[]? Bindings,
    string[]? DailyTasks,
    ClaimRegion[]? Panel,
    ClaimRegion[]? Claimed,
    ClaimRegion[]? Pending);

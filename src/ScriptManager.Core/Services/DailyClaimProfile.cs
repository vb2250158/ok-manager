using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScriptManager.Core.Services;

/// <summary>Only verified local runs can produce a positive claim. Never use a cached result to skip.</summary>
public sealed record DailyClaimResult(bool Completed, bool ScreenshotMatched, string Reason, string? PostClaimFile = null);

/// <summary>One frame observed offline. Deliberately cannot be used as a run result.</summary>
public sealed record DailyFrameObservation(bool PanelMatched, bool IdentityMatched, bool ClaimedMatched, bool PendingMatched,
    bool IsReferenceFrame = false);

internal sealed record ClaimRegion(string File, int X, int Y, int Width, int Height);

// Additional target coordinates reuse the original pixels and sizes in profile order.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ClaimPosition([property: JsonRequired] int X, [property: JsonRequired] int Y);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RewardLayout(ClaimPosition[] Claimed, ClaimPosition[] Pending);

// All variants inherit the complete set of coordinates from their primary reference.
internal interface IClaimVariant
{
    string File { get; }
    string Sha256 { get; }
    string BaseSha256 { get; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ClaimIdentityVariant(string AccountKey, string File, string Sha256, string BaseSha256) : IClaimVariant;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ClaimPanelVariant(string File, string Sha256, string BaseSha256) : IClaimVariant;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ClaimRewardVariant(string File, string Sha256, string BaseSha256) : IClaimVariant;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RewardGroup(ClaimRegion[] Base)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClaimRewardVariant[]? Variants
    {
        get;
        init => field = value is { Length: > 0 } ? value : throw new JsonException();
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RewardLayout[]? Layouts
    {
        get;
        init => field = value is { Length: > 0 } ? value : throw new JsonException();
    }
}

// Keep the legacy array on disk. An app without layout support must reject the object,
// not silently accept the base group while ignoring additional pending positions.
internal sealed class RewardGroupConverter : JsonConverter<RewardGroup>
{
    public override RewardGroup Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.StartArray)
            return new(JsonSerializer.Deserialize<ClaimRegion[]>(ref reader, options)!);
        var group = JsonSerializer.Deserialize<RewardGroup>(ref reader, options);
        if (group?.Base is not { Length: > 0 } || group.Variants is null && group.Layouts is null)
            throw new JsonException();
        return group;
    }

    public override void Write(Utf8JsonWriter writer, RewardGroup group, JsonSerializerOptions options)
    {
        if (group.Variants is null && group.Layouts is null) JsonSerializer.Serialize(writer, group.Base, options);
        else JsonSerializer.Serialize(writer, group, options);
    }
}

internal sealed record ClaimBinding(string TargetKey, bool Enabled, string AccountKey, ClaimRegion[]? Identity,
    ClaimIdentityVariant[]? IdentityVariants = null);

internal sealed record DailyClaimProfile(
    string ScriptId,
    int? ResetHour,
    ClaimBinding[]? Bindings,
    string[]? DailyTasks,
    ClaimRegion[]? Panel,
    [property: JsonPropertyName("Claimed"), JsonConverter(typeof(RewardGroupConverter))] RewardGroup? Rewards,
    ClaimRegion[]? Pending)
{
    [JsonIgnore] public ClaimRegion[]? Claimed => Rewards?.Base;

    // Omission selects the original single panel. Malformed opt-ins must never silently disable checks.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ClaimPanelVariant[]? PanelVariants
    {
        get;
        init => field = value is { Length: > 0 } ? value : throw new JsonException();
    }

}

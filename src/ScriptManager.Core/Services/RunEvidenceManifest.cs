namespace ScriptManager.Core.Services;

/// <summary>One output directory, not a queue attempt or an account claim. Times retain the capture offset.</summary>
public sealed record RunEvidenceManifest
{
    public required int SchemaVersion { get; init; }
    public required Guid ReportId { get; init; }
    public required DateTimeOffset GeneratedAt { get; init; }
    public required string Name { get; init; }
    public required string ScriptId { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required DateTimeOffset EndedAt { get; init; }
    public required int ExitCode { get; init; }
    public required bool WasCancelled { get; init; }
    public required bool TimedOut { get; init; }
    public required bool ProcessSucceeded { get; init; }
    public required string ClaimStatus { get; init; }
    public required bool ReplayAvailable { get; init; }
    public required bool HasGaps { get; init; }
    public required int MissingFileCount { get; init; }
    public required int FrameCount { get; init; }
    public required IReadOnlyList<RunEvidenceTick> Frames { get; init; }
    public int CaptureCount { get; init; }
    public int OmittedFrameCount { get; init; }
}

/// <summary>File names are direct children of frames/. Each digest covers the original saved JPEG.</summary>
public sealed record RunEvidenceTick
{
    public required int Sequence { get; init; }
    public required DateTimeOffset Time { get; init; }
    public string? GameFile { get; init; }
    public string? GameSha256 { get; init; }
    public string? AppFile { get; init; }
    public string? AppSha256 { get; init; }
}

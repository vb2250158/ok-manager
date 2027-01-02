using System.Drawing;
using System.Security.Cryptography;
using System.Text.Json;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Re-check the native report on demand. Bindings, full-screen reference images and region
/// definitions live on the execution PC, outside logs/reports and the distributed script catalog.
/// </summary>
public static class DailyClaimVerifier
{
    private static string ProfileRoot(AppPaths paths) => Path.Combine(paths.BaseDirectory, "custom", "claim-profiles");

    private static DailyClaimProfile? Load(AppPaths paths, string id, DateTimeOffset? before = null)
    {
        if (string.IsNullOrWhiteSpace(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        try
        {
            var file = new FileInfo(Path.Combine(ProfileRoot(paths), id + ".json"));
            if (!file.Exists || file.Length > 256 * 1024 ||
                (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                file.CreationTimeUtc >= before || file.LastWriteTimeUtc >= before) return null;
            using var stream = file.OpenRead();
            var profile = JsonSerializer.Deserialize<DailyClaimProfile>(stream);
            return profile?.ScriptId == id && profile.ResetHour is null or >= 0 and <= 23 ? profile : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return null;
        }
    }

    public static int? ProfileResetHour(AppPaths paths, string scriptId) => Load(paths, scriptId)?.ResetHour;

    public static int ResolveResetHour(AppPaths paths, string scriptId, int fallbackHour) =>
        ProfileResetHour(paths, scriptId) ?? DailyResetSchedule.NormalizeResetHour(fallbackHour);

    // Preserve existing installations without copying a private profile into the project settings.
    public static int ResolveResetHour(AppPaths paths, string scriptId, AppState state) =>
        state.Scripts.GetValueOrDefault(scriptId)?.DailyResetHour ?? ResolveResetHour(paths, scriptId, state.DailyResetHour);

    public static string? ResolveAccountKey(AppPaths paths, string scriptId, string targetKey, string? march7thAccountKey)
    {
        var profile = Load(paths, scriptId);
        if (profile is null && scriptId == March7thQueueArguments.ScriptId && IsMarchAccount(march7thAccountKey))
            return march7thAccountKey; // Native per-account attempt counting only. Verify still requires a profile.
        return Binding(profile, targetKey, march7thAccountKey)?.AccountKey;
    }

    /// <summary>Only a configured daily task with a single enabled main-desktop binding is eligible.</summary>
    public static string? ResolveDailyDesktopAccount(AppPaths paths, string scriptId, string task, string? marchAccount)
    {
        if (scriptId == March7thQueueArguments.ScriptId && marchAccount != March7thQueueArguments.Current)
            return null;
        var profile = Load(paths, scriptId);
        if (profile?.DailyTasks?.Contains(task, StringComparer.Ordinal) != true) return null;
        var target = QueueAttempt.KeyFor(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop));
        return Binding(profile, target, marchAccount)?.AccountKey;
    }

    private static bool IsMarchAccount(string? key) => key is { Length: 16 } && key.All(char.IsAsciiHexDigitUpper);

    private static ClaimBinding? Binding(DailyClaimProfile? profile, string target, string? nativeKey)
    {
        if (profile?.Bindings is null || string.IsNullOrWhiteSpace(target)) return null;
        bool march = profile.ScriptId == March7thQueueArguments.ScriptId;
        if (march && nativeKey != March7thQueueArguments.Current && !IsMarchAccount(nativeKey))
            return null; // Automatic rotation / all accounts has no single target identity.
        var matches = profile.Bindings.Where(b => b is not null && b.TargetKey == target &&
            (!march || nativeKey == March7thQueueArguments.Current || b.AccountKey == nativeKey)).ToArray();
        if (matches.Count(b => b.Enabled) != 1) return null;
        var binding = matches.Single(b => b.Enabled);
        if (string.IsNullOrEmpty(binding.AccountKey) ||
            matches.Count(b => b.AccountKey == binding.AccountKey) != 1) return null;
        if (march && nativeKey != March7thQueueArguments.Current) return binding;
        return Guid.TryParseExact(binding.AccountKey, "N", out var alias) && alias != Guid.Empty ? binding : null;
    }

    private static DailyClaimTemplates? LoadFrameTemplates(AppPaths paths, string scriptId, string targetKey,
        string? march7thAccountKey, string? accountKey)
    {
        var profile = Load(paths, scriptId);
        bool unbound = targetKey == "-" && march7thAccountKey is null;
        var binding = unbound ? null : Binding(profile, targetKey, march7thAccountKey);
        if (profile is null || !unbound && binding is null ||
            accountKey is not null && binding?.AccountKey != accountKey) return null;
        return DailyClaimTemplates.Load(ProfileRoot(paths), profile, binding, null);
    }

    /// <summary>One bound set of templates for offline inspection, with no access to run history.</summary>
    public sealed class ReplayProfile
    {
        private readonly DailyClaimTemplates _templates;
        internal ReplayProfile(DailyClaimTemplates templates) => _templates = templates;
        public Size FrameSize => _templates.FrameSize;
        public bool IsReferenceFrame(string sha256) => _templates.SourceHashes.Contains(sha256.ToLowerInvariant());
        public DailyFrameObservation Observe(Bitmap frame) => _templates.Observe(frame);
    }

    public static ReplayProfile? OpenReplayProfile(AppPaths paths, string scriptId, string targetKey,
        string? march7thAccountKey, string accountKey)
    {
        if (string.IsNullOrEmpty(accountKey) || targetKey == "-") return null;
        var templates = LoadFrameTemplates(paths, scriptId, targetKey, march7thAccountKey, accountKey);
        return templates is null ? null : new ReplayProfile(templates);
    }

    /// <summary>Pure template inspection for local replay QA. Never writes history or declares a reward.</summary>
    public static DailyFrameObservation? InspectFrame(AppPaths paths, string scriptId, string targetKey,
        string? march7thAccountKey, string frameFile)
    {
        try
        {
            var templates = LoadFrameTemplates(paths, scriptId, targetKey, march7thAccountKey, null);
            if (templates is null) return null;
            using var stream = File.OpenRead(frameFile);
            if (stream.Length is 0 or > 32 * 1024 * 1024) return null;
            bool reference = templates.SourceHashes.Contains(Convert.ToHexStringLower(SHA256.HashData(stream)));
            stream.Position = 0;
            using var frame = new Bitmap(stream);
            return templates.Observe(frame) with { IsReferenceFrame = reference };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            return null;
        }
    }

    public static DailyClaimResult Verify(RunHistoryItem item, string? accountKey, DateOnly gameDay,
        int resetHour, AppPaths paths, int? projectResetHour = null)
    {
        try
        {
            if (string.IsNullOrEmpty(accountKey) || accountKey != item.AccountKey ||
                string.IsNullOrEmpty(item.TargetKey)) return Unknown("account-unknown");
            // The official launcher can spend a reset boundary downloading updates. Its screenshots
            // remain part of the timeline, but the helper's actual dispatch determines the game day.
            var dispatched = item.AssistantStartedAt ?? item.StartedAt;
            if (item.AttemptId is not { } attempt || attempt == Guid.Empty ||
                item.ReportId is not { } reportId || reportId == Guid.Empty || item.RunCount is not > 0 ||
                item.StartedAt == default || dispatched < item.StartedAt || item.EndedAt <= dispatched ||
                item.GameDay != gameDay || item.ResetHour != resetHour || resetHour is < 0 or > 23 ||
                DailyResetSchedule.GetLogicalDate(dispatched, resetHour) != gameDay ||
                DailyResetSchedule.GetLogicalDate(item.EndedAt, resetHour) != gameDay)
                return Unknown("attempt-scope");

            var profile = Load(paths, item.ScriptId, item.StartedAt);
            var binding = Binding(profile, item.TargetKey, item.March7thAccountKey);
            if (profile is null || binding?.AccountKey != accountKey ||
                (projectResetHour ?? profile.ResetHour ?? resetHour) != resetHour)
                return Unknown("profile-changed");
            if (profile.DailyTasks is null || !profile.DailyTasks.Contains(item.TaskName ?? "", StringComparer.Ordinal))
                return Unknown("daily-task-unverified");

            var templates = DailyClaimTemplates.Load(ProfileRoot(paths), profile, binding, item.StartedAt);
            if (templates is null) return Unknown("templates-missing");

            var directory = ReadDirectory(paths, item.ReportPath, item.ScriptId, reportId);
            if (directory is null) return Unknown("report-missing");
            var evidence = JsonSerializer.Deserialize<RunEvidenceManifest>(File.ReadAllBytes(Path.Combine(directory, "evidence.json")));
            if (evidence is not { SchemaVersion: 2, Frames: not null } || evidence.ReportId != reportId ||
                evidence.ScriptId != item.ScriptId || evidence.StartedAt < item.StartedAt ||
                evidence.EndedAt > item.EndedAt || evidence.StartedAt >= evidence.EndedAt ||
                item.AssistantStartedAt is { } start && (start < evidence.StartedAt || start >= evidence.EndedAt) ||
                evidence.GeneratedAt < evidence.EndedAt || evidence.GeneratedAt > item.EndedAt)
                return Unknown("report-mismatch");
            if (!evidence.ReplayAvailable || evidence.FrameCount < 2 || evidence.FrameCount != evidence.Frames.Count ||
                evidence.MissingFileCount != 0 || evidence.OmittedFrameCount != 0 ||
                !File.ReadAllText(Path.Combine(directory, "report.html")).Contains(
                    $"<meta name=\"ok-manager-report-id\" content=\"{reportId:D}\">", StringComparison.Ordinal) ||
                !RunEvidenceWriter.ReplayMatches(evidence, File.ReadAllText(Path.Combine(directory, "replay.html"))))
                return Unknown("replay-incomplete");
            return CheckFrames(directory, item, evidence, templates);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            JsonException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            return Unknown("evidence-unreadable");
        }
    }

    internal static string? ReadDirectory(AppPaths paths, string? reportPath, string id, Guid reportId)
    {
        if (string.IsNullOrWhiteSpace(reportPath) || !Path.IsPathFullyQualified(reportPath) ||
            Path.GetFileName(reportPath) != "report.html") return null;
        var dir = Directory.GetParent(reportPath);
        if (dir?.Parent is null || dir.Name.Length <= 49 || RunMonitor.ReportScriptId(dir.Name) != id ||
            !dir.Name.StartsWith($"{id}~{reportId:N}-", StringComparison.OrdinalIgnoreCase) ||
            !dir.Parent.FullName.Equals(RunMonitor.ReportsRoot(paths), StringComparison.OrdinalIgnoreCase) ||
            (dir.Attributes & FileAttributes.ReparsePoint) != 0) return null;
        foreach (var file in new[] { "report.html", "replay.html", "evidence.json" })
        {
            var info = new FileInfo(Path.Combine(dir.FullName, file));
            if (!info.Exists || info.Length is 0 or > 32 * 1024 * 1024 ||
                (info.Attributes & FileAttributes.ReparsePoint) != 0) return null;
        }
        return dir.FullName;
    }

    private static DailyClaimResult CheckFrames(string directory, RunHistoryItem item,
        RunEvidenceManifest evidence, DailyClaimTemplates templates)
    {
        int previousTick = 0, previousGameTick = 0;
        DateTimeOffset previousTime = evidence.StartedAt;
        string? firstGameHash = null, postClaim = null;
        bool distinctFrames = false;
        foreach (var tick in evidence.Frames)
        {
            if (tick is null || tick.Sequence <= previousTick || tick.Time < previousTime || tick.Time > evidence.EndedAt ||
                tick.GameFile is null && tick.AppFile is null ||
                (tick.GameFile is null) != (tick.GameSha256 is null) || (tick.AppFile is null) != (tick.AppSha256 is null))
                return Unknown("timeline-invalid");
            previousTick = tick.Sequence;
            previousTime = tick.Time;
            if (tick.AppFile is not null &&
                (!RunEvidenceWriter.TryReadFrame(directory, tick.Sequence, RunFrameKinds.App, tick.AppFile, out var appHash) ||
                 appHash != tick.AppSha256)) return Unknown("app-frame-invalid");
            if (tick.GameFile is null) continue;

            bool preflight = tick.Time < item.AssistantStartedAt;
            DailyFrameObservation? observed = null;
            if (!RunEvidenceWriter.TryReadFrame(directory, tick.Sequence, RunFrameKinds.Game, tick.GameFile,
                    out var digest, preflight ? null : image => observed = templates.Observe(image)) ||
                digest != tick.GameSha256) return Unknown("game-frame-invalid");
            if (preflight) continue;

            // A launcher can precede the first game frame or remain after the last. An interruption
            // inside the game timeline is different: it can hide a switch of account or task.
            if (previousGameTick != 0 && tick.Sequence != previousGameTick + 1) return Unknown("game-frame-gap");
            previousGameTick = tick.Sequence;
            if (templates.SourceHashes.Contains(digest)) return Unknown("game-frame-invalid");
            firstGameHash ??= digest;
            distinctFrames |= firstGameHash != digest;
            if (observed is { PanelMatched: true })
                postClaim = observed is { IdentityMatched: true, ClaimedMatched: true, PendingMatched: false }
                    ? tick.GameFile : null;
        }

        if (!distinctFrames) return Unknown("replay-insufficient");
        if (postClaim is null) return Unknown("post-claim-unverified");
        if (item.Status != RunHistoryItemStatus.Succeeded || item.ExitCode != 0 || !string.IsNullOrEmpty(item.ErrorMessage) ||
            !evidence.ProcessSucceeded || evidence.ExitCode != 0 || evidence.TimedOut || evidence.WasCancelled)
            return new(false, true, "process-not-verified", postClaim);
        return new(true, true, "verified", postClaim);
    }

    private static DailyClaimResult Unknown(string reason) => new(false, false, reason);
}

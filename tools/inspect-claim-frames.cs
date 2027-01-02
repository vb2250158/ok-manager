#:project ../src/ScriptManager.Core/ScriptManager.Core.csproj
#:project ../src/ScriptManager.Win32/ScriptManager.Win32.csproj
#:property TargetFramework=net10.0-windows
#:property PlatformTarget=x64
#:property PublishAot=false

using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

// Read-only local replay diagnostics. No script launch, history write, report or account details.
if (args is ["--receipts", ..]) return InspectReceipts(args);
if (args is ["--manifest", var file]) return InspectManifest(file);
if (args.Length < 5 || args[0].StartsWith("--", StringComparison.Ordinal) ||
    args.Contains("--receipts", StringComparer.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Usage: inspect-claim-frames <private-root> <script-id> <target-key> <native-key-or-dash> <frame> [...]");
    Console.Error.WriteLine("       inspect-claim-frames --manifest <private.json>");
    Console.Error.WriteLine("       inspect-claim-frames --receipts <absolute-root> <yyyy-MM-dd> <id[,id...]>");
    return 2;
}

var paths = new AppPaths(args[0]);
int status = 0;
for (int index = 4; index < args.Length; index++)
{
    var observation = DailyClaimVerifier.InspectFrame(paths, args[1], args[2], args[3] == "-" ? null : args[3], args[index]);
    Console.WriteLine(JsonSerializer.Serialize(new { Mode = "simulation", Index = index - 3, Observation = observation }));
    if (observation is null) status = 1;
}
return status;

// This mode reads saved receipts only. Do not use the UI startup, queue runner or report index writer.
static int InspectReceipts(string[] args)
{
    if (args is not ["--receipts", var directory, var date, var projects] ||
        !Path.IsPathFullyQualified(directory) ||
        !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        return 2;
    var ids = projects.Split(',');
    if (ids.Any(id => id.Length == 0 || !char.IsAsciiLetterOrDigit(id[0]) ||
            id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')) ||
        ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Length) return 2;

    try
    {
        var paths = new AppPaths(directory);
        string root = Path.TrimEndingDirectorySeparator(paths.BaseDirectory), drive = Path.GetPathRoot(root)!;
        if (drive.StartsWith('\\') || new DriveInfo(drive).DriveType == DriveType.Network) return 2;
        LocalPath(drive, root[drive.Length..]);
        // The normal state loader writes diagnostics on errors, and the history loader treats
        // malformed JSON as an empty day. Neither behaviour is appropriate for a read-only audit.
        string Read(string relative) => File.ReadAllText(LocalPath(root, relative));
        const string stateFile = "state.json", historyFile = "logs/reports/history.json";
        var settings = Read(stateFile);
        var snapshot = Read(historyFile);
        var state = JsonSerializer.Deserialize<AppState>(settings,
            new JsonSerializerOptions(ManifestService.JsonOptions) { AllowDuplicateProperties = false });
        var history = JsonSerializer.Deserialize<RunHistoryEntry[]>(snapshot,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true, AllowDuplicateProperties = false });
        if (state?.Scripts is null || state.AddedProjectIds is null || state.DailyResetHour is < 0 or > 23 ||
            history is null || history.Any(e => e?.Items is null || e.Items.Any(r => r is null))) return 2;
        var rows = history.SelectMany(e => e.Items.Select(row => (row, e.IsIncomplete))).ToArray();
        var target = QueueAttempt.KeyFor(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop));

        Receipt Check(string id, DateTimeOffset now)
        {
            if (state.AddedProjectIds.Count(key => string.Equals(key, id, StringComparison.OrdinalIgnoreCase)) != 1 ||
                state.Scripts.Keys.Count(key => string.Equals(key, id, StringComparison.OrdinalIgnoreCase)) != 1 ||
                !state.Scripts.TryGetValue(id, out var saved) || saved is null ||
                saved.ScriptId is { Length: > 0 } && saved.ScriptId != id ||
                saved.DesktopTargetEnabled == false || saved.PreferredSessionMode is not (null or ExecutionSessionMode.MainDesktop) ||
                saved.SelectedEmulatorInstanceKeys is not { Count: 0 } ||
                (saved.QueueTask ?? saved.RunTask) is not { } task) return new("binding-unavailable");
            if (saved.DesktopTargetEnabled is null || saved.PreferredSessionMode is null)
            {
                var manifest = JsonSerializer.Deserialize<ScriptManifest>(Read($"scripts/{id}.json"), ManifestService.JsonOptions);
                if (manifest is null || manifest.Id != id || !manifest.SupportsDesktop ||
                    !(saved.DesktopTargetEnabled ?? manifest.DesktopTargetEnabledByDefault) ||
                    (saved.PreferredSessionMode ?? manifest.DefaultSessionMode) != ExecutionSessionMode.MainDesktop)
                    return new("binding-unavailable");
            }
            var native = id == March7thQueueArguments.ScriptId ? saved.March7thAccount : null;
            LocalPath(root, $"custom/claim-profiles/{id}.json");
            var account = DailyClaimVerifier.ResolveDailyDesktopAccount(paths, id, task, native);
            var scope = DailyAttemptPolicy.Resolve(paths, id, task, target, native, state, now);
            if (account is null || scope.AccountKey != account) return new("binding-unavailable");
            if (scope.GameDay != day) return new("scope-changed");

            // The last known claim and an outstanding request can coexist. An unresolved
            // dispatch can lack a receipt, account or scope, and must not disappear behind an older success.
            bool unfinished = rows.Any(x => (x.IsIncomplete || x.row.ClaimReason == "dispatch-unverified") &&
                x.row.ScriptId == id && (x.row.TargetKey == null || x.row.TargetKey == target) &&
                (x.row.TaskName == null || x.row.TaskName == task) &&
                (x.row.AccountKey == null || x.row.AccountKey == account) &&
                DailyResetSchedule.GetLogicalDate(x.row.AssistantStartedAt ?? x.row.StartedAt, scope.ResetHour) == day);
            var matches = rows.Where(x => x.row.ScriptId == id &&
                DailyAttemptPolicy.Count(scope, [x.row], [], now) == 1).ToArray();
            int count = DailyAttemptPolicy.Count(scope, matches.Select(x => x.row), state.ClearedAttempts, now);
            var selected = matches.Where(x => !x.IsIncomplete).Select(x => x.row).ToArray();
            if (selected.Any(r => r.ExpectedTargetCount is > 1 or <= 0 || r.March7thAccountKey != native ||
                r.ClaimReason is "dispatch-not-requested" or "dispatch-unverified" or "desktop-start-not-attempted" ||
                rows.Any(x => x.row != r && (x.row.AttemptId == r.AttemptId ||
                    r.ReportId is { } report && report != Guid.Empty && x.row.ReportId == report))))
                return new("ambiguous", count, scope, unfinished);
            bool image = false;
            foreach (var row in selected.OrderByDescending(r => r.EndedAt))
            {
                var claim = DailyAttemptPolicy.VerifySafely(row,
                    r => DailyClaimVerifier.Verify(r, account, day, scope.ResetHour, paths,
                        state.Scripts.GetValueOrDefault(id)?.DailyResetHour));
                if (DailyAttemptPolicy.ShouldSkip(new(SkipIfDone: true), scope, [row], [], now, _ => claim))
                    return new("verified", count, scope, unfinished);
                image |= claim is { ScreenshotMatched: true, Reason: "process-not-verified" };
            }
            var status = image ? "claim-image-only" : unfinished ? "unfinished" :
                selected.Length == 0 && count > 0 ? "count-only" : "unknown";
            return new(status, count, scope, unfinished);
        }

        Receipt Inspect(string id)
        {
            try { return Check(id, DateTimeOffset.Now); }
            catch (Exception ex) when (IsInputError(ex)) { return new("unavailable"); }
        }
        var results = ids.Select(Inspect).ToArray();
        if (Read(stateFile) != settings || Read(historyFile) != snapshot) return 2;
        var end = DateTimeOffset.Now;
        for (int i = 0; i < results.Length; i++)
        {
            var row = results[i];
            if (row.Scope is { } s && (DailyResetSchedule.GetLogicalDate(end, s.ResetHour) != day ||
                DailyClaimVerifier.ResolveDailyDesktopAccount(paths, ids[i], s.TaskName!,
                    ids[i] == March7thQueueArguments.ScriptId ? March7thQueueArguments.Current : null) != s.AccountKey ||
                DailyClaimVerifier.ResolveResetHour(paths, ids[i], state) != s.ResetHour))
                results[i] = new("scope-changed");
        }
        for (int i = 0; i < results.Length; i++)
        {
            var row = results[i];
            Console.WriteLine(JsonSerializer.Serialize(new
                { Mode = "receipts", Index = i + 1, Day = day, row.RunCount, row.Result, row.Unfinished }));
        }
        return results.All(r => r is { Result: "verified", Unfinished: false }) ? 0 : 1;
    }
    catch (Exception ex) when (IsInputError(ex)) { return 2; }
}

static int InspectManifest(string file)
{
    // Parse one group and one frame at a time. An invalid case must not hide later failures.
    var options = new JsonSerializerOptions
    {
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false
    };
    string root;
    JsonElement[] groups;
    try
    {
        var path = Path.GetFullPath(file);
        var drive = Path.GetPathRoot(path)!;
        if (drive.StartsWith('\\') || new DriveInfo(drive).DriveType == DriveType.Network)
            throw new ArgumentException();
        root = Path.GetDirectoryName(path)!;
        groups = JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(LocalPath(drive, path[drive.Length..])), options)!;
        if (groups is not { Length: > 0 }) throw new JsonException();
    }
    catch (Exception ex) when (IsInputError(ex))
    {
        Console.Error.WriteLine("Invalid or unreadable local manifest.");
        return 2;
    }

    int failedGroups = 0, frames = 0, failedFrames = 0;
    for (int g = 0; g < groups.Length; g++)
    {
        Group group;
        DailyClaimVerifier.ReplayProfile profile;
        HashSet<string> calibration;
        try
        {
            group = groups[g].Deserialize<Group>(options) ?? throw new JsonException();
            if (group.Frames.Length == 0 || group.TargetKey == "-" || string.IsNullOrEmpty(group.AccountKey) ||
                string.IsNullOrWhiteSpace(group.ScriptId) || group.ScriptId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                (group.NativeKey is not null && group.ScriptId != March7thQueueArguments.ScriptId))
                throw new JsonException();
            var folder = group.Root == "." ? root : LocalPath(root, group.Root);
            LocalPath(folder, $"custom/claim-profiles/{group.ScriptId}.json");
            calibration = new(group.CalibrationSourceSha256 ?? [], StringComparer.OrdinalIgnoreCase);
            if (calibration.Any(hash => hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit)))
                throw new ArgumentException();
            profile = DailyClaimVerifier.OpenReplayProfile(new AppPaths(folder), group.ScriptId, group.TargetKey,
                group.NativeKey, group.AccountKey) ?? throw new ArgumentException();
        }
        catch (Exception ex) when (IsInputError(ex))
        {
            Console.WriteLine(JsonSerializer.Serialize(new { Mode = "simulation", Group = g + 1, Error = "group-or-binding" }));
            failedGroups++;
            continue;
        }

        var previousFailures = failedFrames;
        for (int i = 0; i < group.Frames.Length; i++)
        {
            frames++;
            DailyFrameObservation? actual = null;
            string? error;
            try
            {
                var sample = group.Frames[i].Deserialize<Sample>(options) ?? throw new JsonException();
                var image = LocalPath(root, sample.File);
                (actual, error) = InspectSample(image, sample, profile, calibration);
                if (error is null) continue;
            }
            catch (Exception ex) when (IsInputError(ex))
            {
                error = "invalid-or-missing-frame";
            }
            failedFrames++;
            Console.WriteLine(JsonSerializer.Serialize(new
                { Mode = "simulation", Group = g + 1, Index = i + 1, Error = error, Observation = actual }));
        }
        if (failedFrames != previousFailures) failedGroups++;
    }
    Console.WriteLine(JsonSerializer.Serialize(new
        { Mode = "simulation", Groups = groups.Length, FailedGroups = failedGroups, Frames = frames, FailedFrames = failedFrames }));
    return failedGroups == 0 ? 0 : 1;
}

static (DailyFrameObservation? Observation, string? Error) InspectSample(string file, Sample sample,
    DailyClaimVerifier.ReplayProfile profile, HashSet<string> calibration)
{
    bool IsReference(Stream stream)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        stream.Position = 0;
        return calibration.Contains(hash) || profile.IsReferenceFrame(hash);
    }

    (DailyFrameObservation?, string?) Compare(Bitmap frame, bool reference)
    {
        // A different capture size used to look like a valid negative panel example.
        if (frame.Size != profile.FrameSize) return (null, "size-mismatch");
        var actual = profile.Observe(frame) with { IsReferenceFrame = reference };
        return (actual, reference ? "reference-frame" : actual != sample.Expect ? "mismatch" : null);
    }

    var extension = Path.GetExtension(file).ToLowerInvariant();
    bool png = extension == ".png";
    if (sample.Input is not ("report" or "client-png") || sample.Input == "client-png" && !png ||
        !png && extension is not (".jpg" or ".jpeg")) return (null, "invalid-input");
    using var input = File.OpenRead(file);
    if (input.Length is < 8 or > 32 * 1024 * 1024) return (null, "unreadable");
    Span<byte> header = stackalloc byte[8];
    input.ReadExactly(header);
    ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
    if (png && !header.SequenceEqual(signature)) return (null, "invalid-input");
    input.Position = 0;
    bool reference = IsReference(input);
    using var image = new Bitmap(input);
    if (image.RawFormat.Guid != (png ? ImageFormat.Png : ImageFormat.Jpeg).Guid)
        return (null, "invalid-input");
    if (sample.Input == "report") return Compare(image, reference);

    // Recreate the capturer's RGB surface in physical pixels. PNG DPI metadata must not resize it.
    using var client = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppRgb);
    using (var graphics = Graphics.FromImage(client))
        graphics.DrawImage(image, new Rectangle(Point.Empty, client.Size), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
    using var jpeg = new MemoryStream();
    WindowCapturer.EncodeClientJpeg(client, jpeg);
    jpeg.Position = 0;
    bool encodedReference = IsReference(jpeg);
    using var report = new Bitmap(jpeg);
    // Compare the encoder's exact output size. A non-integral scale truncates the height.
    return Compare(report, reference || encodedReference);
}

// Sample names are data only. Stay under the local manifest directory and reject link traversal.
static string LocalPath(string root, string relative)
{
    foreach (var part in relative.Split('/', '\\'))
    {
        if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
            part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new ArgumentException();
        root = Path.Combine(root, part);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) throw new ArgumentException();
    }
    return root;
}

static bool IsInputError(Exception ex) =>
    ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
        or OutOfMemoryException or System.Runtime.InteropServices.ExternalException;

sealed record Group(string Root, string ScriptId, string TargetKey, string AccountKey, JsonElement[] Frames,
    string? NativeKey = null, string[]? CalibrationSourceSha256 = null);
sealed record Sample(string File, DailyFrameObservation Expect, string Input = "report");
sealed record Receipt(string Result, int? RunCount = null, DailyAttemptScope? Scope = null, bool Unfinished = false);

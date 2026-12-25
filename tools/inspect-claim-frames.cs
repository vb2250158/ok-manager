#:project ../src/ScriptManager.Core/ScriptManager.Core.csproj
#:property TargetFramework=net10.0-windows
#:property PlatformTarget=x64
#:property PublishAot=false

using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Services;

// Read-only local replay diagnostics. No script launch, history write, report or account details.
if (args is ["--manifest", var file]) return InspectManifest(file);
if (args.Length < 5 || args[0] == "--manifest")
{
    Console.Error.WriteLine("Usage: inspect-claim-frames <private-root> <script-id> <target-key> <native-key-or-dash> <frame> [...]");
    Console.Error.WriteLine("       inspect-claim-frames --manifest <private.json>");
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
        AppPaths paths;
        try
        {
            group = groups[g].Deserialize<Group>(options) ?? throw new JsonException();
            if (group.Frames.Length == 0 || group.TargetKey == "-" || string.IsNullOrEmpty(group.AccountKey) ||
                string.IsNullOrWhiteSpace(group.ScriptId) || group.ScriptId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                (group.NativeKey is not null && group.ScriptId != March7thQueueArguments.ScriptId))
                throw new JsonException();
            var folder = group.Root == "." ? root : LocalPath(root, group.Root);
            // Native per-account counters can resolve without a profile. Replay must have one.
            LocalPath(folder, $"custom/claim-profiles/{group.ScriptId}.json");
            paths = new AppPaths(folder);
            if (DailyClaimVerifier.ResolveAccountKey(paths, group.ScriptId, group.TargetKey, group.NativeKey) != group.AccountKey)
                throw new ArgumentException();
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
            string error;
            try
            {
                var sample = group.Frames[i].Deserialize<Sample>(options) ?? throw new JsonException();
                var image = LocalPath(root, sample.File);
                if (Path.GetExtension(image).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png"))
                    throw new ArgumentException();
                actual = DailyClaimVerifier.InspectFrame(paths, group.ScriptId, group.TargetKey, group.NativeKey, image);
                if (actual is { IsReferenceFrame: false } && actual == sample.Expect) continue;
                error = actual is null ? "unreadable" : actual.IsReferenceFrame ? "reference-frame" : "mismatch";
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
    ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

sealed record Group(string Root, string ScriptId, string TargetKey, string AccountKey, JsonElement[] Frames, string? NativeKey = null);
sealed record Sample(string File, DailyFrameObservation Expect);

#:project ../src/ScriptManager.Core/ScriptManager.Core.csproj
#:project ../src/ScriptManager.Win32/ScriptManager.Win32.csproj
#:property TargetFramework=net10.0-windows
#:property PlatformTarget=x64
#:property PublishAot=false

using System.Drawing;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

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

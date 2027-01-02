using System.Text.Json;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>MXU v2.13.1 exits with 0 on running → idle, even when the final run result is failed.</summary>
internal sealed class MaaSpRunHistory(string path, long startMs)
{
    public static MaaSpRunHistory? Start(ScriptManifest manifest, AppPaths? paths, string? argumentsOverride)
    {
        if (manifest.Id != "maasp" || !manifest.IsQueueRun || paths is null) return null;
        var directory = paths.ResolveInstallDirectory(manifest);
        using var config = Read(Path.Combine(directory, "config", "mxu-MaaSilverPalace.json"));
        if (config is null) return null;

        var root = config.RootElement;
        string? id = null;
        if (argumentsOverride is null || argumentsOverride == manifest.Arguments)
        {
            id = Text(Property(root, "settings"), "autoStartInstanceId");
        }
        else
        {
            var instances = Property(root, "instances");
            if (instances.ValueKind != JsonValueKind.Array) return null;
            foreach (var instance in instances.EnumerateArray())
            {
                if (Text(instance, "name") is not { } name ||
                    MaaInstanceService.AppendInstanceArgument(manifest.Arguments, name) != argumentsOverride) continue;
                id = Text(instance, "id");
                break;
            }
        }

        // Match MXU's history_file validation before using an instance ID as a filename.
        if (string.IsNullOrEmpty(id) || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return null;
        return new(Path.Combine(directory, "history", id + ".json"), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    public bool? Failed()
    {
        // MXU appends runs and replaces earlier snapshots of the same run. Individual task
        // callbacks can be retried, so only trust the latest aggregate result after exit.
        using var history = Read(path);
        if (history is null || history.RootElement.ValueKind != JsonValueKind.Array) return null;
        var records = history.RootElement;
        if (records.GetArrayLength() == 0) return null;
        var last = records[records.GetArrayLength() - 1];
        var started = Property(last, "startedAt");
        var ended = Property(last, "endedAt");
        if (started.ValueKind != JsonValueKind.String || !started.TryGetDateTimeOffset(out var start) ||
            ended.ValueKind != JsonValueKind.String || !ended.TryGetDateTimeOffset(out var end) ||
            start.ToUnixTimeMilliseconds() < startMs || start > end || end > DateTimeOffset.UtcNow) return null;

        return Text(last, "result") switch
        {
            "failed" => true,
            "succeeded" => false,
            _ => null
        };
    }

    private static JsonElement Property(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;

    private static string? Text(JsonElement obj, string key) =>
        Property(obj, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static JsonDocument? Read(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return JsonDocument.Parse(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}

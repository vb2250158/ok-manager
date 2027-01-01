using System.Net;
using System.Text.Json;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ScriptManager.Core.Services.RunAdapters;

/// <summary>March 7th reads the device from its own YAML, not ANDROID_SERIAL.</summary>
public sealed class March7thRunAdapter : IScriptRunAdapter
{
    public ScriptAppAdapter AdapterKind => ScriptAppAdapter.March7th;

    public Task<PreparedScriptRun> PrepareAsync(
        ScriptManifest manifest, string installDirectory, ExecutionTarget target, string? argumentsOverride,
        bool isQueueRun, LogHubService? logs = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (target.Kind != ExecutionTargetKind.Emulator)
            return Task.FromResult(new PreparedScriptRun(manifest, argumentsOverride));

        if (target.EmulatorInstance is not { Type: EmulatorType.MuMu, Status: EmulatorInstanceStatus.Online,
                IsAdbAddressInferred: false } instance ||
            !IPEndPoint.TryParse(instance.AdbAddress, out var endpoint) || endpoint.Port == 0 ||
            endpoint.Address.Equals(IPAddress.Any) || endpoint.Address.Equals(IPAddress.IPv6Any))
            throw new InvalidOperationException(Loc.Format("March7th_NoDevice", target.DisplayName));

        // Only validate the built-in task command. Extra CLI options or an inherited layout
        // could select a different config, backend or desktop account after this check.
        var args = argumentsOverride ?? manifest.Arguments;
        var task = args.Split(' ', 2)[0];
        if (!March7thTaskService.IsTaskId(task) || args != $"{task} --non-interactive --after-finish Exit" ||
            HasOverride("M7A_DATA_DIR") || HasOverride("M7A_SESSION_LAYOUT") || HasOverride("MARCH7TH_DESKTOP_TWIN"))
            throw new InvalidOperationException(Loc.Get("March7th_Override"));

        var path = Path.Combine(installDirectory, "userdata", "config.yaml");
        try
        {
            // Match M7A's Windows layout, including legacy installs and an unfinished migration.
            var legacy = Path.Combine(installDirectory, "config.yaml");
            if (File.Exists(legacy) && (!File.Exists(path) || IsMigrating(installDirectory)))
                path = legacy;

            using var reader = File.OpenText(path);
            var yaml = new YamlStream();
            yaml.Load(reader);
            if (yaml.Documents is not [{ RootNode: YamlMappingNode root }] ||
                !root.Children.TryGetValue("control_backend", out var backend) ||
                backend is not YamlScalarNode { Value: "adb" } ||
                !root.Children.TryGetValue("adb_serial", out var serial) ||
                serial is not YamlScalarNode address || address.Value != instance.AdbAddress)
                throw ConfigError();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or YamlException or JsonException)
        {
            // Parser errors may include unrelated settings. Only report the expected values.
            throw ConfigError();
        }

        var copy = ManifestService.Clone(manifest);
        copy.GameWindow = null;
        copy.March7thAccount = null;
        copy.March7thAdbRun = true;
        return Task.FromResult(new PreparedScriptRun(copy, argumentsOverride));

        bool HasOverride(string key) => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)) ||
            manifest.EnvironmentVariables?.Keys.Contains(key, StringComparer.OrdinalIgnoreCase) == true;

        InvalidOperationException ConfigError() => new(Loc.Format("March7th_Config", target.DisplayName, path, instance.AdbAddress));
    }

    private static bool IsMigrating(string installDirectory)
    {
        var record = Path.Combine(installDirectory, "userdata", "migration.json");
        if (!File.Exists(record)) return false;
        using var json = JsonDocument.Parse(File.ReadAllText(record));
        return json.RootElement.ValueKind == JsonValueKind.Object &&
               json.RootElement.TryGetProperty("phase", out var phase) && phase.ValueEquals("moving");
    }
}

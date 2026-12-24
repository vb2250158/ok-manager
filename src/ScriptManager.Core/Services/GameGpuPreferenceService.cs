using System.Diagnostics;
using Microsoft.Win32;

namespace ScriptManager.Core.Services;

/// <summary>
/// Writes Windows' per-app GPU preference (Settings → System → Display → Graphics) for every supported game.
/// Windows keeps it per user and per exe path, so it applies on the main desktop and in the Child Session alike,
/// whichever launcher starts the game, from the game's next start.
/// </summary>
public static class GameGpuPreferenceService
{

    public const string KeyPath = @"Software\Microsoft\DirectX\UserGpuPreferences";

    /// <summary>Leave every game's preference as it is (the default).</summary>
    public const string ModeUnchanged = "";
    /// <summary>"Let Windows decide": each desktop renders the game on the GPU that drives its screen.</summary>
    public const string ModeAuto = "auto";
    public const string ModePowerSaving = "power";
    public const string ModeHighPerformance = "high";
    /// <summary>Prefix of a specific GPU, followed by Windows' adapter key, e.g. "adapter:10DE&amp;2782&amp;51321462".</summary>
    public const string AdapterPrefix = "adapter:";

    public static bool IsActive(string? mode) => !string.IsNullOrWhiteSpace(mode);

    /// <summary>
    /// Returns <paramref name="existing"/> (a value such as "GpuPreference=2;SwapEffectUpgradeEnable=1;") with its
    /// GPU choice replaced by <paramref name="mode"/>; other settings (HDR, windowed-game optimisations) are kept.
    /// </summary>
    public static string ApplyMode(string? existing, string mode)
    {
        var parts = (existing ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => !p.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase)
                        && !p.StartsWith("SpecificAdapter=", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var choice = mode switch
        {
            ModeAuto => new[] { "GpuPreference=0" },
            ModePowerSaving => new[] { "GpuPreference=1" },
            ModeHighPerformance => new[] { "GpuPreference=2" },
            _ when mode.StartsWith(AdapterPrefix, StringComparison.Ordinal) =>
                // What Settings writes for "Specific GPU".
                new[] { "SpecificAdapter=" + mode[AdapterPrefix.Length..], "GpuPreference=1073741824" },
            _ => throw new ArgumentException($"Unknown GPU mode '{mode}'.", nameof(mode))
        };

        return string.Join(";", choice.Concat(parts)) + ";";
    }

    /// <summary>
    /// Sets <paramref name="mode"/> on every game exe it can find: ones Windows already has a preference for, and
    /// ones running now (in any session).
    /// </summary>
    public static GameGpuApplyResult Apply(string mode, IEnumerable<string> gameProcessNames)
    {
        var none = new GameGpuApplyResult(Array.Empty<string>(), Array.Empty<string>());
        if (!IsActive(mode)) return none;

        var names = new HashSet<string>(
            gameProcessNames.Select(NormalizeProcessName).Where(n => n.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        if (names.Count == 0) return none;

        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var valueName in key.GetValueNames())
        {
            if (names.Contains(NormalizeProcessName(valueName))) paths.Add(valueName);
        }
        foreach (var path in FindRunningExePaths(names)) paths.Add(path);

        var changed = new List<string>();
        foreach (var path in paths)
        {
            // Settings matches the path as written; keep the casing of an existing entry.
            var existing = key.GetValue(path) as string;
            var updated = ApplyMode(existing, mode);
            if (string.Equals(existing, updated, StringComparison.Ordinal)) continue;
            key.SetValue(path, updated, RegistryValueKind.String);
            changed.Add(path);
        }
        return new GameGpuApplyResult(paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(), changed);
    }

    private static IEnumerable<string> FindRunningExePaths(HashSet<string> names)
    {
        foreach (var name in names)
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(name); }
            catch { continue; }
            foreach (var process in processes)
            {
                string? path;
                // Limited query rights: reading the main module needs more and fails on anti-cheat-protected games.
                try { path = QueryImagePath(process.Id); }
                finally { process.Dispose(); }
                if (!string.IsNullOrEmpty(path)) yield return path;
            }
        }
    }

    internal static string? QueryImagePath(int pid)
    {
        const uint processQueryLimitedInformation = 0x1000;
        var handle = OpenProcess(processQueryLimitedInformation, false, (uint)pid);
        if (handle == 0) return null;
        try
        {
            var buffer = new char[1024];
            var size = (uint)buffer.Length;
            return QueryFullProcessImageNameW(handle, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally { CloseHandle(handle); }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, bool inherit, uint pid);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(nint process, uint flags, char[] buffer, ref uint size);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    private static string NormalizeProcessName(string nameOrPath)
    {
        var name = Path.GetFileName(nameOrPath.Trim());
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}

/// <param name="Games">Every game exe the setting now applies to.</param>
/// <param name="Changed">The ones whose preference was just rewritten.</param>
public sealed record GameGpuApplyResult(IReadOnlyList<string> Games, IReadOnlyList<string> Changed);

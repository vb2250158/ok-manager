using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ScriptManager.Core.Services;

public static partial class OfficialLauncher
{
    internal static bool IsNewClient(string id, StartupOrigin? origin, Window client) =>
        !id.Equals("ok-nte", StringComparison.OrdinalIgnoreCase) &&
        Games.TryGetValue(id, out var game) &&
        Path.GetFileName(client.Image).Equals(game.Client, StringComparison.OrdinalIgnoreCase) &&
        origin is { Requested: > 0 } && client.Created > origin.Requested;

    internal static bool SupportsFailureRelease(string id) => id is "okww" or "ok-ap" or "ok-spa";

    // A new window appearing after the click does not establish parentage. Inspect only the
    // observed client's launch chain. A missing broker or inaccessible process forfeits cleanup.
    private static bool HasLaunchOrigin(StartupOrigin origin, Window client)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            return HasLaunchOrigin(origin, client, ProcessAncestry.SnapshotParentIds(), pid =>
            {
                using var process = Process.GetProcessById(pid);
                if (process.SessionId != self.SessionId || (pid == origin.Host.Pid &&
                    !string.Equals(GameGpuPreferenceService.QueryImagePath(pid), origin.Host.Image,
                        StringComparison.OrdinalIgnoreCase))) return null;
                return process.StartTime.ToFileTimeUtc();
            });
        }
        catch (Exception) { return false; }
    }

    internal static bool HasLaunchOrigin(StartupOrigin origin, Window client, IReadOnlyDictionary<int, int> parents,
        Func<int, long?> startedAt)
    {
        var pid = client.Pid;
        var created = client.Created;
        for (var depth = 0; depth < 4; depth++)
        {
            if (!parents.TryGetValue(pid, out var parent) || parent <= 0 || startedAt(parent) is not { } when)
                return false;
            if (parent == origin.Host.Pid) return when == origin.Host.Created && when <= origin.Requested;
            if (when < origin.Requested || when > created) return false;
            pid = parent;
            created = when;
        }
        return false;
    }

    // Only the final nonblank stdout line of a naturally exited, drained helper is eligible.
    // The timestamp is the second verified game frame, not the time a buffered line arrived.
    internal sealed record ReleaseProof(uint Input, ulong Observed)
    {
        internal static ReleaseProof? Parse(string line)
        {
            if (!line.StartsWith("OK_MANAGER_RELEASE_IDLE_V1 ", StringComparison.Ordinal) ||
                line.Split(' ') is not [_, var input, var at, "finished"] ||
                !uint.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out var stamp) ||
                !ulong.TryParse(at, NumberStyles.None, CultureInfo.InvariantCulture, out var observed) ||
                observed == 0) return null;
            return new(stamp, observed);
        }

        internal bool Matches(ulong now, uint lastInput, bool foreground) =>
            foreground && lastInput == Input && now >= Observed && now - Observed <= 2500;
    }

    [DllImport("kernel32.dll")]
    private static extern ulong GetTickCount64();

    private static bool OriginalProcessExited(Window client)
    {
        try
        {
            using var process = Process.GetProcessById(client.Pid);
            return process.HasExited || process.StartTime.ToFileTimeUtc() != client.Created;
        }
        catch (ArgumentException) { return true; } // No process with that PID.
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInfo
    {
        public uint Size;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache;
        public nuint KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [DllImport("psapi.dll")]
    private static extern bool GetPerformanceInfo(out PerformanceInfo info, uint size);

    // This is system commit headroom, not physical RAM or a per-game memory quota.
    internal readonly record struct CommitSample(double FreeMiB, double LimitMiB)
    {
        public bool Low => FreeMiB <= LimitMiB * .10;
        public string? Warning => !Low ? null :
            $"系统可用提交量偏低，剩余 {FreeMiB:F0} MiB（总上限 {LimitMiB:F0} MiB），继续本项。";
    }

    public static string? CommitWarning(string id) => Supports(id) ? ReadCommit()?.Warning : null;

    internal static CommitSample? ReadCommit()
    {
        try
        {
            return GetPerformanceInfo(out var info, (uint)Marshal.SizeOf<PerformanceInfo>())
                ? FromPages(info.CommitTotal, info.CommitLimit, info.PageSize) : null;
        }
        catch (Exception) { return null; }
    }

    internal static string? CommitWarning(ulong total, ulong limit, ulong pageSize) =>
        FromPages(total, limit, pageSize)?.Warning;

    private static CommitSample? FromPages(ulong total, ulong limit, ulong pageSize)
    {
        if (limit == 0 || pageSize == 0) return null;
        var left = limit > total ? limit - total : 0;
        return new(left * (double)pageSize / 1048576, limit * (double)pageSize / 1048576);
    }
}

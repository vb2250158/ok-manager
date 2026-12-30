using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using System.Text.Json;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

internal sealed partial class RunVideoExporter
{
    // Only an accepted queue item creates this file. It is private to the report and never exported.
    internal const string PendingName = ".video-export.pending";

    private static bool Direct(string path) => !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private static bool LocalRoot(AppPaths paths)
    {
        var root = new DirectoryInfo(RunMonitor.ReportsRoot(paths));
        if (root.Root.FullName.Length != 3 || new DriveInfo(root.Root.FullName).DriveType != DriveType.Fixed)
            return false;
        // Inspect the parent before opening a child, including when the installation itself moved.
        static bool DirectTree(DirectoryInfo dir) =>
            (dir.Parent == null || DirectTree(dir.Parent)) && Direct(dir.FullName);
        return DirectTree(root) && Direct(Path.Combine(paths.BaseDirectory, "custom")) &&
               Direct(Path.Combine(paths.BaseDirectory, "custom", "run-video.json")) &&
               Direct(Path.Combine(paths.BaseDirectory, "tools")) &&
               Direct(Path.Combine(paths.BaseDirectory, "tools", "export-run-video.py"));
    }

    // The marker contains no executable path, command, account or screenshots. The current Windows
    // user, installation, exact settings and original v2 manifest must all still match after restart.
    private static byte[] Binding(string path, Guid id, string script, Stream settings) =>
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Purpose = "OK-Manager pending video v1", Path = path, Id = id, Script = script,
            Settings = SHA256.HashData(settings)
        }));

    // Never delete a pathname that could have been replaced while the encoder was busy.
    // The owner excludes renames and consumes only the handle it created or authenticated.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass,
        in byte disposition, uint length);

    private static FileStream OpenMarker(string path, bool create)
    {
        const uint read = 0x80000000, write = 0x40000000, delete = 0x10000, attributes = 0x80, openReparsePoint = 0x00200000;
        var handle = CreateFile(path, (create ? write : read) | delete | attributes, FileShare.None, 0,
            create ? FileMode.CreateNew : FileMode.Open, openReparsePoint, 0);
        try
        {
            if (handle.IsInvalid || (File.GetAttributes(handle) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException();
            return new FileStream(handle, create ? FileAccess.Write : FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    private static void Consume(FileStream marker)
    {
        const int fileDispositionInfo = 4;
        byte deleteOnClose = 1;
        if (!SetFileInformationByHandle(marker.SafeFileHandle, fileDispositionInfo, in deleteOnClose, 1))
            throw new IOException();
        marker.Dispose();
    }

    internal static FileStream? MarkQueued(AppPaths paths, string path, Guid id, string script)
    {
        FileStream? marker = null;
        try
        {
            if (id == Guid.Empty || !LocalRoot(paths) ||
                DailyClaimVerifier.ReadDirectory(paths, path, script, id) is not { } directory) return null;
            using var config = File.OpenRead(Path.Combine(paths.BaseDirectory, "custom", "run-video.json"));
            using var source = File.OpenRead(Path.Combine(directory, "evidence.json"));
            var stamp = ProtectedData.Protect(SHA256.HashData(source), Binding(path, id, script, config),
                DataProtectionScope.CurrentUser);
            marker = OpenMarker(Path.Combine(directory, PendingName), create: true);
            marker.Write(stamp);
            marker.Flush();
            return marker;
        }
        catch (Exception)
        {
            // Best effort only. A read-only directory or unavailable profile cannot prevent a live export.
            marker?.Dispose();
            return null;
        }
    }

    // Consume before launching Python: it can outlive the manager. Never re-run an encoder failure.
    private static bool TakePending(string directory, string path, Guid id, string script, Stream config, Stream source)
    {
        using var marker = OpenMarker(Path.Combine(directory, PendingName), create: false);
        if (marker.Length is < 1 or > 4096) return false;
        var stamp = new byte[marker.Length];
        marker.ReadExactly(stamp);
        var digest = ProtectedData.Unprotect(stamp, Binding(path, id, script, config), DataProtectionScope.CurrentUser);
        if (!digest.AsSpan().SequenceEqual(SHA256.HashData(source))) return false;
        config.Position = source.Position = 0;
        Consume(marker);
        return true;
    }

    internal async Task ResumePendingAsync(AppPaths paths, List<RunHistoryEntry> kept, LogHubService logs,
        Func<bool> enabled, Func<DateTimeOffset>? cutoff = null)
    {
        cutoff ??= () => DateTimeOffset.Now - RunMonitor.MaxReportAge;
        try
        {
            var root = RunMonitor.ReportsRoot(paths);
            if (kept.Count == 0 || !enabled() || !LocalRoot(paths) || !Direct(Path.Combine(root, "history.json"))) return;
            // Only the retained startup snapshot. Never discover detached reports or queue historic movies.
            foreach (var group in kept.SelectMany(entry => entry.Items).GroupBy(item => item.ReportId))
            {
                if (!enabled() || Volatile.Read(ref _pending) >= Capacity - 1) return;
                if (group.Key is not { } id || id == Guid.Empty || group.Count() != 1) continue;
                try
                {
                    var row = group.First();
                    if (row.Status is not (RunHistoryItemStatus.Succeeded or RunHistoryItemStatus.Failed) ||
                        row.ReportPath is not { } path || !Path.IsPathFullyQualified(path) ||
                        Path.GetFileName(path) != "report.html" || Path.GetFullPath(path) != path ||
                        Path.GetDirectoryName(path) is not { } directory ||
                        !string.Equals(Path.GetDirectoryName(directory), root, StringComparison.OrdinalIgnoreCase)) continue;
                    var name = Path.GetFileName(directory);
                    if (!RunMonitor.TryParseReportName(name, out var owner, out var start) || owner != row.ScriptId ||
                        !name.StartsWith($"{owner}~{id:N}-", StringComparison.OrdinalIgnoreCase) ||
                        !Direct(directory) || !File.Exists(Path.Combine(directory, PendingName))) continue;
                    // History retains a whole queue if one target is recent. A locked expired report
                    // can survive cleanup. Check each report again after waiting for the encoder.
                    bool Eligible() => enabled() && !RunMonitor.IsExpiredReport(directory, owner, start, cutoff());
                    if (Eligible())
                        await EnqueueAsync(paths, path, id, row.ScriptId, logs, row, Eligible).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    // A malformed, deleted or busy row cannot block another report.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // Settings disappeared, or the owner is shutting down.
        }
    }
}

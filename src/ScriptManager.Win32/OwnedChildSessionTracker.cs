using System.Text.Json;
using ScriptManager.Core.Models;

namespace ScriptManager.Win32;

/// <summary>
/// Persists Windows Child Session IDs created by OK-Manager so that if the host crashes or is
/// force-killed before logging off its child session, the next startup or connect can automatically
/// clean up those orphaned sessions without touching unrelated user RDP sessions.
/// </summary>
public sealed class OwnedChildSessionTracker
{
    private static readonly TimeSpan BootTimeTolerance = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly string _filePath;
    private readonly Func<DateTimeOffset> _bootTimeProvider;
    private readonly object _gate = new();

    public OwnedChildSessionTracker(string filePath, Func<DateTimeOffset>? bootTimeProvider = null)
    {
        _filePath = filePath;
        _bootTimeProvider = bootTimeProvider ?? GetCurrentSystemBootTimeUtc;
    }

    public static DateTimeOffset GetCurrentSystemBootTimeUtc()
        => DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    public void RecordSession(uint sessionId)
    {
        if (sessionId == 0) return;

        lock (_gate)
        {
            var currentBoot = _bootTimeProvider();
            var entries = LoadValidEntriesLocked(currentBoot);
            entries.RemoveAll(e => e.SessionId == sessionId);
            entries.Add(new TrackedSessionEntry(sessionId, currentBoot));
            SaveEntriesLocked(entries);
        }
    }

    public void ClearSession(uint sessionId)
    {
        lock (_gate)
        {
            var currentBoot = _bootTimeProvider();
            var entries = LoadValidEntriesLocked(currentBoot);
            if (entries.RemoveAll(e => e.SessionId == sessionId) > 0)
            {
                SaveEntriesLocked(entries);
            }
        }
    }

    public async Task<IReadOnlyList<uint>> CleanupOrphanedSessionsAsync(
        Func<IReadOnlyList<UserSessionInfo>?> enumerateOtherSessions,
        Func<uint, Task<bool>> logoffAndVerify,
        uint? activeOwnedSessionId = null,
        uint? childSessionId = null)
    {
        var sessions = enumerateOtherSessions();
        if (sessions is null)
            return []; // WTS unavailable. Keep ownership for a later retry.

        HashSet<uint> owned;
        lock (_gate)
        {
            var entries = LoadValidEntriesLocked(_bootTimeProvider());
            entries.RemoveAll(e => e.SessionId != activeOwnedSessionId && e.SessionId != childSessionId
                && !sessions.Any(s => s.SessionId == e.SessionId));
            SaveEntriesLocked(entries);
            owned = entries.Select(e => e.SessionId).ToHashSet();
        }

        bool CanClose(UserSessionInfo session)
        {
            var id = session.SessionId;
            if (id == 0 || id == activeOwnedSessionId || session.IsActive)
                return false;

            // A disconnected child identified by Windows can outlive the tracking file.
            if (session.IsDisconnected && !string.IsNullOrWhiteSpace(session.UserName))
                return owned.Contains(id) || id == childSessionId;

            // A partially logged-in child additionally requires a same-boot record.
            return id == childSessionId && owned.Contains(id)
                && session.State is "Init" or "Connected" or "ConnectQuery" or "Disconnected" or "Reset";
        }

        var cleaned = new List<uint>();
        var attempted = false;
        foreach (var session in sessions)
        {
            if (!CanClose(session))
                continue;

            // A previous logoff can take seconds. Another desktop may have reconnected meanwhile.
            var id = session.SessionId;
            if (attempted && enumerateOtherSessions()?.Any(s => s.SessionId == id && CanClose(s)) != true)
                continue;

            attempted = true;
            if (await logoffAndVerify(id).ConfigureAwait(false))
            {
                ClearSession(id);
                cleaned.Add(id);
            }
        }
        return cleaned;
    }

    private List<TrackedSessionEntry> LoadValidEntriesLocked(DateTimeOffset currentBoot)
    {
        try
        {
            if (!File.Exists(_filePath))
                return new List<TrackedSessionEntry>();

            var json = File.ReadAllText(_filePath);
            var list = JsonSerializer.Deserialize<List<TrackedSessionEntry>>(json, JsonOptions);
            if (list is null || list.Count == 0)
                return new List<TrackedSessionEntry>();

            // Discard entries from a previous OS boot, because Windows resets session IDs after reboot.
            return list
                .Where(e => e.SessionId != 0 && (e.BootTimeUtc - currentBoot).Duration() <= BootTimeTolerance)
                .ToList();
        }
        catch
        {
            return new List<TrackedSessionEntry>();
        }
    }

    private void SaveEntriesLocked(List<TrackedSessionEntry> entries)
    {
        if (entries.Count == 0)
        {
            DeleteFileSafe();
            return;
        }

        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(_filePath, JsonSerializer.Serialize(entries, JsonOptions));
        }
        catch
        {
            // Non-fatal: tracking is best-effort.
        }
    }

    private void DeleteFileSafe()
    {
        try
        {
            if (File.Exists(_filePath))
                File.Delete(_filePath);
        }
        catch
        {
            // Ignore.
        }
    }

    private sealed record TrackedSessionEntry(uint SessionId, DateTimeOffset BootTimeUtc);
}

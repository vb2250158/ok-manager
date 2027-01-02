using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Maps local timestamps into logical "game days" that roll over at a configurable local hour
/// (default 05:00 PC time), used for grouping run reports by day and deriving today's last run
/// status for each project.
/// </summary>
public static class DailyResetSchedule
{
    public const int DefaultResetHour = 5;

    public static int NormalizeResetHour(int hour) => Math.Clamp(hour, 0, 23);

    /// <summary>
    /// Returns the logical date of <paramref name="timestamp"/> in PC local time when a new day
    /// begins at <paramref name="resetHour"/>:00.
    /// </summary>
    public static DateOnly GetLogicalDate(DateTimeOffset timestamp, int resetHour = DefaultResetHour)
    {
        var hour = NormalizeResetHour(resetHour);
        var shifted = timestamp.ToLocalTime().DateTime.AddHours(-hour);
        return DateOnly.FromDateTime(shifted);
    }

    public static int GetProjectHour(AppState state, string id) =>
        state.Scripts.GetValueOrDefault(id)?.DailyResetHour ?? NormalizeResetHour(state.DailyResetHour);

    public static DateOnly GetProjectDate(AppState state, string id, DateTimeOffset timestamp) =>
        GetLogicalDate(timestamp, GetProjectHour(state, id));

    public static bool SameProjectDay(AppState state, string id, DateTimeOffset first, DateTimeOffset second,
        Func<string, int>? resetHourFor = null)
    {
        var hour = resetHourFor?.Invoke(id) ?? GetProjectHour(state, id);
        return GetLogicalDate(first, hour) == GetLogicalDate(second, hour);
    }

    public static string FormatResetHour(int resetHour) => $"{NormalizeResetHour(resetHour):D2}:00";

    public static string FormatDayHeader(DateOnly logicalDate, DateOnly currentLogicalDate)
    {
        var dow = logicalDate.DayOfWeek switch
        {
            DayOfWeek.Monday => Loc.Get("Date_Mon"),
            DayOfWeek.Tuesday => Loc.Get("Date_Tue"),
            DayOfWeek.Wednesday => Loc.Get("Date_Wed"),
            DayOfWeek.Thursday => Loc.Get("Date_Thu"),
            DayOfWeek.Friday => Loc.Get("Date_Fri"),
            DayOfWeek.Saturday => Loc.Get("Date_Sat"),
            DayOfWeek.Sunday => Loc.Get("Date_Sun"),
            _ => string.Empty
        };

        var datePart = $"{logicalDate:yyyy-MM-dd} ({dow})";
        if (logicalDate == currentLogicalDate)
            return $"{Loc.Get("Date_Today")} · {datePart}";
        if (logicalDate == currentLogicalDate.AddDays(-1))
            return $"{Loc.Get("Date_Yesterday")} · {datePart}";
        return datePart;
    }

    public static Dictionary<string, RunHistoryItem> GetLatestItemPerScriptForDay(
        IEnumerable<RunHistoryEntry> entries, DateTimeOffset now, AppState state, Func<string, int>? resetHourFor = null)
    {
        // A profile can live on disk. Read at most once per project for this history pass.
        var hours = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var latest = new Dictionary<string, RunHistoryItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            // Retain raw legacy timestamps for cards, but never let the last target
            // of a multi-device attempt mask an earlier failure.
            var results = entry.Items.Any(i => i.AttemptId.HasValue) ? QueueAttempt.Results(entry.Items) : entry.Items;
            foreach (var item in results)
            {
                if (string.IsNullOrWhiteSpace(item.ScriptId))
                    continue;

                var itemTime = item.StartedAt != default ? item.StartedAt : entry.StartedAt;
                if (!hours.TryGetValue(item.ScriptId, out var hour))
                    hours[item.ScriptId] = hour = resetHourFor?.Invoke(item.ScriptId) ?? GetProjectHour(state, item.ScriptId);
                if (GetLogicalDate(itemTime, hour) != GetLogicalDate(now, hour))
                    continue;

                if (!latest.TryGetValue(item.ScriptId, out var existing) ||
                    IsNewer(item, existing))
                {
                    latest[item.ScriptId] = item;
                }
            }
        }

        return latest;
    }

    public static Dictionary<string, RunHistoryItem> GetQueueProgress(
        IEnumerable<RunHistoryEntry> entries, DateTimeOffset now, AppState state, Func<string, int>? resetHourFor = null)
    {
        // A locked report may keep an older entry in history. Only newer runs override the snapshot.
        var latest = GetLatestItemPerScriptForDay(entries.Where(e => e.IsQueueRun &&
            (state.ClearedProgressAt is null || e.StartedAt >= state.ClearedProgressAt)), now, state, resetHourFor);
        if (state.ClearedProgressAt is { } cleared)
        {
            foreach (var task in state.ClearedQueueTasks)
            {
                if (!SameProjectDay(state, task.ScriptId, cleared, now, resetHourFor)) continue;
                // Any run after cleanup supersedes the saved marker, even on failure.
                latest.TryAdd(task.ScriptId, new RunHistoryItem
                {
                    ScriptId = task.ScriptId, TaskName = task.TaskName, March7thAccountKey = task.March7thAccountKey,
                    Status = RunHistoryItemStatus.Succeeded
                });
            }
        }
        return latest;
    }

    public static void PreserveQueueProgress(IReadOnlyList<RunHistoryEntry> history, DateTimeOffset now, AppState state,
        Func<string, int>? resetHourFor = null)
    {
        var queued = GetQueueProgress(history, now, state, resetHourFor);
        // Read the prior snapshot before replacing its date, including on repeated cleanups.
        state.ClearedSuccessfulProjects = [.. GroupSchedulePlanner.SuccessfulProjects(
            history, now, state, resetHourFor ?? (id => GetProjectHour(state, id)))];
        state.ClearedAttempts = DailyAttemptPolicy.PreserveCounts(history, state.ClearedAttempts, now);
        state.ClearedQueueTasks = queued.Values
            .Where(item => item.Status == RunHistoryItemStatus.Succeeded)
            .Select(item => new CompletedQueueTask(item.ScriptId, item.TaskName, item.March7thAccountKey))
            .ToList();
        state.ClearedProgressAt = now;
    }

    private static bool IsNewer(RunHistoryItem candidate, RunHistoryItem existing)
    {
        var cmpEnd = candidate.EndedAt.CompareTo(existing.EndedAt);
        if (cmpEnd != 0) return cmpEnd > 0;
        return candidate.StartedAt.CompareTo(existing.StartedAt) > 0;
    }
}

using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public enum ScheduledAvailability { Ready, CheckingUpdate, Busy }

/// <summary>Plans triggered in the same local minute share a queue and cancellation token.</summary>
public sealed record ScheduledBatch(DateTime Slot, IReadOnlyList<ScheduleGroup> Groups)
{
    public string Names => string.Join(" · ", Groups.Select(g => g.Name).Distinct());

    public ScheduledAvailability Availability(DateTime now, bool queueBusy, IEnumerable<ScriptRunState> scripts)
    {
        if (queueBusy) return ScheduledAvailability.Busy;
        var checking = false;
        foreach (var state in scripts)
        {
            if (state == ScriptRunState.CheckingUpdate) checking = true;
            else if (state is not (ScriptRunState.Idle or ScriptRunState.Error)) return ScheduledAvailability.Busy;
        }
        if (!checking) return ScheduledAvailability.Ready;
        // Only a metadata check may yield to another poll in this same minute.
        return now + GroupSchedulePlanner.PollInterval < Slot.AddMinutes(1)
            ? ScheduledAvailability.CheckingUpdate : ScheduledAvailability.Busy;
    }

    internal static bool IsDue(ScheduledRunTime time, DateTime slot) =>
        time.ActiveTimeOfDay == slot.TimeOfDay && time.Days.Contains(slot.DayOfWeek) &&
        time.LastFiredSlot != ScheduledRunPlanner.FormatSlot(slot);

    public IReadOnlyList<PlanFlow> BuildFlows(Func<string, bool> completedToday, Func<string, bool> available)
    {
        var flows = new List<PlanFlow>();
        var claimed = new HashSet<PlannedProject>();
        // For identical timeline tasks, an unconditional run must win over a conditional one.
        foreach (var plan in Groups.OrderBy(g => g.SkipCompleted))
        {
            var rows = new List<IReadOnlyList<PlannedProject>>();
            IEnumerable<PlanTasks> steps = plan.Mode switch
            {
                PlanMode.Sequence => plan.Steps,
                PlanMode.Timeline => plan.ActiveTimes().Where(t => IsDue(t, Slot))
                    .Select(t => t.Tasks),
                _ => plan.ProjectIds.Select(id => new PlanTasks { Projects = { [id] = null } })
            };
            var simultaneous = new List<PlannedProject>();
            foreach (var step in steps)
            {
                var row = new List<PlannedProject>();
                foreach (var (id, option) in step.Projects)
                {
                    if (!available(id) || (plan.SkipCompleted && completedToday(id))) continue;
                    if (plan.Mode == PlanMode.Timeline)
                    {
                        var task = new PlannedProject(id, option);
                        if (claimed.Add(task)) simultaneous.Add(task);
                    }
                    else row.Add(new(id, option));
                }
                if (row.Count > 0) rows.Add(row);
            }
            if (simultaneous.Count > 0) rows.Add(simultaneous);
            if (rows.Count > 0) flows.Add(new(plan.Name, rows, plan.SkipCompleted));
        }
        return flows;
    }

    public HashSet<string> SelectProjects(Func<string, bool> completedToday) =>
        BuildFlows(completedToday, _ => true).SelectMany(flow => flow.Projects)
            .Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public void MarkFired()
    {
        foreach (var time in Groups.SelectMany(g => g.ActiveTimes()).Where(t => IsDue(t, Slot)))
            time.LastFiredSlot = ScheduledRunPlanner.FormatSlot(Slot);
    }
}

public static class GroupSchedulePlanner
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);

    public static ScheduledBatch? FindDue(SchedulingSettings settings, DateTime now)
    {
        // Ticks may arrive seconds late. Never replay an earlier minute after launch or resume.
        var slot = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Kind);
        var due = settings.Groups.Where(plan => plan.ActiveTimes().Any(t => ScheduledBatch.IsDue(t, slot))).ToList();
        return due.Count == 0 ? null : new ScheduledBatch(slot, due);
    }

    public static bool IsFinalSlot(SchedulingSettings settings, DateTime slot) =>
        !settings.ActiveTimes().Any(t => ScheduledRunPlanner.Occurrences(t, slot, slot.Date.AddDays(1).AddTicks(-1)).Any());

    public static bool AllowPower(AppState state, DateTime? slot, DateTime now)
    {
        if (state.QueueStartMode != QueueAutoRunMode.Scheduled) return slot is null;
        var settings = state.Scheduling;
        var times = settings.ActiveTimes().ToList();
        if (slot is not { } fired)
            return !times.Any(t => t.Days.Contains(now.DayOfWeek) && t.TryGetTimeOfDay() is not null);
        // The triggering time may have been disabled or moved while a project was running.
        return fired.Date == now.Date && times.Any(t => t.Days.Contains(fired.DayOfWeek) &&
            t.ActiveTimeOfDay == fired.TimeOfDay) && IsFinalSlot(settings, fired);
    }

    public static HashSet<string> SuccessfulProjects(IEnumerable<RunHistoryEntry> history, DateOnly day, AppState state)
    {
        var completed = SuccessfulProjects(history, day, state.DailyResetHour);
        if (state.ClearedProgressAt is { } cleared &&
            DailyResetSchedule.GetLogicalDate(cleared, state.DailyResetHour) == day)
            completed.UnionWith(state.ClearedSuccessfulProjects);
        return completed;
    }

    public static HashSet<string> SuccessfulProjects(IEnumerable<RunHistoryEntry> history, DateOnly day, int resetHour)
        => SuccessfulAttempts(history).Where(a => DailyResetSchedule.GetLogicalDate(a.Start, resetHour) == day)
            .Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Native once-per-day plans count full queue successes, independently of reward evidence.</summary>
    public static HashSet<string> SuccessfulProjects(IEnumerable<RunHistoryEntry> history, DateTimeOffset now,
        AppState state, Func<string, int> resetHourFor)
    {
        var completed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hours = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Check(string id, DateTimeOffset start)
        {
            if (start == default || start > now || string.IsNullOrWhiteSpace(id) || completed.Contains(id)) return;
            if (!hours.TryGetValue(id, out var hour)) hours[id] = hour = resetHourFor(id);
            if (DailyResetSchedule.GetLogicalDate(start, hour) == DailyResetSchedule.GetLogicalDate(now, hour))
                completed.Add(id);
        }

        foreach (var (id, start) in SuccessfulAttempts(history)) Check(id, start);
        if (state.ClearedProgressAt is { } cleared)
            foreach (var id in state.ClearedSuccessfulProjects) Check(id, cleared);
        return completed;
    }

    private static IEnumerable<(string Id, DateTimeOffset Start)> SuccessfulAttempts(IEnumerable<RunHistoryEntry> history)
    {
        foreach (var entry in history.Where(e => e.IsQueueRun))
        foreach (var result in QueueAttempt.Results(entry.Items))
        {
            if (result.Status == RunHistoryItemStatus.Succeeded)
                yield return (result.ScriptId, result.StartedAt == default ? entry.StartedAt : result.StartedAt);
        }
    }
}

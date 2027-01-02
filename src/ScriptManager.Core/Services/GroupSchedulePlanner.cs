using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public enum ScheduledAvailability { Ready, CheckingUpdate, Busy }

public sealed record ScheduledDispatch(DateTime Slot, string Label, ScheduleDecision Decision,
    IReadOnlyList<PlanFlow> Flows);

/// <summary>
/// Plans started together share a queue and cancellation token. <paramref name="Slot"/> is the latest of
/// their times. Plans that catch up a missed time can each have an earlier one, see <see cref="SlotOf"/>.
/// </summary>
public sealed record ScheduledBatch(DateTime Slot, IReadOnlyList<ScheduleGroup> Groups)
{
    /// <summary>The planned time of each plan, where it can differ from <see cref="Slot"/>.</summary>
    public IReadOnlyDictionary<ScheduleGroup, DateTime>? Slots { get; init; }

    // Keep the original slots live for the next poll or normal catch-up. An explicit
    // stop or an occupied manual queue must consume the full batch as before.
    public ScheduledBatch? WithoutHistory(DateTime now, ScheduledAvailability availability)
    {
        if (availability == ScheduledAvailability.Busy || UsesQueue || !Groups.Any(g => g.SkipCompleted))
            return this;
        var ready = Groups.Where(g => !g.SkipCompleted).ToList();

        // BuildFlows deduplicates equal timeline tasks in a slot, even after a failed
        // attempt. Splitting overlapping plans would lose that guarantee on recovery.
        IEnumerable<(DateTime, PlannedProject)> Keys(ScheduleGroup group)
        {
            if (group.Mode != PlanMode.Timeline) yield break;
            var slot = SlotOf(group);
            foreach (var step in TimelineSteps(group, slot))
            foreach (var (id, option) in step.Projects)
                yield return (slot, new(id, option, step.Targets.GetValueOrDefault(id)));
        }
        var held = Groups.Where(g => g.SkipCompleted).SelectMany(Keys).ToHashSet();
        while (ready.FirstOrDefault(g => Keys(g).Any(held.Contains)) is { } overlap)
        {
            ready.Remove(overlap);
            held.UnionWith(Keys(overlap));
        }
        if (ready.Count == 0) return null;
        return new(ready.Max(SlotOf), ready)
        {
            Slots = ready.ToDictionary(g => g, SlotOf),
            IsCatchUp = ready.Any(g => SlotOf(g).AddMinutes(1) <= now)
        };
    }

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
        // A catch-up has its first chance to poll in the current minute, not the missed one.
        var minute = IsCatchUp ? now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute)) : Slot;
        return now + GroupSchedulePlanner.PollInterval < minute.AddMinutes(1)
            ? ScheduledAvailability.CheckingUpdate : ScheduledAvailability.Busy;
    }

    internal static bool IsDue(ScheduledRunTime time, DateTime slot) =>
        time.ActiveTimeOfDay == slot.TimeOfDay && time.Days.Contains(slot.DayOfWeek) &&
        time.LastFiredSlot != ScheduledRunPlanner.FormatSlot(slot);

    /// <summary>True when at least one plan starts later than its planned minute.</summary>
    public bool IsCatchUp { get; init; }

    /// <summary>Start the queue with its current projects, order and tasks. There are no flows to build.</summary>
    public bool UsesQueue => Groups.Any(plan => plan.UsesQueue);

    public DateTime SlotOf(ScheduleGroup plan) =>
        Slots is not null && Slots.TryGetValue(plan, out var slot) ? slot : Slot;

    public string Names => string.Join(" · ", Groups.Select(g => g.Name).Distinct());

    /// <summary>Plan names with their planned times, for the log and the queue bar.</summary>
    public string Label => string.Join(" / ", Groups.GroupBy(SlotOf).OrderBy(g => g.Key)
        .Select(g => $"{string.Join(" · ", g.Select(p => p.Name).Distinct())} · {g.Key:MM-dd HH:mm}"));

    /// <summary>
    /// Preserve each original time on the dispatch, even when several plans resume together.
    /// An empty result leaves the batch unconsumed for the next update check.
    /// </summary>
    public IReadOnlyList<ScheduledDispatch> Decide(ScheduledAvailability availability,
        Func<DateTime, IReadOnlySet<string>> successful, Func<string, bool> known,
        Func<string, bool>? successfulToday = null, bool hasQueuedProjects = false)
    {
        var decisions = new List<ScheduledDispatch>();
        foreach (var group in Groups.GroupBy(SlotOf).OrderBy(g => g.Key))
        {
            var due = new ScheduledBatch(group.Key, group.ToList()) { Slots = Slots };
            // Simple mode runs the current queue in its own order, without plan success filters.
            var selected = due.UsesQueue ? [] : due.BuildFlows(successful(due.Slot).Contains, known);
            // A removed project with an old success is unavailable, not a new daily success.
            if (due.UsesQueue ? !hasQueuedProjects : selected.Count == 0)
            {
                var eligible = due.UsesQueue ? [] : due.BuildFlows(_ => false, known);
                var skipped = eligible.Count == 0 ? ScheduleDecision.NoProjects :
                    successfulToday is not null && eligible.SelectMany(flow => flow.Projects).Any(p => !successfulToday(p.Id))
                        ? ScheduleDecision.SucceededForPlan : ScheduleDecision.SucceededToday;
                decisions.Add(new(due.Slot, due.Label, skipped, []));
            }
            else if (availability == ScheduledAvailability.CheckingUpdate) return [];
            else if (availability == ScheduledAvailability.Busy)
                decisions.Add(new(due.Slot, due.Label, ScheduleDecision.Busy, []));
            else decisions.Add(new(due.Slot, due.Label, ScheduleDecision.Requested, selected));
        }
        return decisions;
    }

    /// <summary>
    /// What counts as already done. A run caught up after the daily reset belongs to the day it runs on,
    /// and also skips what succeeded on the day it was planned for, as it would have done on time.
    /// </summary>
    public Func<string, DateTime, bool> DoneBy(Func<DateOnly, IReadOnlySet<string>> successful, DateTimeOffset now, AppState state)
    {
        // Cache by logical date, resolving both timestamps with the project's own reset.
        var done = new Dictionary<DateOnly, IReadOnlySet<string>>();
        bool Completed(string id, DateTimeOffset time)
        {
            var day = DailyResetSchedule.GetProjectDate(state, id, time);
            if (!done.TryGetValue(day, out var ids)) done[day] = ids = successful(day);
            return ids.Contains(id);
        }
        return (id, slot) => Completed(id, now) || Completed(id, new DateTimeOffset(slot));
    }

    private static IEnumerable<PlanTasks> TimelineSteps(ScheduleGroup plan, DateTime slot) =>
        plan.ActiveTimes().Where(t => IsDue(t, slot)).Select(t => t.Tasks);

    public IReadOnlyList<PlanFlow> BuildFlows(Func<string, bool> completedToday, Func<string, bool> available) =>
        BuildFlows((id, _) => completedToday(id), available);

    /// <param name="completed">Whether a project already succeeded, given the planned time of its plan.</param>
    public IReadOnlyList<PlanFlow> BuildFlows(Func<string, DateTime, bool> completed, Func<string, bool> available)
    {
        var flows = new List<PlanFlow>();
        // Identical tasks merge only when they were planned for the same minute.
        var claimed = new HashSet<(DateTime Slot, PlannedProject Task)>();
        // For identical timeline tasks, an unconditional run must win over a conditional one.
        foreach (var plan in Groups.OrderBy(g => g.SkipCompleted))
        {
            var slot = SlotOf(plan);
            var rows = new List<IReadOnlyList<PlannedProject>>();
            IEnumerable<PlanTasks> steps = plan.Mode switch
            {
                PlanMode.Sequence => plan.Steps,
                PlanMode.Timeline => TimelineSteps(plan, slot),
                _ => plan.ProjectIds.Select(id => new PlanTasks { Projects = { [id] = null } })
            };
            var simultaneous = new List<PlannedProject>();
            foreach (var step in steps)
            {
                var row = new List<PlannedProject>();
                foreach (var (id, option) in step.Projects)
                {
                    if (!available(id) || (plan.SkipCompleted && completed(id, slot))) continue;
                    var task = new PlannedProject(id, option, step.Targets.GetValueOrDefault(id));
                    if (plan.Mode == PlanMode.Timeline)
                    {
                        if (claimed.Add((slot, task))) simultaneous.Add(task);
                    }
                    else row.Add(task);
                }
                if (row.Count > 0) rows.Add(row);
            }
            if (simultaneous.Count > 0) rows.Add(simultaneous);
            if (rows.Count > 0) flows.Add(new(plan.Name, rows, plan.SkipCompleted)
                { ScheduledSlot = Slots is null ? null : slot });
        }
        return flows;
    }

    public HashSet<string> SelectProjects(Func<string, bool> completedToday) =>
        BuildFlows(completedToday, _ => true).SelectMany(flow => flow.Projects)
            .Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public void MarkFired()
    {
        foreach (var plan in Groups)
        {
            var slot = SlotOf(plan);
            foreach (var time in plan.ActiveTimes().Where(t => IsDue(t, slot)))
                time.LastFiredSlot = ScheduledRunPlanner.FormatSlot(slot);
        }
    }
}

public static class GroupSchedulePlanner
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);

    /// <summary>On the first start with catching up, settle all earlier times. True when state changed.</summary>
    public static bool InitializeCatchUp(SchedulingSettings settings, DateTime now)
    {
        if (ScheduledRunPlanner.TryParseSlot(settings.CatchUpSince) is not null) return false;
        settings.CatchUpSince = ScheduledRunPlanner.FormatSlot(now);
        return true;
    }

    /// <summary>
    /// The plans due in the current minute, together with those whose latest time was missed (after launch
    /// or resume) by no more than <see cref="SchedulingSettings.CatchUpLimit"/>.
    /// </summary>
    public static ScheduledBatch? FindDue(SchedulingSettings settings, DateTime now)
    {
        // Ticks may arrive seconds late, so everything compares whole minutes.
        var minute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Kind);
        var due = new Dictionary<ScheduleGroup, DateTime>();
        foreach (var plan in settings.ActivePlans())
        {
            var isDueNow = plan.ActiveTimes().Any(t => IsDue(settings, plan, t, minute));
            if (isDueNow) due[plan] = minute;
            else if (FindMissed(settings, plan, minute) is { } missed) due[plan] = missed;
        }
        return due.Count == 0 ? null : new ScheduledBatch(due.Values.Max(), due.Keys.ToList())
        {
            Slots = due,
            IsCatchUp = due.Values.Any(slot => slot < minute)
        };
    }

    internal static bool IsDue(SchedulingSettings settings, ScheduleGroup plan, ScheduledRunTime time, DateTime slot) =>
        ScheduledBatch.IsDue(time, slot) &&
        !(plan.UsesQueue && Marks(settings, plan).Contains(ScheduledRunPlanner.FormatSlot(slot)));

    /// <summary>
    /// The latest missed time of a plan. Times up to its last start or edit are settled: a later start
    /// replaces all earlier missed ones, and a time set to a past minute was never due.
    /// </summary>
    private static DateTime? FindMissed(SchedulingSettings settings, ScheduleGroup plan, DateTime minute)
    {
        if (!settings.CatchUpMissed || ScheduledRunPlanner.TryParseSlot(settings.CatchUpSince) is not { } settled)
            return null;
        foreach (var mark in Marks(settings, plan))
        {
            // Ignore a mark from the future, left behind by a clock that was set wrong.
            if (ScheduledRunPlanner.TryParseSlot(mark) is { } fired && fired > settled && fired <= minute)
                settled = fired;
        }

        var earliest = minute - settings.CatchUpLimit;
        var from = settled >= earliest ? settled : earliest.AddTicks(-1);
        return plan.ActiveTimes().SelectMany(t => ScheduledRunPlanner.Occurrences(t, from, minute))
            .Select(slot => (DateTime?)slot).Max();
    }

    /// <summary>
    /// When a plan last started. For the queue the saved plans count too: an older build, which knows no
    /// simple mode, may have run them in the meantime.
    /// </summary>
    private static IEnumerable<string?> Marks(SchedulingSettings settings, ScheduleGroup plan) =>
        (plan.UsesQueue ? plan.Times.Concat(settings.Groups.SelectMany(g => g.Times)) : plan.Times).Select(t => t.LastFiredSlot);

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

    public static HashSet<string> SuccessfulProjects(IEnumerable<RunHistoryEntry> history, DateOnly day, AppState state) =>
        SuccessfulAttempts(history, state).Where(a => DailyResetSchedule.GetProjectDate(state, a.Id, a.Start) == day)
            .Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static HashSet<string> SuccessfulProjects(IEnumerable<RunHistoryEntry> history, DateTimeOffset now, AppState state) =>
        SuccessfulProjects(history, now, state, id => DailyResetSchedule.GetProjectHour(state, id));

    public static HashSet<string> SuccessfulProjects(IEnumerable<RunHistoryEntry> history, DateOnly day, int resetHour)
        => SuccessfulAttempts(history).Where(a => DailyResetSchedule.GetLogicalDate(a.Start, resetHour) == day)
            .Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Native once-per-day plans count full queue successes, independently of reward evidence.</summary>
    public static HashSet<string> SuccessfulProjects(IEnumerable<RunHistoryEntry> history, DateTimeOffset now,
        AppState state, Func<string, int> resetHourFor) =>
        SuccessfulProjects(history, now, state, resetHourFor, null);

    public static HashSet<string> SuccessfulProjects(IEnumerable<RunHistoryEntry> history, DateTimeOffset now,
        AppState state, Func<string, int> resetHourFor, DateTimeOffset? planned)
    {
        var completed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hours = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Check(string id, DateTimeOffset start)
        {
            if (start == default || start > now || string.IsNullOrWhiteSpace(id) || completed.Contains(id)) return;
            if (!hours.TryGetValue(id, out var hour)) hours[id] = hour = resetHourFor(id);
            var day = DailyResetSchedule.GetLogicalDate(start, hour);
            if (day == DailyResetSchedule.GetLogicalDate(now, hour) ||
                planned is { } slot && day == DailyResetSchedule.GetLogicalDate(slot, hour))
                completed.Add(id);
        }

        foreach (var (id, start) in SuccessfulAttempts(history, state)) Check(id, start);
        return completed;
    }

    private static IEnumerable<(string Id, DateTimeOffset Start)> SuccessfulAttempts(IEnumerable<RunHistoryEntry> history, AppState? state = null)
    {
        foreach (var entry in history.Where(e => e.IsQueueRun))
        foreach (var result in QueueAttempt.Results(entry.Items))
        {
            if (result.Status == RunHistoryItemStatus.Succeeded)
                yield return (result.ScriptId, result.StartedAt == default ? entry.StartedAt : result.StartedAt);
        }
        if (state?.ClearedProgressAt is { } cleared)
            foreach (var id in state.ClearedSuccessfulProjects) yield return (id, cleared);
    }
}

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Services;

namespace ScriptManager.Core.Models;

[Flags]
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum QueueEnvironment
{
    None = 0,
    MainDesktop = 1,
    Emulator = 2,
    ChildSession = 4,
    All = MainDesktop | Emulator | ChildSession
}

/// <summary>What to do with this PC once the queue has finished.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PostQueuePowerAction
{
    None,
    Sleep,
    Hibernate,
    Shutdown
}

/// <summary>One clock time at which the queue starts. The page offers every day only; <see cref="Days"/> stays for older state.</summary>
public sealed class ScheduledRunTime
{
    public PlanTasks Tasks { get; set; } = new();
    public string? LastFiredSlot { get; set; }
    public bool Enabled { get; set; } = true;

    /// <summary>Local time of day, "HH:mm".</summary>
    public string Time { get; set; } = "04:30";

    /// <summary>Weekdays the time applies to. Empty means none (the entry never fires).</summary>
    public List<DayOfWeek> Days { get; set; } = AllDays();

    public static List<DayOfWeek> AllDays() => Enum.GetValues<DayOfWeek>().ToList();

    [JsonIgnore]
    public TimeSpan? ActiveTimeOfDay => Enabled && Days is { Count: > 0 } ? TryGetTimeOfDay() : null;

    public TimeSpan? TryGetTimeOfDay()
        => TimeSpan.TryParseExact(Time, @"hh\:mm", CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1)
            ? t
            : null;

    public static string FormatTime(TimeSpan time)
        => new TimeSpan(time.Hours, time.Minutes, 0).ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    public ScheduledRunTime Clone() => new()
    {
        Tasks = Tasks.Clone(),
        LastFiredSlot = LastFiredSlot,
        Enabled = Enabled,
        Time = Time,
        Days = Days?.Distinct().ToList() ?? new()
    };
}

public sealed class PlanTasks
{
    // A null task follows the project card. Otherwise store its stable option key.
    public Dictionary<string, string?> Projects
    {
        get;
        set => field = new(value, StringComparer.OrdinalIgnoreCase);
    } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Where a project runs in this plan, see <see cref="PlanTarget"/>. A project without an entry follows
    /// its card, as do all plans saved before this setting.
    /// </summary>
    public Dictionary<string, string> Targets
    {
        get;
        set => field = new(value, StringComparer.OrdinalIgnoreCase);
    } = new(StringComparer.OrdinalIgnoreCase);

    public bool Remove(string id)
    {
        Targets.Remove(id);
        return Projects.Remove(id);
    }

    public PlanTasks Clone() => new() { Projects = Projects, Targets = Targets };
}

/// <summary>Stable keys of the single place where a planned project runs instead of the targets on its card.</summary>
public static class PlanTarget
{
    public const string MainDesktop = "main";
    public const string ChildSession = "child";
    private const string EmulatorPrefix = "emulator:";

    public static string Emulator(string instanceKey) => EmulatorPrefix + instanceKey;

    public static string? EmulatorKey(string? target) =>
        target?.StartsWith(EmulatorPrefix, StringComparison.Ordinal) == true ? target[EmulatorPrefix.Length..] : null;
}

public enum PlanMode { Legacy, Timeline, Sequence }

public sealed class ScheduleGroup
{
    public bool Enabled { get; set; } = true;
    public PlanMode Mode { get; set; }
    public List<PlanTasks> Steps { get; set; } = [];
    // Keep the inactive editor intact when switching between a timeline and a sequence.
    public List<ScheduledRunTime> InactiveTimes { get; set; } = [];

    /// <summary>Runs the queue as it is at that moment instead of tasks of its own. Built at run time, never saved.</summary>
    [JsonIgnore]
    public bool UsesQueue { get; init; }

    public IEnumerable<ScheduledRunTime> ActiveTimes() => Times.Where(t =>
        Enabled && t.ActiveTimeOfDay.HasValue && (UsesQueue || Mode switch
        {
            PlanMode.Timeline => t.Tasks.Projects.Count > 0,
            PlanMode.Sequence => Steps.Any(step => step.Projects.Count > 0),
            _ => ProjectIds.Count > 0
        }));

    /// <summary>Whether this plan already runs that task of a project at <paramref name="time"/>.</summary>
    internal bool Covers(ScheduledRunTime time, string id, string? task) => UsesQueue || (Mode switch
    {
        PlanMode.Timeline => [time.Tasks],
        PlanMode.Sequence => Steps,
        _ => ProjectIds.Select(project => new PlanTasks { Projects = { [project] = null } })
    }).Any(tasks => tasks.Projects.TryGetValue(id, out var option) && (option is null || option == task));

    public void Upgrade()
    {
        if (Mode != PlanMode.Legacy) return;
        Mode = PlanMode.Sequence;
        foreach (var id in ProjectIds.Distinct(StringComparer.OrdinalIgnoreCase))
            Steps.Add(new PlanTasks { Projects = { [id] = null } });
        ProjectIds.Clear();
    }

    public string Name { get; set; } = string.Empty;
    public List<string> ProjectIds { get; set; } = [];
    public List<ScheduledRunTime> Times { get; set; } = [];
    public bool SkipCompleted { get; set; } = true;

    public ScheduleGroup Clone() => new()
    {
        UsesQueue = UsesQueue,
        InactiveTimes = InactiveTimes.Select(t => t.Clone()).ToList(),
        Enabled = Enabled, Mode = Mode, Steps = Steps.Select(step => step.Clone()).ToList(),
        Name = Name, SkipCompleted = SkipCompleted,
        // Only legacy plans use the ID list. A missing list must not erase active steps or times.
        ProjectIds = Mode is PlanMode.Timeline or PlanMode.Sequence ? [.. ProjectIds ?? []] : [.. ProjectIds],
        Times = Times.Select(t => t.Clone()).ToList()
    };
}

/// <summary>Timed queue runs, waking the PC for them, and the power action after a queue.</summary>
public sealed class SchedulingSettings
{
    /// <summary>
    /// Run <see cref="Groups"/> instead of the queue at <see cref="SimpleTime"/>. Off for everyone until
    /// they switch it on, whatever plans they already have.
    /// </summary>
    public bool AdvancedMode { get; set; }

    /// <summary>
    /// When simple mode starts the queue. Null before the first start with this setting. An empty
    /// <see cref="ScheduledRunTime.Time"/> means that the user still has to choose one.
    /// </summary>
    public ScheduledRunTime? SimpleTime { get; set; }

    /// <summary>The plans of the advanced mode. Kept, but never run, while it is off.</summary>
    public List<ScheduleGroup> Groups { get; set; } = [];

    /// <summary>What the current mode may start. Everything that runs or wakes the PC goes through here.</summary>
    public IEnumerable<ScheduleGroup> ActivePlans() =>
        AdvancedMode ? Groups :
        SimpleTime is { } time ? [new ScheduleGroup { UsesQueue = true, Name = Loc.Get("Queue_Title"), Times = [time] }] : [];

    public IEnumerable<ScheduledRunTime> ActiveTimes() =>
        ActivePlans().SelectMany(g => g.ActiveTimes());

    /// <summary>
    /// On the first start with simple mode, take over the time of the earlier schedule if there is exactly one.
    /// Call before <see cref="MigrateLegacyTimes"/>. True when state changed.
    /// </summary>
    /// <param name="queue">The task of each queued project.</param>
    public bool InitializeSimpleTime(IReadOnlyDictionary<string, string> queue, DateTime now)
    {
        if (SimpleTime is not null) return false;
        SimpleTime = FindSingleTime(queue);
        // The queue may differ from what a plan would have run, so never make up for a time before the update.
        if (!AdvancedMode) CatchUpSince = ScheduledRunPlanner.FormatSlot(now);
        return true;
    }

    private ScheduledRunTime FindSingleTime(IReadOnlyDictionary<string, string> queue)
    {
        // The flat schedule of older versions always ran the queue.
        var plans = Groups.Append(new ScheduleGroup { UsesQueue = true, Times = Times }).ToList();
        var active = plans.SelectMany(plan => plan.ActiveTimes().Select(time => (Plan: plan, Time: time))).ToList();
        var found = active.Count > 0 ? active : plans.SelectMany(plan => plan.Times
            .Where(time => time.TryGetTimeOfDay().HasValue && time.Days is { Count: > 0 })
            .Select(time => (Plan: plan, Time: time))).ToList();
        if (found.Select(f => (f.Time.TryGetTimeOfDay(), string.Join(',', f.Time.Days.Distinct().Order()))).Distinct().Count() != 1)
            return new ScheduledRunTime { Enabled = false, Time = string.Empty };

        var single = found[0].Time.Clone();
        single.Tasks = new();
        single.LastFiredSlot = found.Select(f => f.Time.LastFiredSlot ?? (f.Plan.UsesQueue ? LastFiredSlot : null))
            .Max(StringComparer.Ordinal);
        // Stay on only if the queue holds nothing that was not already planned for this time.
        single.Enabled = active.Any(a => a.Plan.UsesQueue) || (active.Count > 0 && queue.Count > 0 &&
            queue.All(item => active.Any(a => a.Plan.Covers(a.Time, item.Key, item.Value))));
        return single;
    }

    /// <summary>The user picked a time for the queue.</summary>
    public void SetSimpleTime(TimeSpan time, DateTime now)
    {
        SimpleTime ??= new();
        SimpleTime.Time = ScheduledRunTime.FormatTime(time);
        if (SimpleTime.Days is not { Count: > 0 }) SimpleTime.Days = ScheduledRunTime.AllDays();
        SimpleTime.Enabled = true;
        // A time already past today must not start at once.
        SimpleTime.LastFiredSlot = ScheduledRunPlanner.FormatSlot(now);
    }

    /// <summary>The user switched scheduled runs on. False when they have to choose a time first.</summary>
    public bool EnableSimpleTime(DateTime now)
    {
        var time = SimpleTime?.TryGetTimeOfDay();
        // Saved plans with several times leave open which one is meant. Everyone else starts with the usual default.
        if (time is null && Groups.Any(g => g.Times.Count + g.InactiveTimes.Count > 0)) return false;
        SetSimpleTime(time ?? DefaultSimpleTime, now);
        return true;
    }

    /// <summary>The user switched the mode. Times of the other mode that already passed stay settled.</summary>
    public void SetAdvancedMode(bool value, DateTime now)
    {
        AdvancedMode = value;
        CatchUpSince = ScheduledRunPlanner.FormatSlot(now);
        foreach (var time in ActiveTimes()) time.LastFiredSlot = CatchUpSince;
    }

    private static readonly TimeSpan DefaultSimpleTime = new(4, 30, 0);

    public void MigrateLegacyTimes(IEnumerable<string> queuedIds, string name)
    {
        if (Times.Count == 0) return;
        foreach (var time in Times) time.LastFiredSlot ??= LastFiredSlot;
        Groups.Add(new ScheduleGroup { Name = name, ProjectIds = queuedIds.ToList(), Times = Times });
        Times = [];
        LastFiredSlot = null;
    }

    public const int DefaultCatchUpHours = 12;
    public const int MaxCatchUpHours = 24;

    /// <summary>Start a run missed while the app was closed or the PC was off or asleep.</summary>
    public bool CatchUpMissed { get; set; } = true;

    /// <summary>How many hours after its time a missed run may still start.</summary>
    public int CatchUpHours { get; set; } = DefaultCatchUpHours;

    /// <summary>
    /// Times up to this local minute are never caught up. Set on the first start with this feature and
    /// whenever its settings change. Null means that nothing may be caught up yet.
    /// </summary>
    public string? CatchUpSince { get; set; }

    [JsonIgnore]
    public TimeSpan CatchUpLimit => CatchUpMissed
        ? TimeSpan.FromHours(Math.Clamp(CatchUpHours, 1, MaxCatchUpHours))
        : TimeSpan.Zero;

    // Legacy flat schedule, migrated with its queue membership when the app loads.
    public List<ScheduledRunTime> Times { get; set; } = new();

    public bool RemoveSuccessfulQueueEntries { get; set; }
    public bool ParallelExecution { get; set; }
    public QueueEnvironment ParallelEnvironments { get; set; } = QueueEnvironment.All;

    [JsonIgnore]
    public QueueEnvironment ActiveParallelEnvironments =>
        ParallelExecution && IsValidSelection(ParallelEnvironments) ? ParallelEnvironments : QueueEnvironment.None;

    public static bool IsValidSelection(QueueEnvironment selection) =>
        selection is QueueEnvironment.All
            or (QueueEnvironment.MainDesktop | QueueEnvironment.Emulator)
            or (QueueEnvironment.MainDesktop | QueueEnvironment.ChildSession)
            or (QueueEnvironment.Emulator | QueueEnvironment.ChildSession);

    /// <summary>Wake this PC from sleep or hibernation shortly before each scheduled run.</summary>
    public bool WakeToRun { get; set; }

    /// <summary>Minutes before a scheduled run to wake the PC.</summary>
    public int WakeLeadMinutes { get; set; } = 2;

    public PostQueuePowerAction PowerAction { get; set; } = PostQueuePowerAction.None;

    /// <summary>Apply <see cref="PowerAction"/> only to queues started automatically (by a schedule or on start-up).</summary>
    public bool PowerActionOnlyAfterAutoRun { get; set; }

    /// <summary>Seconds the user has to cancel the power action.</summary>
    public int PowerActionCountdownSeconds { get; set; } = 60;

    /// <summary>Exit the app automatically when a queue run completes with no failures.</summary>
    public bool ExitAppOnQueueSuccess { get; set; }

    /// <summary>Keep the PC and display from sleeping while the queue runs.</summary>
    public bool KeepAwakeWhileRunning { get; set; } = true;

    /// <summary>The last scheduled slot that fired, "yyyy-MM-ddTHH:mm" local time, so a slot never runs twice.</summary>
    public string? LastFiredSlot { get; set; }

    /// <summary>Schedule settings saved by a newer version, written back unchanged.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }

    public SchedulingSettings Clone() => new()
    {
        AdvancedMode = AdvancedMode,
        SimpleTime = SimpleTime?.Clone(),
        Groups = Groups?.Select(g => g.Clone()).ToList() ?? [],
        Times = Times?.Select(t => t.Clone()).ToList() ?? new(),
        CatchUpMissed = CatchUpMissed,
        CatchUpHours = CatchUpHours,
        CatchUpSince = CatchUpSince,
        RemoveSuccessfulQueueEntries = RemoveSuccessfulQueueEntries,
        ParallelExecution = ParallelExecution,
        ParallelEnvironments = ParallelEnvironments,
        WakeToRun = WakeToRun,
        WakeLeadMinutes = WakeLeadMinutes,
        PowerAction = PowerAction,
        PowerActionOnlyAfterAutoRun = PowerActionOnlyAfterAutoRun,
        PowerActionCountdownSeconds = PowerActionCountdownSeconds,
        ExitAppOnQueueSuccess = ExitAppOnQueueSuccess,
        KeepAwakeWhileRunning = KeepAwakeWhileRunning,
        LastFiredSlot = LastFiredSlot,
        UnknownFields = UnknownFields is null ? null : new(UnknownFields)
    };

    public bool ShouldStartPowerCountdown(bool isAutomatic, bool wasCancelled, int ranItemCount) =>
        !wasCancelled && ranItemCount > 0 && PowerAction != PostQueuePowerAction.None &&
        (isAutomatic || !PowerActionOnlyAfterAutoRun);

    /// <summary>Returns true when the app should exit after a queue run finishes.</summary>
    public bool ShouldExitAppAfterQueue(bool wasCancelled, bool anyFailed, int ranItemCount, bool powerActionScheduled) =>
        ExitAppOnQueueSuccess && !wasCancelled && !anyFailed && ranItemCount > 0 && !powerActionScheduled;
}

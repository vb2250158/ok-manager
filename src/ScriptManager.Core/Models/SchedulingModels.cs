using System.Globalization;
using System.Text.Json.Serialization;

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
    public PlanTasks Clone() => new() { Projects = Projects };
}

public enum PlanMode { Legacy, Timeline, Sequence }

public sealed class ScheduleGroup
{
    public bool Enabled { get; set; } = true;
    public PlanMode Mode { get; set; }
    public List<PlanTasks> Steps { get; set; } = [];
    // Keep the inactive editor intact when switching between a timeline and a sequence.
    public List<ScheduledRunTime> InactiveTimes { get; set; } = [];

    public IEnumerable<ScheduledRunTime> ActiveTimes() => Times.Where(t =>
        Enabled && t.ActiveTimeOfDay.HasValue && (Mode switch
        {
            PlanMode.Timeline => t.Tasks.Projects.Count > 0,
            PlanMode.Sequence => Steps.Any(step => step.Projects.Count > 0),
            _ => ProjectIds.Count > 0
        }));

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
    public List<ScheduleGroup> Groups { get; set; } = [];

    public IEnumerable<ScheduledRunTime> ActiveTimes() =>
        Groups.SelectMany(g => g.ActiveTimes());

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

    public SchedulingSettings Clone() => new()
    {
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
        LastFiredSlot = LastFiredSlot
    };

    public bool ShouldStartPowerCountdown(bool isAutomatic, bool wasCancelled, int ranItemCount) =>
        !wasCancelled && ranItemCount > 0 && PowerAction != PostQueuePowerAction.None &&
        (isAutomatic || !PowerActionOnlyAfterAutoRun);

    /// <summary>Returns true when the app should exit after a queue run finishes.</summary>
    public bool ShouldExitAppAfterQueue(bool wasCancelled, bool anyFailed, int ranItemCount, bool powerActionScheduled) =>
        ExitAppOnQueueSuccess && !wasCancelled && !anyFailed && ranItemCount > 0 && !powerActionScheduled;
}

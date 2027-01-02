using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScriptManager.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ScriptRunState
{
    Idle,
    CheckingUpdate,
    Installing,
    Running,
    Stopping,
    Uninstalling,
    Error
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum QueueAutoRunMode
{
    Never,
    ImmediateOnStart,
    After15MinutesOnStart,
    After1HourOnStart,
    After15MinutesIdle,
    Scheduled
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CloseWindowAction
{
    Ask,
    MinimizeToTray,
    Exit
}

/// <summary>No arguments, remote URL, branch name or executable input. Only the managed updater sets this.</summary>
public sealed record GitRepair(string Source, string Previous, string Applied,
    bool Submodules, bool Dependencies, bool EnvironmentTouched)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ModuleUpdateStarted { get; init; }

    [JsonIgnore]
    public bool Valid => Digest(Source) && Digest(Previous) && Digest(Applied) &&
                         !string.Equals(Previous, Applied, StringComparison.OrdinalIgnoreCase) &&
                         (Submodules || Dependencies) && (!EnvironmentTouched || Dependencies) &&
                         (!ModuleUpdateStarted || Submodules);

    private static bool Digest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
}

public sealed class InstalledScriptState
{
    public string ScriptId { get; set; } = string.Empty;
    public string? InstalledVersion { get; set; }
    public DateTimeOffset? InstalledAtUtc { get; set; }
    public string? InstalledAssetName { get; set; }
    public ExecutionSessionMode? PreferredSessionMode { get; set; }

    /// <summary>
    /// For hybrid projects supporting both PC desktop and emulator targets, whether the desktop
    /// target is selected. Null uses the manifest default (<see cref="ScriptManifest.DesktopTargetEnabledByDefault"/>).
    /// </summary>
    public bool? DesktopTargetEnabled { get; set; }

    /// <summary>
    /// Emulator instance keys (<see cref="EmulatorInstanceInfo.InstanceKey"/>) selected to run
    /// in sequence for projects with <see cref="ScriptManifest.SupportsEmulator"/>.
    /// </summary>
    public List<string> SelectedEmulatorInstanceKeys { get; set; } = new();

    /// <summary>
    /// Same selection as RunTask when queued. Null means not in the queue.
    /// </summary>
    public string? QueueTask { get; set; }

    /// <summary>Task class, March 7th task ID, "instance:name" or empty for the default workflow.</summary>
    public string? RunTask { get; set; }

    /// <summary>Display name for the selected task before opening the March 7th task list.</summary>
    public string? March7thTaskLabel { get; set; }

    /// <summary>Null for automatic selection, "current", "all", or an M7A UID.</summary>
    public string? March7thAccount { get; set; }

    /// <summary>Game resolution (WIDTHxHEIGHT) to resize to before an ok-script task; null = do not resize.</summary>
    public string? QueueResize { get; set; }

    /// <summary>
    /// Queue run timeout preset in minutes for this project: null = default (60 min), 0 = no limit.
    /// When exceeded the script's process tree is terminated and the queue moves on to the next project.
    /// </summary>
    public int? QueueTimeoutMinutes { get; set; }

    /// <summary>Local hour for daily status and scheduled successes. Null inherits the claim profile, then the global reset.</summary>
    public int? DailyResetHour
    {
        get;
        set => field = value is >= 0 and <= 23 ? value : null;
    }

    /// <summary>When true, check for and apply updates for this project automatically before a task or queue run.</summary>
    public bool AutoUpdateBeforeQueue { get; set; }

    /// <summary>Source the user chose when adding the project (null = the manifest's first source).</summary>
    public DownloadSourceType? SourceType { get; set; }

    /// <summary>Folder of an existing install when <see cref="SourceType"/> is Local.</summary>
    public string? LocalDirectory { get; set; }

    /// <summary>report.html of the project's latest run.</summary>
    public string? LastReportPath { get; set; }
}

public sealed class AppState : IJsonOnDeserialized
{
    public string ThemePreference { get; set; } = "Default";
    public string LanguagePreference { get; set; } = "System";
    public int ChildSessionWidth { get; set; } = 1920;
    public int ChildSessionHeight { get; set; } = 1080;
    public bool ChildSessionMatchPrimary { get; set; }

    /// <summary>Show the Child Session preview through direct view whenever the agent runs.</summary>
    public bool ChildSessionDirectView { get; set; } = true;

    /// <summary>Show the Child Session's frame rate in the preview's title bar.</summary>
    public bool ChildSessionShowFps { get; set; }

    /// <summary>Full paths of the user's logon tasks to keep from starting while a child session logs on.</summary>
    public List<string> ChildSessionBlockedTasks { get; set; } = new();

    /// <summary>Start OK-Manager automatically when the computer starts (never in a child session).</summary>
    public bool AutoStartWithWindows { get; set; } = true;

    /// <summary>Check GitHub for a newer OK-Manager when the app starts.</summary>
    public bool AutoCheckAppUpdate { get; set; } = true;

    // Keep the existing JSON layout so older builds can still read the file. A timed
    // schedule always takes precedence over a legacy start-up or idle trigger.
    public QueueAutoRunMode QueueAutoRunMode { get; set; } = QueueAutoRunMode.Never;

    [JsonIgnore]
    public QueueAutoRunMode QueueStartMode =>
        Scheduling.Times.Any(t => t.ActiveTimeOfDay.HasValue) ||
        // Before the plan editor, grouped schedules ran independently of the startup mode.
        Scheduling.Groups.Any(g => g.Mode == PlanMode.Legacy && g.ActiveTimes().Any())
        ? QueueAutoRunMode.Scheduled : QueueAutoRunMode;

    public IEnumerable<ScheduledRunTime> ActiveSchedule() =>
        QueueStartMode == QueueAutoRunMode.Scheduled ? Scheduling.ActiveTimes() : [];

    /// <summary>Use the same queue snapshot for the startup editor and the pre-launch wake check.</summary>
    public Dictionary<string, string> QueuedTasks()
    {
        var queue = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in AddedProjectIds)
            if (Scripts.GetValueOrDefault(id)?.QueueTask is { } task) queue.TryAdd(id, task);
        return queue;
    }

    void IJsonOnDeserialized.OnDeserialized()
    {
        Scheduling ??= new SchedulingSettings();
        Scheduling.Times ??= [];

        // Missing legacy fields have defaults, but null entries cannot be migrated or run.
        static bool InvalidTimes(List<ScheduledRunTime>? times) =>
            times is null || times.Any(t => t?.Tasks is null);
        if (InvalidTimes(Scheduling.Times) || Scheduling.SimpleTime is { Tasks: null } ||
            Scheduling.Groups is null ||
            Scheduling.Groups.Any(g => g is null || g.Steps is null || g.Steps.Any(step => step is null) ||
                (g.Mode == PlanMode.Legacy && (g.ProjectIds is null || g.ProjectIds.Any(id => id is null))) ||
                InvalidTimes(g.Times) || InvalidTimes(g.InactiveTimes)))
            throw new JsonException("Invalid schedule entry.");

        if (Scheduling.Times.Any(t => t.ActiveTimeOfDay.HasValue))
            QueueAutoRunMode = QueueAutoRunMode.Never;
    }

    /// <summary>Logical date (yyyy-MM-dd, respecting DailyResetHour) when the queue was last auto-run.</summary>
    public string? LastAutoQueueRunLogicalDate { get; set; }

    /// <summary>Logical date (yyyy-MM-dd, respecting DailyResetHour) when a queue run last completed without cancellation.</summary>
    public string? LastCompletedQueueLogicalDate { get; set; }

    /// <summary>
    /// Logical date (yyyy-MM-dd, respecting DailyResetHour) when the app was exited after a queue
    /// completed that day; causes Windows auto-start on the same logical day to exit immediately.
    /// </summary>
    public string? LastExitedAfterQueueLogicalDate { get; set; }

    /// <summary>Legacy "shut down after the queue" switch; read once and moved into <see cref="Scheduling"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShutdownAfterQueue { get; set; }

    /// <summary>Timed queue runs, waking the PC for them, and what to do after the queue.</summary>
    public SchedulingSettings Scheduling { get; set; } = new();

    /// <summary>What to do when the user clicks the main window close button.</summary>
    public CloseWindowAction CloseWindowAction { get; set; } = CloseWindowAction.Ask;

    /// <summary>Screenshot every run and write a report focused on stuck screens and errors.</summary>
    public bool RunReportEnabled { get; set; } = true;
    public bool ExtendReportRetention { get; set; }
    [JsonIgnore] public int ReportRetentionDays => ExtendReportRetention ? 90 : 7;

    public DateTimeOffset? ClearedProgressAt { get; set; }
    // Daily plans remember any complete success, even if a later attempt failed.
    public List<string> ClearedSuccessfulProjects { get; set; } = [];
    public List<CompletedQueueTask> ClearedQueueTasks { get; set; } = [];
    public List<ClearedAttempt> ClearedAttempts { get; set; } = [];


    /// <summary>Seconds between run report screenshots.</summary>
    public int RunReportIntervalSeconds { get; set; } = 15;

    /// <summary>Minutes without screen change (or log output) before a run is flagged as stuck.</summary>
    public int RunReportStuckMinutes { get; set; } = 5;

    /// <summary>PC local hour (0-23) at which the logical day refreshes for reports and daily project status. Default 5 (05:00).</summary>
    public int DailyResetHour { get; set; } = 5;

    /// <summary>
    /// GPU every supported game is set to in Windows' per-app graphics preferences: "" leaves them alone,
    /// otherwise a <see cref="Services.GameGpuPreferenceService"/> mode ("auto", "high", "power", "adapter:…").
    /// </summary>
    public string GameGpuPreference { get; set; } = string.Empty;

    /// <summary>The run report settings to use now; null when reports are off.</summary>
    public RunMonitorOptions? GetRunMonitorOptions() => RunReportEnabled
        ? new RunMonitorOptions(
            TimeSpan.FromSeconds(Math.Clamp(RunReportIntervalSeconds, 3, 600)),
            TimeSpan.FromMinutes(Math.Clamp(RunReportStuckMinutes, 1, 120)),
            RetentionDays: ReportRetentionDays,
            SaveReplay: true,
            KeepAllFrames: true)
        : null;

    /// <summary>OK-Manager version of the previous start, to announce an update once. Null on first run.</summary>
    public string? LastRunVersion { get; set; }
    public Dictionary<string, InstalledScriptState> Scripts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    // Cards can share, move or stop referring to a checkout. Its repair history belongs
    // to that checkout alone, including while the last card is removed and re-added.
    private readonly Dictionary<string, GitRepair> _gitRepairs = new(StringComparer.Ordinal);

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, GitRepair>? PendingGitRepairs
    {
        get => _gitRepairs.Count == 0 ? null : _gitRepairs;
        private set
        {
            _gitRepairs.Clear();
            if (value is null) return;
            foreach (var (key, repair) in value)
                if (repair is { Valid: true } && key == repair.Source)
                    _gitRepairs[key] = repair;
        }
    }

    public void RememberGitRepair(GitRepair repair)
    {
        if (repair.Valid) _gitRepairs[repair.Source] = repair;
    }

    public bool ForgetGitRepair(GitRepair repaired) =>
        _gitRepairs.TryGetValue(repaired.Source, out var current) && current == repaired &&
        _gitRepairs.Remove(repaired.Source);

    /// <summary>Ids of the catalog projects the user has added, in display order. Empty on first run.</summary>
    public List<string> AddedProjectIds { get; set; } = new();

    /// <summary>Prevent startup discovery from restoring projects explicitly removed by the user.</summary>
    public List<string> IgnoredDiscoveryIds { get; set; } = new();

    public void RemoveCatalogProject(string id)
    {
        AddedProjectIds.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
        Scripts.Remove(id);
        if (!IgnoredDiscoveryIds.Contains(id, StringComparer.OrdinalIgnoreCase))
            IgnoredDiscoveryIds.Add(id);
    }

    /// <summary>The user's own scripts added as projects; their ids are in <see cref="AddedProjectIds"/> too.</summary>
    public List<CustomProjectDefinition> CustomProjects { get; set; } = new();

    /// <summary>
    /// MirrorChyan CDK entered by the user. One key works for every MirrorChyan project.
    /// Stored only in the local, git-ignored state.json.
    /// </summary>
    public string? MirrorChyanCdk { get; set; }

    public bool UpdateProxyEnabled { get; set; }
    public string UpdateProxyAddress { get; set; } = ScriptManager.Core.Services.UpdateProxy.DefaultAddress;

    /// <summary>Hide the emulator window after OK-Manager launches it (currently MuMu 12).</summary>
    public bool AutoHideEmulatorWindow { get; set; }

    /// <summary>Push channels and when to notify after runs.</summary>
    public NotificationSettings Notification { get; set; } = new();

    /// <summary>Settings saved by a newer version, written back unchanged so running an older build does not lose them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? UnknownFields { get; set; }

    public void CopyFrom(AppState source)
    {
        UnknownFields = source.UnknownFields is null ? null : new(source.UnknownFields);
        ThemePreference = source.ThemePreference;
        LanguagePreference = string.IsNullOrWhiteSpace(source.LanguagePreference) ? "System" : source.LanguagePreference;
        ChildSessionWidth = source.ChildSessionWidth;
        ChildSessionHeight = source.ChildSessionHeight;
        ChildSessionMatchPrimary = source.ChildSessionMatchPrimary;
        ChildSessionDirectView = source.ChildSessionDirectView;
        ChildSessionShowFps = source.ChildSessionShowFps;
        ChildSessionBlockedTasks = source.ChildSessionBlockedTasks ?? new();
        AutoStartWithWindows = source.AutoStartWithWindows;
        AutoCheckAppUpdate = source.AutoCheckAppUpdate;
        QueueAutoRunMode = source.QueueAutoRunMode;
        LastAutoQueueRunLogicalDate = source.LastAutoQueueRunLogicalDate;
        LastCompletedQueueLogicalDate = source.LastCompletedQueueLogicalDate;
        LastExitedAfterQueueLogicalDate = source.LastExitedAfterQueueLogicalDate;
        Scheduling = source.Scheduling?.Clone() ?? new SchedulingSettings();
        if (source.ShutdownAfterQueue && Scheduling.PowerAction == PostQueuePowerAction.None)
            Scheduling.PowerAction = PostQueuePowerAction.Shutdown;
        ShutdownAfterQueue = false;
        CloseWindowAction = source.CloseWindowAction;
        RunReportEnabled = source.RunReportEnabled;
        ExtendReportRetention = source.ExtendReportRetention;
        ClearedProgressAt = source.ClearedProgressAt;
        ClearedSuccessfulProjects = [.. source.ClearedSuccessfulProjects];
        ClearedQueueTasks = [.. source.ClearedQueueTasks];
        ClearedAttempts = [.. source.ClearedAttempts ?? []];
        RunReportIntervalSeconds = source.RunReportIntervalSeconds;
        RunReportStuckMinutes = source.RunReportStuckMinutes;
        DailyResetHour = Math.Clamp(source.DailyResetHour, 0, 23);
        GameGpuPreference = source.GameGpuPreference ?? string.Empty;
        LastRunVersion = source.LastRunVersion;
        MirrorChyanCdk = source.MirrorChyanCdk;
        UpdateProxyEnabled = source.UpdateProxyEnabled;
        UpdateProxyAddress = source.UpdateProxyAddress;
        AutoHideEmulatorWindow = source.AutoHideEmulatorWindow;
        Notification = source.Notification?.Clone() ?? new NotificationSettings();

        PendingGitRepairs = source.PendingGitRepairs;
        Scripts.Clear();
        foreach (var kv in source.Scripts)
            Scripts[kv.Key] = kv.Value;

        AddedProjectIds.Clear();
        AddedProjectIds.AddRange(source.AddedProjectIds);
        IgnoredDiscoveryIds = source.IgnoredDiscoveryIds?.ToList() ?? [];

        CustomProjects.Clear();
        if (source.CustomProjects is not null)
            CustomProjects.AddRange(source.CustomProjects.Select(p => p.Clone()));
    }
}

/// <summary>A script the user added from their own file. Saved in state.json, so app updates keep it.</summary>
public sealed class CustomProjectDefinition
{
    /// <summary>"custom-" followed by 8 hex digits, so it never clashes with a catalog id.</summary>
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional user notes shown on the project card to distinguish multiple custom scripts.</summary>
    public string? Notes { get; set; }

    /// <summary>Full path of the .exe, .bat, .cmd, .ps1 or .py file to run.</summary>
    public string ScriptPath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;

    /// <summary>Folder to run in; empty uses the script's own folder.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>Game process to track, like a built-in project's <c>gameWindow.process</c>, e.g. "StarRail.exe".</summary>
    public string? GameProcess { get; set; }

    /// <summary>Optional game window title substrings separated by '|'.</summary>
    public string? GameTitle { get; set; }

    /// <summary>Regular expression for scripts that never exit: a matching output line ends the queue run.</summary>
    public string? CompletionPattern { get; set; }

    /// <summary>Optional regular expression: a matching output line stops the queue run and marks it failed.</summary>
    public string? FailurePattern { get; set; }

    /// <summary>Optional stdout/stderr encoding name (e.g. "utf-8", "gbk"); null uses default (.py → utf-8, others → system).</summary>
    public string? OutputEncoding { get; set; }

    /// <summary>Icon taken from the program, saved as PNG; null shows the first letter of the name.</summary>
    public string? IconPath { get; set; }

    public CustomProjectDefinition Clone() => (CustomProjectDefinition)MemberwiseClone();
}

public sealed class ReleaseInfo
{
    public string TagName { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public DateTimeOffset? PublishedAt { get; init; }
    public string? HtmlUrl { get; init; }
    public string AssetName { get; init; } = string.Empty;
    public string AssetDownloadUrl { get; init; } = string.Empty;
    public long AssetSizeBytes { get; init; }
    public bool IsPrerelease { get; init; }

    /// <summary>Expected SHA-256 of the package (hex), verified after download when present.</summary>
    public string? Sha256 { get; init; }

    /// <summary>
    /// True for a MirrorChyan incremental package: only the files changed since the installed
    /// version, plus a changes.json listing deletions. It may only be applied over that version.
    /// </summary>
    [JsonIgnore]
    public bool IsIncremental { get; init; }

    /// <summary>
    /// The download source that produced this release when resolved dynamically (e.g. for a Local install).
    /// </summary>
    [JsonIgnore]
    public DownloadSource? ResolvedSource { get; set; }

    /// <summary>
    /// UTC timestamp when this release's download URL was fetched (used to avoid reusing expired Mirror酱 links).
    /// </summary>
    [JsonIgnore]
    public DateTimeOffset? FetchedAtUtc { get; init; }
}

public sealed record InstallProgressReport(
    string Stage,
    double Percentage,
    long BytesTransferred = 0,
    long TotalBytes = 0,
    string? Detail = null,
    bool IsDownloading = false);

/// <summary>Minimal queue marker retained after deleting reports. No paths, logs or screenshots.</summary>
public sealed record CompletedQueueTask(string ScriptId, string? TaskName, string? March7thAccountKey);

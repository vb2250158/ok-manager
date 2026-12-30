using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.App.ViewModels;

public sealed record PowerActionOption(PostQueuePowerAction Action, string Label)
{
    public override string ToString() => Label;
}

public sealed record NumberChoice(int Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Scheduling page: when the queue starts by itself (set times, on start-up, when idle), waking the PC
/// for scheduled runs, and what to do with the PC after the queue.
/// </summary>
public partial class SchedulingViewModel : ViewModelBase
{
    private readonly StateStoreService _stateStore;
    private readonly AppState _appState;
    private readonly DispatcherTimer _commitTimer;
    private readonly PowerCapabilities _capabilities = SystemPowerService.GetCapabilities();
    private bool _isLoading;

    public SchedulingViewModel(StateStoreService stateStore, AppState appState, PowerCountdownViewModel countdown)
    {
        _stateStore = stateStore;
        _appState = appState;
        Countdown = countdown;
        _commitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _commitTimer.Tick += async (_, _) =>
        {
            _commitTimer.Stop();
            await SaveSettingsAsync(scheduleChanged: true);
        };

        _autoRunOptions = BuildAutoRunOptions();
        _selectedAutoRunOption = _autoRunOptions[0];
        _powerActions = BuildPowerActions();
        _selectedPowerAction = _powerActions[0];
        _wakeLeadOptions = BuildWakeLeadOptions();
        _selectedWakeLead = _wakeLeadOptions[1];
        _catchUpOptions = BuildCatchUpOptions();
        _selectedCatchUp = _catchUpOptions[SchedulingSettings.DefaultCatchUpHours - 1];
        _countdownOptions = BuildCountdownOptions();
        _selectedCountdown = _countdownOptions[1];
        ApplyLoadedState();
    }

    public PowerCountdownViewModel Countdown { get; }
    public QueueViewModel? Queue { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPlan))]
    private ScheduleGroupViewModel? _selectedPlan;
    public bool HasPlan => SelectedPlan is not null;
    public Func<ScheduleGroup, Task>? RunPlan { get; set; }

    [RelayCommand]
    private async Task StartPlanAsync()
    {
        if (SelectedPlan is not { IsTimeline: false } plan || RunPlan is null) return;
        await RunFromQueueAsync(plan);
    }

    public async Task RunFromQueueAsync(ScheduleGroupViewModel plan, TimeSpan? time = null)
    {
        if (!AdvancedMode || !Groups.Contains(plan) || RunPlan is null || Queue is { IsQueueRunning: true } or { IsSingleRunActive: true }) return;
        var run = plan.ManualRun(time);
        await SaveNowAsync();
        await RunPlan(run);
    }

    public bool DailyRunEnabled => AutoRunMode == QueueAutoRunMode.Scheduled;

    // ---- Simple and advanced mode ----

    /// <summary>Shows and runs the saved plans instead of the one daily time of the queue.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSimpleSchedule), nameof(Subtitle), nameof(CatchUpDescription))]
    private bool _advancedMode;

    /// <summary>The daily start time of the queue. Null while the user still has to choose one.</summary>
    [ObservableProperty]
    private TimeSpan? _simpleTime;

    /// <summary>The first load took over an earlier schedule, so the state needs saving.</summary>
    public bool StateMigrated { get; private set; }

    public bool ShowSimpleSchedule => !AdvancedMode && DailyRunEnabled;
    public string Subtitle => Loc.Get(AdvancedMode ? "Sched_Subtitle" : "Sched_SimpleSubtitle");
    public string CatchUpDescription => Loc.Get(AdvancedMode ? "Sched_CatchUpDesc" : "Sched_SimpleCatchUpDesc");

    /// <summary>A time was taken over, but its plan was off or the queue holds something else.</summary>
    public bool IsSimpleTimePaused => ShowSimpleSchedule && SimpleTime.HasValue && _appState.Scheduling.SimpleTime is { Enabled: false };
    public string EnableSimpleTimeText => Loc.Format("Sched_SimpleEnable", SimpleTime is { } time ? ScheduledRunTime.FormatTime(time) : "");

    public bool HasKeptPlans => !AdvancedMode && Groups.Count > 0;
    public string KeptPlansText => Loc.Format("Sched_KeptPlans", Groups.Count);

    async partial void OnAdvancedModeChanged(bool value)
    {
        if (_isLoading) return;
        _commitTimer.Stop();
        _appState.Scheduling.SetAdvancedMode(value, DateTime.Now);
        RefreshMembers();
        await SaveSettingsAsync(scheduleChanged: true);
    }

    partial void OnSimpleTimeChanged(TimeSpan? value)
    {
        if (_isLoading || value == _appState.Scheduling.SimpleTime?.TryGetTimeOfDay()) return;
        if (value is null) { LoadSimpleTime(); return; }
        _appState.Scheduling.SetSimpleTime(value.Value, DateTime.Now);
        ScheduleCommit();
    }

    private void LoadSimpleTime() => SimpleTime = _appState.Scheduling.SimpleTime?.TryGetTimeOfDay();

    [RelayCommand]
    private async Task EnableSimpleTimeAsync()
    {
        if (!_appState.Scheduling.EnableSimpleTime(DateTime.Now)) return;
        LoadSimpleTime();
        await SaveSettingsAsync(scheduleChanged: true);
    }

    private void ScheduleCommit()
    {
        if (_isLoading) return;
        RefreshOverview();
        _commitTimer.Stop();
        _commitTimer.Start();
    }

    public ObservableCollection<ScheduleGroupViewModel> Groups { get; } = [];
    public Func<IEnumerable<ScriptItemViewModel>> Projects { get; set; } = () => [];
    public Func<string, string, string, Task<bool>>? ConfirmRemoval { get; set; }

    public void ForgetProject(string id)
    {
        var removed = 0;
        foreach (var group in _appState.Scheduling.Groups)
            foreach (var tasks in group.Steps.Concat(group.Times.Concat(group.InactiveTimes).Select(t => t.Tasks)))
                if (tasks.Projects.Remove(id)) removed++;
        if (removed > 0) { RefreshMembers(); ScheduleCommit(); }
    }

    public void RefreshMembers()
    {
        foreach (var group in Groups) group.RefreshMembers(Projects());
        RefreshOverview();
    }

    [RelayCommand]
    private void AddGroup()
    {
        var n = Groups.Count + 1;
        while (Groups.Any(g => g.Name == Loc.Format("Sched_GroupName", n))) n++;
        var model = new ScheduleGroup { Name = Loc.Format("Sched_GroupName", n), Mode = PlanMode.Timeline, SkipCompleted = false };
        _appState.Scheduling.Groups.Add(model);
        var group = new ScheduleGroupViewModel(model, ScheduleCommit);
        group.RefreshMembers(Projects());
        Groups.Add(group);
        SelectedPlan = group;
        group.AddTimeCommand.Execute(null);
    }

    [RelayCommand]
    private async Task RemoveGroupAsync(ScheduleGroupViewModel? group)
    {
        if (group is null) return;
        if (ConfirmRemoval is not null && !await ConfirmRemoval(Loc.Get("Sched_RemoveGroup"),
                Loc.Format("Sched_ConfirmRemove", group.Name), Loc.Get("Custom_Remove"))) return;
        Groups.Remove(group);
        SelectedPlan = Groups.FirstOrDefault();
        _appState.Scheduling.Groups.Remove(group.Model);
        ScheduleCommit();
    }

    /// <summary>Set by the main view model: how many projects the queue holds.</summary>
    public Func<int>? QueuedCountProvider { get; set; }

    // ---- Start-up & idle ----

    [ObservableProperty]
    private bool _autoStartWithWindows;

    [ObservableProperty]
    private string _autoStartError = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<QueueAutoRunOption> _autoRunOptions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DailyRunEnabled), nameof(ShowSimpleSchedule))]
    [NotifyPropertyChangedFor(nameof(ShowShutdownWakeWarning))]
    [NotifyPropertyChangedFor(nameof(StartRuleHint))]
    private QueueAutoRunOption _selectedAutoRunOption;

    public string StartRuleHint => AutoRunMode switch
    {
        QueueAutoRunMode.Scheduled when ScheduledRunPlanner.NextRun(_appState.ActiveSchedule(), DateTime.Now) is { } next =>
            Loc.Format("Sched_TimesDesc", next.AddMinutes(-SelectedWakeLead.Value).ToString("HH:mm"), next.ToString("HH:mm"), MissedHint),
        QueueAutoRunMode.Scheduled => AdvancedMode ? Loc.Format("Sched_GroupHelp", MissedHint) : MissedHint,
        QueueAutoRunMode.Never => Loc.Get("Sched_NoTimesHint"),
        _ => Loc.Get("Sched_AutoRunDesc")
    };

    private string MissedHint => _appState.Scheduling.CatchUpMissed
        ? Loc.Format("Sched_MissedCaughtUp", (int)_appState.Scheduling.CatchUpLimit.TotalHours)
        : Loc.Get("Sched_MissedSkipped");

    // ---- Missed times (shown below the times of the selected plan or the queue) ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartRuleHint))]
    private bool _catchUpMissed;

    [ObservableProperty]
    private IReadOnlyList<NumberChoice> _catchUpOptions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartRuleHint))]
    private NumberChoice _selectedCatchUp;

    public QueueAutoRunMode AutoRunMode => SelectedAutoRunOption?.Mode ?? QueueAutoRunMode.Never;

    // ---- Wake ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWakeTimerWarning))]
    [NotifyPropertyChangedFor(nameof(ShowShutdownWakeWarning))]
    private bool _wakeToRun;

    [ObservableProperty]
    private IReadOnlyList<NumberChoice> _wakeLeadOptions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartRuleHint))]
    private NumberChoice _selectedWakeLead;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowWakeTimerWarning))]
    private WakeTimerState _wakeTimerState = WakeTimerState.Unknown;

    [ObservableProperty]
    private string _wakeError = string.Empty;

    public bool ShowWakeTimerWarning => WakeToRun && WakeTimerState is WakeTimerState.Disabled or WakeTimerState.ImportantOnly;

    public bool IsWakeTimersOk => WakeTimerState == WakeTimerState.Enabled;

    public string WakeTimerStatusText => WakeTimerState switch
    {
        WakeTimerState.Enabled => Loc.Get("Sched_WakeTimersOn"),
        WakeTimerState.Disabled => Loc.Get("Sched_WakeTimersOff"),
        WakeTimerState.ImportantOnly => Loc.Get("Sched_WakeTimersImportant"),
        _ => Loc.Get("Sched_WakeTimersUnknown")
    };

    [ObservableProperty]
    private bool _removeSuccessfulQueueEntries;

    async partial void OnRemoveSuccessfulQueueEntriesChanged(bool value)
    {
        if (_isLoading) return;
        _appState.Scheduling.RemoveSuccessfulQueueEntries = value;
        await SaveSettingsAsync();
    }

    [ObservableProperty]
    private bool _parallelExecution;

    private QueueEnvironment _parallelEnvironments = QueueEnvironment.All;

    public bool ParallelMainDesktop
    {
        get => _parallelEnvironments.HasFlag(QueueEnvironment.MainDesktop);
        set => SetParallelEnvironment(QueueEnvironment.MainDesktop, value);
    }

    public bool ParallelEmulator
    {
        get => _parallelEnvironments.HasFlag(QueueEnvironment.Emulator);
        set => SetParallelEnvironment(QueueEnvironment.Emulator, value);
    }

    public bool ParallelChildSession
    {
        get => _parallelEnvironments.HasFlag(QueueEnvironment.ChildSession);
        set => SetParallelEnvironment(QueueEnvironment.ChildSession, value);
    }

    public bool CanToggleMainDesktop => !ParallelMainDesktop || _parallelEnvironments == QueueEnvironment.All;
    public bool CanToggleEmulator => !ParallelEmulator || _parallelEnvironments == QueueEnvironment.All;
    public bool CanToggleChildSession => !ParallelChildSession || _parallelEnvironments == QueueEnvironment.All;

    private void UpdateParallelEnvironments(QueueEnvironment selection)
    {
        _parallelEnvironments = selection;
        OnPropertyChanged(nameof(ParallelMainDesktop));
        OnPropertyChanged(nameof(ParallelEmulator));
        OnPropertyChanged(nameof(ParallelChildSession));
        OnPropertyChanged(nameof(CanToggleMainDesktop));
        OnPropertyChanged(nameof(CanToggleEmulator));
        OnPropertyChanged(nameof(CanToggleChildSession));
    }

    private async void SetParallelEnvironment(QueueEnvironment environment, bool enabled)
    {
        var selection = enabled ? _parallelEnvironments | environment : _parallelEnvironments & ~environment;
        if (_isLoading || selection == _parallelEnvironments || !SchedulingSettings.IsValidSelection(selection)) return;
        UpdateParallelEnvironments(selection);
        _appState.Scheduling.ParallelEnvironments = selection;
        await SaveSettingsAsync();
    }

    async partial void OnParallelExecutionChanged(bool value)
    {
        if (_isLoading) return;
        _appState.Scheduling.ParallelExecution = value;
        _appState.Scheduling.ParallelEnvironments = _parallelEnvironments;
        await SaveSettingsAsync();
    }

    // ---- After the queue ----

    [ObservableProperty]
    private IReadOnlyList<PowerActionOption> _powerActions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPowerAction))]
    [NotifyPropertyChangedFor(nameof(PowerActionHint))]
    [NotifyPropertyChangedFor(nameof(HasPowerActionHint))]
    [NotifyPropertyChangedFor(nameof(ShowShutdownWakeWarning))]
    private PowerActionOption _selectedPowerAction;

    [ObservableProperty]
    private bool _powerActionOnlyAfterAutoRun;

    [ObservableProperty]
    private IReadOnlyList<NumberChoice> _countdownOptions;

    [ObservableProperty]
    private NumberChoice _selectedCountdown;

    [ObservableProperty]
    private bool _exitAppOnQueueSuccess;

    [ObservableProperty]
    private bool _keepAwakeWhileRunning;

    public bool HasPowerAction => SelectedPowerAction.Action != PostQueuePowerAction.None;

    public bool ShowShutdownWakeWarning => DailyRunEnabled && WakeToRun && SelectedPowerAction.Action is PostQueuePowerAction.Shutdown;

    public string PowerActionHint => SelectedPowerAction.Action switch
    {
        PostQueuePowerAction.Sleep when !_capabilities.CanSleep => Loc.Get("Sched_HintSleepUnavailable"),
        PostQueuePowerAction.Sleep when _capabilities.IsModernStandby => Loc.Get("Sched_HintModernStandby"),
        PostQueuePowerAction.Sleep => Loc.Get("Sched_HintSleep"),
        PostQueuePowerAction.Hibernate when !_capabilities.CanHibernate => Loc.Get("Sched_HintHibernateUnavailable"),
        PostQueuePowerAction.Hibernate => Loc.Get("Sched_HintHibernate"),
        PostQueuePowerAction.Shutdown => Loc.Get("Sched_HintShutdown"),
        _ => string.Empty
    };

    public bool HasPowerActionHint => !string.IsNullOrEmpty(PowerActionHint);

    // ---- Overview ----

    [ObservableProperty]
    private bool _hasNextRun;

    [ObservableProperty]
    private string _nextRunText = string.Empty;

    [ObservableProperty]
    private string _nextRunRelativeText = string.Empty;

    [ObservableProperty]
    private string _nextRunDetailText = string.Empty;

    [ObservableProperty]
    private string _overviewWarning = string.Empty;


    /// <summary>One line for the queue bar: the next timed run and the action after it.</summary>
    [ObservableProperty]
    private string _summaryText = string.Empty;

    // ---- Events to the main view model ----

    public event Func<bool, Task<(bool Success, string? ErrorMessage)>>? AutoStartChanged;
    public event Action<QueueAutoRunMode>? AutoRunModeChanged;

    /// <summary>Scheduled times or wake settings changed and were saved: the wake task needs syncing.</summary>
    public event Action? ScheduleChanged;

    public event Action<PostQueuePowerAction>? PowerActionChanged;

    private static IReadOnlyList<QueueAutoRunOption> BuildAutoRunOptions() => new[]
    {
        new QueueAutoRunOption(QueueAutoRunMode.Never, Loc.Get("Queue_AutoRun_Never")),
        new QueueAutoRunOption(QueueAutoRunMode.Scheduled, Loc.Get("Sched_TimesTitle")),
        new QueueAutoRunOption(QueueAutoRunMode.ImmediateOnStart, Loc.Format("Queue_AutoRun_Immediate", Loc.AppName)),
        new QueueAutoRunOption(QueueAutoRunMode.After15MinutesOnStart, Loc.Format("Queue_AutoRun_After15Min", Loc.AppName)),
        new QueueAutoRunOption(QueueAutoRunMode.After1HourOnStart, Loc.Format("Queue_AutoRun_After1Hour", Loc.AppName)),
        new QueueAutoRunOption(QueueAutoRunMode.After15MinutesIdle, Loc.Get("Queue_AutoRun_After15MinIdle"))
    };

    private static IReadOnlyList<PowerActionOption> BuildPowerActions() =>
        new[]
        {
            PostQueuePowerAction.None, PostQueuePowerAction.Sleep, PostQueuePowerAction.Hibernate,
            PostQueuePowerAction.Shutdown
        }.Select(a => new PowerActionOption(a, PowerCountdownViewModel.ActionName(a))).ToArray();

    private static IReadOnlyList<NumberChoice> BuildWakeLeadOptions() =>
        ScheduledRunPlanner.WakeLeadMinuteOptions
            .Select(m => new NumberChoice(m, Loc.Format("Sched_MinutesBefore", m)))
            .ToArray();

    private static IReadOnlyList<NumberChoice> BuildCatchUpOptions() =>
        Enumerable.Range(1, SchedulingSettings.MaxCatchUpHours)
            .Select(h => new NumberChoice(h, h == 1 ? Loc.Get("Sched_CatchUpHour") : Loc.Format("Sched_CatchUpHours", h)))
            .ToArray();

    private static IReadOnlyList<NumberChoice> BuildCountdownOptions() => new[]
    {
        new NumberChoice(30, Loc.Format("Sched_Seconds", 30)),
        new NumberChoice(60, Loc.Format("Sched_Seconds", 60)),
        new NumberChoice(120, Loc.Format("Sched_Minutes", 2)),
        new NumberChoice(300, Loc.Format("Sched_Minutes", 5))
    };

    private static T Closest<T>(IReadOnlyList<T> options, int value, Func<T, int> key)
        => options.OrderBy(o => Math.Abs(key(o) - value)).First();

    /// <summary>Rebuilds the page from <see cref="AppState"/> (after the async startup load).</summary>
    public void ApplyLoadedState()
    {
        _isLoading = true;
        try
        {
            var s = _appState.Scheduling;
            AutoStartWithWindows = _appState.AutoStartWithWindows;
            var mode = _appState.QueueStartMode;
            SelectedAutoRunOption = AutoRunOptions.FirstOrDefault(o => o.Mode == mode) ?? AutoRunOptions[0];
            WakeToRun = s.WakeToRun;
            RemoveSuccessfulQueueEntries = s.RemoveSuccessfulQueueEntries;
            ParallelExecution = s.ActiveParallelEnvironments != QueueEnvironment.None;
            UpdateParallelEnvironments(SchedulingSettings.IsValidSelection(s.ParallelEnvironments)
                ? s.ParallelEnvironments : QueueEnvironment.All);
            SelectedWakeLead = Closest(WakeLeadOptions, s.WakeLeadMinutes, o => o.Value);
            CatchUpMissed = s.CatchUpMissed;
            SelectedCatchUp = Closest(CatchUpOptions, s.CatchUpHours, o => o.Value);
            SelectedPowerAction = PowerActions.FirstOrDefault(o => o.Action == s.PowerAction) ?? PowerActions[0];
            PowerActionOnlyAfterAutoRun = s.PowerActionOnlyAfterAutoRun;
            SelectedCountdown = Closest(CountdownOptions, s.PowerActionCountdownSeconds, o => o.Value);
            ExitAppOnQueueSuccess = s.ExitAppOnQueueSuccess;
            KeepAwakeWhileRunning = s.KeepAwakeWhileRunning;

            _appState.QueueAutoRunMode = mode;
            var queue = _appState.QueuedTasks();
            StateMigrated |= s.InitializeSimpleTime(queue, DateTime.Now);
            s.MigrateLegacyTimes(queue.Keys, Loc.Get("Sched_DefaultGroup"));
            AdvancedMode = s.AdvancedMode;
            LoadSimpleTime();
            Groups.Clear();
            foreach (var model in s.Groups)
                Groups.Add(new ScheduleGroupViewModel(model, ScheduleCommit));
            SelectedPlan = Groups.FirstOrDefault();
            RefreshMembers();
        }
        finally
        {
            _isLoading = false;
        }
        RefreshOverview();
    }

    public void RefreshLocalization()
    {
        _isLoading = true;
        try
        {
            var mode = AutoRunMode;
            var action = SelectedPowerAction.Action;
            var lead = SelectedWakeLead.Value;
            var countdown = SelectedCountdown.Value;
            var catchUp = SelectedCatchUp.Value;
            CatchUpOptions = BuildCatchUpOptions();
            SelectedCatchUp = CatchUpOptions.First(o => o.Value == catchUp);
            AutoRunOptions = BuildAutoRunOptions();
            SelectedAutoRunOption = AutoRunOptions.First(o => o.Mode == mode);
            PowerActions = BuildPowerActions();
            SelectedPowerAction = PowerActions.First(o => o.Action == action);
            WakeLeadOptions = BuildWakeLeadOptions();
            SelectedWakeLead = WakeLeadOptions.First(o => o.Value == lead);
            CountdownOptions = BuildCountdownOptions();
            SelectedCountdown = CountdownOptions.First(o => o.Value == countdown);
        }
        finally
        {
            _isLoading = false;
        }

        OnPropertyChanged(nameof(WakeTimerStatusText));
        OnPropertyChanged(nameof(PowerActionHint));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(CatchUpDescription));
        Countdown.RefreshLocalization();
        RefreshMembers();
    }

    /// <summary>Re-reads the power plan's wake timer setting (cheap; called when the page opens).</summary>
    public void RefreshWakeTimerState()
    {
        try
        {
            var (ac, _) = WakeTimerPolicy.Read();
            WakeTimerState = ac;
        }
        catch
        {
            WakeTimerState = WakeTimerState.Unknown;
        }
        OnPropertyChanged(nameof(WakeTimerStatusText));
        OnPropertyChanged(nameof(IsWakeTimersOk));
        RefreshOverview();
    }

    /// <summary>Updates the "next run" card and the queue bar summary.</summary>
    public void RefreshOverview()
    {
        OnPropertyChanged(nameof(StartRuleHint));
        OnPropertyChanged(nameof(IsSimpleTimePaused));
        OnPropertyChanged(nameof(EnableSimpleTimeText));
        OnPropertyChanged(nameof(HasKeptPlans));
        OnPropertyChanged(nameof(KeptPlansText));
        var now = DateTime.Now;
        var settings = _appState.Scheduling;
        var next = DailyRunEnabled ? ScheduledRunPlanner.NextRun(settings.ActiveTimes(), now) : null;
        var action = PowerActionOnlyAfterAutoRun && AutoRunMode == QueueAutoRunMode.Never
            ? PostQueuePowerAction.None : SelectedPowerAction.Action;
        var afterQueue = action == PostQueuePowerAction.None
            ? Loc.Get("Sched_DetailThenNothing")
            : Loc.Format("Sched_DetailThen", PowerCountdownViewModel.ActionName(action));

        string summary;
        HasNextRun = next is not null;
        if (next is { } n)
        {
            NextRunText = $"{DayLabel(n.Date, now.Date)} {n:HH:mm}";
            NextRunRelativeText = RelativeText(n - now);

            if (AdvancedMode)
            {
                var names = settings.Groups.Where(g => ScheduledRunPlanner.NextRun(g.ActiveTimes(), now) == n)
                    .Select(g => g.Name).Where(name => name.Length > 0);
                NextRunText += " · " + string.Join(" / ", names);
            }
            if (!GroupSchedulePlanner.IsFinalSlot(settings, n))
            {
                action = PostQueuePowerAction.None;
                afterQueue = Loc.Get("Sched_DetailThenNothing");
            }
            var parts = new List<string>();
            if (WakeToRun)
                parts.Add(Loc.Format("Sched_DetailWakeAt", n.AddMinutes(-SelectedWakeLead.Value).ToString("HH:mm")));
            parts.Add(afterQueue);
            NextRunDetailText = string.Join(" · ", parts);
            summary = Loc.Format("Sched_QueueSummaryNext", NextRunText);
        }
        else
        {
            NextRunText = ShowSimpleSchedule ? Loc.Get("Sched_QueueSummaryManual") : SelectedAutoRunOption.Label;
            NextRunRelativeText = string.Empty;
            NextRunDetailText = afterQueue;
            summary = AutoRunMode == QueueAutoRunMode.Never || ShowSimpleSchedule
                ? Loc.Get("Sched_QueueSummaryManual")
                : Loc.Format("Sched_QueueSummaryAuto", NextRunText);
        }
        SummaryText = action == PostQueuePowerAction.None ? summary : summary + " · " + afterQueue;

        var anyAutomatic = AutoRunMode != QueueAutoRunMode.Never;
        var queued = QueuedCountProvider?.Invoke() ?? 1;
        OverviewWarning = DailyRunEnabled && next is null
            ? Loc.Get(AdvancedMode ? "Plan_NoActive"
                : IsSimpleTimePaused ? "Sched_SimplePaused"
                : HasKeptPlans ? "Sched_SimpleAmbiguous" : "Sched_SimpleChoose")
            : anyAutomatic && (next is null || !AdvancedMode) && queued == 0
            ? Loc.Get("Sched_WarnQueueEmpty")
            : next is not null && WakeToRun && WakeTimerState is WakeTimerState.Disabled or WakeTimerState.ImportantOnly
                ? Loc.Get("Sched_WarnWakeTimersOff")
                : string.Empty;
    }

    private static string DayLabel(DateTime day, DateTime today)
    {
        if (day == today) return Loc.Get("Sched_Today");
        if (day == today.AddDays(1)) return Loc.Get("Sched_Tomorrow");
        return Loc.Get($"Sched_DayLong_{day.DayOfWeek}");
    }

    private static string RelativeText(TimeSpan span)
    {
        var minutes = (int)Math.Ceiling(span.TotalMinutes);
        if (minutes <= 1) return Loc.Get("Sched_InUnderMinute");
        if (minutes < 60) return Loc.Format("Sched_InMinutes", minutes);
        var days = minutes / (60 * 24);
        var hours = minutes / 60 % 24;
        var mins = minutes % 60;
        return days > 0
            ? Loc.Format("Sched_InDaysHours", days, hours)
            : Loc.Format("Sched_InHoursMinutes", hours, mins);
    }

    [RelayCommand]
    private void EnableWakeTimers()
    {
        WakeError = string.Empty;
        var (ok, error) = WakeTimerPolicy.Enable();
        if (!ok) WakeError = Loc.Format("Sched_WakeTimersEnableFailed", error ?? string.Empty);
        RefreshWakeTimerState();
    }

    /// <summary>Saves pending time edits now (on page leave and app exit).</summary>
    public async Task SaveNowAsync()
    {
        if (!_commitTimer.IsEnabled) return;
        _commitTimer.Stop();
        await SaveSettingsAsync(scheduleChanged: true);
    }

    private async Task SaveSettingsAsync(bool scheduleChanged = false)
    {
        await _stateStore.SaveAsync(_appState);
        RefreshOverview();
        if (scheduleChanged) ScheduleChanged?.Invoke();
    }

    async partial void OnAutoStartWithWindowsChanged(bool value)
    {
        OnPropertyChanged(nameof(PowerActionHint));
        OnPropertyChanged(nameof(HasPowerActionHint));
        if (_isLoading || _appState.AutoStartWithWindows == value) return;
        AutoStartError = string.Empty;
        _appState.AutoStartWithWindows = value;
        await SaveSettingsAsync();
        if (AutoStartChanged is not null)
        {
            var (success, error) = await AutoStartChanged(value);
            if (!success && !string.IsNullOrWhiteSpace(error))
                AutoStartError = Loc.Format("Settings_AutoStartSyncFailed", error);
        }
    }

    async partial void OnSelectedAutoRunOptionChanged(QueueAutoRunOption value)
    {
        if (_isLoading || value is null) return;
        var wasScheduled = _appState.QueueStartMode == QueueAutoRunMode.Scheduled;
        _commitTimer.Stop();
        _appState.QueueAutoRunMode = value.Mode;
        if (ShowSimpleSchedule && !wasScheduled)
        {
            _appState.Scheduling.EnableSimpleTime(DateTime.Now);
            LoadSimpleTime();
        }
        if (DailyRunEnabled && !wasScheduled)
            foreach (var time in _appState.ActiveSchedule())
                time.LastFiredSlot = ScheduledRunPlanner.FormatSlot(DateTime.Now);
        RefreshOverview();
        AutoRunModeChanged?.Invoke(value.Mode);
        await SaveSettingsAsync(scheduleChanged: wasScheduled || DailyRunEnabled);
    }

    async partial void OnWakeToRunChanged(bool value)
    {
        if (_isLoading) return;
        _appState.Scheduling.WakeToRun = value;
        if (value) RefreshWakeTimerState();
        await SaveSettingsAsync(scheduleChanged: true);
    }

    async partial void OnSelectedWakeLeadChanged(NumberChoice value)
    {
        if (_isLoading || value is null) return;
        _appState.Scheduling.WakeLeadMinutes = value.Value;
        await SaveSettingsAsync(scheduleChanged: true);
    }

    async partial void OnCatchUpMissedChanged(bool value)
    {
        if (_isLoading) return;
        _appState.Scheduling.CatchUpMissed = value;
        await SaveCatchUpAsync();
    }

    async partial void OnSelectedCatchUpChanged(NumberChoice value)
    {
        if (_isLoading || value is null) return;
        _appState.Scheduling.CatchUpHours = value.Value;
        await SaveCatchUpAsync();
    }

    private Task SaveCatchUpAsync()
    {
        // A wider limit applies from now on. It must not start an older missed time at once.
        _appState.Scheduling.CatchUpSince = ScheduledRunPlanner.FormatSlot(DateTime.Now);
        return SaveSettingsAsync();
    }

    async partial void OnSelectedPowerActionChanged(PowerActionOption value)
    {
        if (_isLoading || value is null) return;
        _appState.Scheduling.PowerAction = value.Action;
        PowerActionChanged?.Invoke(value.Action);
        await SaveSettingsAsync();
    }

    async partial void OnPowerActionOnlyAfterAutoRunChanged(bool value)
    {
        if (_isLoading) return;
        _appState.Scheduling.PowerActionOnlyAfterAutoRun = value;
        await SaveSettingsAsync();
    }

    async partial void OnSelectedCountdownChanged(NumberChoice value)
    {
        if (_isLoading || value is null) return;
        _appState.Scheduling.PowerActionCountdownSeconds = value.Value;
        await SaveSettingsAsync();
    }

    async partial void OnExitAppOnQueueSuccessChanged(bool value)
    {
        if (_isLoading) return;
        _appState.Scheduling.ExitAppOnQueueSuccess = value;
        await SaveSettingsAsync();
    }

    async partial void OnKeepAwakeWhileRunningChanged(bool value)
    {
        if (_isLoading) return;
        _appState.Scheduling.KeepAwakeWhileRunning = value;
        await SaveSettingsAsync();
    }
}

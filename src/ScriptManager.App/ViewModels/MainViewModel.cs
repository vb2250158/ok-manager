using Avalonia;
using Avalonia.Styling;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.App.Services;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Core.Services.Notifications;
using ScriptManager.Core.Services.RunAdapters;
using ScriptManager.Win32;

namespace ScriptManager.App.ViewModels;

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly LogHubService _logHub;
    private readonly GitHubReleaseService _gitHubReleaseService;
    private readonly MirrorChyanService _mirrorChyanService;
    private readonly ReleaseResolverService _releaseService;
    private readonly GitCheckoutService _gitCheckoutService;
    private readonly IQueueInstallProcess _gitInstallProcess = new QueueInstallProcess();
    private readonly PyAppifyUpdateService _pyAppifyService;
    private readonly InstallerService _installerService;
    private readonly MainDesktopScriptRunner _mainRunner;
    private readonly ChildSessionPipeHost _pipeHost;
    private readonly ChildSessionEnvironmentService _childEnvService;
    private readonly RdpChildSessionHost _rdpHost;
    private readonly ChildSessionController _childController;
    private readonly ChildSessionScriptRunner _childRunner;
    private readonly ScriptExecutionCoordinator _coordinator;
    private readonly AppUpdateService _appUpdateService;
    private readonly EmulatorDiscoveryService _emulatorDiscovery;
    private readonly EmulatorManagerService _emulatorManager;
    private readonly InstalledAppDiscoveryService _appDiscovery;
    private readonly GameDiscoveryService _gameDiscovery;
    private readonly RunHistoryStoreService _runHistoryStore;
    private readonly NotificationService _notificationService;
    private readonly ScriptRunAdapterRegistry _runAdapters = new();
    private readonly WindowsStartupService _windowsStartupService = new();
    private readonly WakeTaskService _wakeTaskService = new();
    private readonly SemaphoreSlim _wakeSyncGate = new(1, 1);
    private readonly ChildSessionSystemSupport _childSystemSupport;
    private readonly DateTimeOffset _appStartedAt = DateTimeOffset.Now;

    private CancellationTokenSource? _queueCts;
    private LogHubService.ScheduledRun? _activeScheduledLog;
    private long _queueGeneration;
    private HashSet<string>? _activeQueueVisitedIds;

    /// <summary>Set while RunQueueAsync runs a single project from its card's Run button.</summary>
    private ScriptItemViewModel? _runOnly;
    private DispatcherTimer? _dayRolloverTimer;
    private DispatcherTimer? _autoRunTimer;
    private DateTimeOffset _lastDayCheck;
    private bool _allowOnStartAutoRun = true;
    private bool _isAutoRunCheckActive;
    /// <summary>Set while started plans still prepare and cannot take in further ones.</summary>
    private object? _startingPlans;
    private KeepAwakeHold? _queueKeepAwake;
    private KeepAwakeHold? _preRunKeepAwake;
    private readonly ScheduledQueueHandoff _scheduleHandoff;
    private long _planGeneration;
    private Action<IReadOnlyList<PlanFlow>, DateTime, string>? _appendPlans;
    private readonly List<RunHistoryEntry> _pendingQueueHistory = [];
    private IReadOnlyList<RunHistoryEntry> _history = [];
    private DateTime? _countdownSlot;
    private Task? _initializeTask;
    private Task _historyReady = Task.CompletedTask;
    private Task<ManifestLoadResult>? _manifestLoadTask;
    private bool _manifestsApplied;
    private bool _hasPromptedChildSessionRepair;
    private bool _disposed;

    public AppPaths Paths { get; }
    public ManifestService ManifestService { get; }
    public StateStoreService StateStore { get; }
    public AppState AppState { get; }

    public ScriptsViewModel ScriptsVm { get; }
    public QueueViewModel QueueVm { get; }
    public ReportsViewModel ReportsVm { get; }
    public LogsViewModel LogsVm { get; }
    public ChildSessionViewModel ChildSessionVm { get; }
    public EmulatorViewModel EmulatorVm { get; }
    public SettingsViewModel SettingsVm { get; }
    public NotificationsViewModel NotificationsVm { get; }
    public SchedulingViewModel SchedulingVm { get; }
    public PowerCountdownViewModel PowerCountdownVm { get; }
    public AboutViewModel AboutVm { get; }

    public MainViewModel() : this(explicitQueue: false) { }

    internal MainViewModel(bool explicitQueue)
    {
        _allowOnStartAutoRun = !explicitQueue;
        _scheduleHandoff = new(EvaluateScheduleAsync);
        Paths = new AppPaths();
        ManifestService = new ManifestService(Paths);
        StateStore = new StateStoreService(Paths);
        AppState = StartupPreload.TakeState(StateStore);
        UpdateProxy.Shared.Configure(AppState.UpdateProxyEnabled ? UpdateProxy.Parse(AppState.UpdateProxyAddress) : null);
        Loc.SetLanguage(AppState.LanguagePreference);
        _statusBarText = Loc.Get("Common_Ready");

        _logHub = new LogHubService(Paths);
        _gitHubReleaseService = new GitHubReleaseService();
        _mirrorChyanService = new MirrorChyanService(() => AppState.MirrorChyanCdk);
        _gitCheckoutService = new GitCheckoutService(_logHub);
        _pyAppifyService = new PyAppifyUpdateService(_logHub);
        _releaseService = new ReleaseResolverService(
            _gitHubReleaseService, _mirrorChyanService, _gitCheckoutService, _pyAppifyService, Paths);
        _installerService = new InstallerService(Paths, _logHub);
        _mainRunner = new MainDesktopScriptRunner(Paths, _logHub, new Win32ProcessJobFactory(), new WindowCapturer());
        _pipeHost = new ChildSessionPipeHost(_logHub)
        {
            GameWindowsProvider = CollectKnownGameWindows
        };
        _childEnvService = new ChildSessionEnvironmentService();
        _childSystemSupport = ChildSessionEnvironmentService.CheckSystemSupport();
        _rdpHost = new RdpChildSessionHost();

        PowerCountdownVm = new PowerCountdownViewModel();
        QueueVm = new QueueViewModel(PowerCountdownVm);
        ScriptsVm = new ScriptsViewModel(Paths, ManifestService, StateStore, AppState, QueueVm, _childSystemSupport.IsSupported);
        _runHistoryStore = new RunHistoryStoreService(Paths, () => AppState.ReportRetentionDays);
        ReportsVm = new ReportsViewModel(Paths, _runHistoryStore, () => AppState.DailyResetHour);
        LogsVm = new LogsViewModel(Paths, _logHub, msg => StatusBarText = msg, (title, msg) =>
            ShowAlertHandler is not null ? ShowAlertHandler(title, msg) : Task.CompletedTask);
        ChildSessionVm = new ChildSessionViewModel(StateStore, AppState, _childSystemSupport);
        QueueVm.ChildSession = ChildSessionVm;
        ScriptsVm.UpdateChildSessionMaxResolution(ChildSessionVm.GetEffectiveResolution());
        ChildSessionVm.EffectiveResolutionChanged += res => ScriptsVm.UpdateChildSessionMaxResolution(res);
        _emulatorDiscovery = new EmulatorDiscoveryService();
        _emulatorManager = new EmulatorManagerService(_emulatorDiscovery, _logHub);
        _appDiscovery = new InstalledAppDiscoveryService();
        _gameDiscovery = new GameDiscoveryService();
        EmulatorVm = new EmulatorViewModel(_emulatorManager, msg => StatusBarText = msg, StateStore, AppState);
        _appUpdateService = new AppUpdateService(Paths, _gitHubReleaseService, _mirrorChyanService);
        _appUpdateService.Log = message => _logHub.LogInfo("system", message, "更新");
        SettingsVm = new SettingsViewModel(StateStore, AppState, _appUpdateService);
        AboutVm = new AboutViewModel(StateStore, AppState, _appUpdateService, _logHub);
        _notificationService = new NotificationService(
            new NotificationSender(systemNotify: SystemToastService.ShowAsync),
            () => AppState.Notification,
            _logHub);
        NotificationsVm = new NotificationsViewModel(StateStore, AppState, _notificationService);
        SchedulingVm = new SchedulingViewModel(StateStore, AppState, PowerCountdownVm) { Queue = QueueVm };
        QueueVm.Scheduling = SchedulingVm;
        SchedulingVm.RunPlan = async plan =>
        {
            if (HasRunningTasks || QueueVm.IsSingleRunActive || ScriptsVm.Scripts.Any(x => x.IsBusy))
            {
                StatusBarText = Loc.Get("Plan_Busy");
                return;
            }
            plan.SkipCompleted = false;
            var flows = new ScheduledBatch(DateTime.Now, [plan]).BuildFlows(_ => false,
                id => ScriptsVm.Scripts.Any(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
            if (flows.Count == 0) { StatusBarText = Loc.Get("Sched_EmptyGroup"); return; }
            await StartPlansAsync(flows, null, plan.Name);
        };
        SchedulingVm.Projects = () => ScriptsVm.Scripts;
        SchedulingVm.ConfirmRemoval = (title, message, text) =>
            ShowConfirmHandler?.Invoke(title, message, text) ?? Task.FromResult(false);
        ScriptsVm.ProjectRemoved += id => SchedulingVm.ForgetProject(id);
        ScriptsVm.Scripts.CollectionChanged += (_, _) =>
        {
            if (IsSchedulingSelected) SchedulingVm.RefreshMembers();
        };

        _childController = new ChildSessionController(
            Paths,
            _logHub,
            _childEnvService,
            _rdpHost,
            _pipeHost,
            () =>
            {
                var preset = ChildSessionVm.SelectedResolution;
                return preset is null
                    ? (1920, 1080, false)
                    : (preset.Width, preset.Height, preset.MatchPrimary);
            },
            () => AppState.ChildSessionBlockedTasks.ToArray());

        _rdpHost.SetPreviewToggles(AppState.ChildSessionDirectView, AppState.ChildSessionShowFps);

        _childRunner = new ChildSessionScriptRunner(Paths, _logHub, _pipeHost, _childController);
        _coordinator = new ScriptExecutionCoordinator(
            new IScriptSessionRunner[] { _mainRunner, _childRunner }, _logHub, Paths, () => AppState.GetRunMonitorOptions());

        LogsVm.EnsureScriptFilter("child-session");
        LogsVm.EnsureScriptFilter(EmulatorManagerService.LogScriptId);
        LogsVm.EnsureScriptFilter(NotificationService.LogScriptId);

        _logHub.EntryLogged += entry =>
        {
            if (Dispatcher.UIThread.CheckAccess())
                LogsVm.AppendEntry(entry);
            else
                Dispatcher.UIThread.Post(() => LogsVm.AppendEntry(entry));
        };

        WireHandlers();
        Loc.LanguageChanged += OnLanguageChanged;

        CurrentPage = ScriptsVm;
        ActiveNavKey = "Scripts";
    }

    private void OnLanguageChanged(AppLanguage _)
    {
        void Refresh()
        {
            if (_disposed) return;
            OnPropertyChanged(nameof(WindowTitle));
            SettingsVm.RefreshLocalization();
            AboutVm.RefreshLocalization();
            ScriptsVm.RefreshLocalization();
            QueueVm.RefreshLocalization();
            ReportsVm.RefreshLocalization();
            LogsVm.RefreshLocalization();
            ChildSessionVm.RefreshLocalization();
            EmulatorVm.RefreshLocalization();
            NotificationsVm.RefreshLocalization();
            SchedulingVm.RefreshLocalization();
            StatusBarText = Loc.Get("Common_Ready");
        }

        if (Dispatcher.UIThread.CheckAccess())
            Refresh();
        else
            Dispatcher.UIThread.Post(Refresh);
    }

    /// <summary>
    /// Loads manifests and icons off the UI thread (usually already preloaded while Avalonia started),
    /// then runs shortcut app discovery, game detection, emulator scan, and update checks asynchronously.
    /// </summary>
    public Task InitializeAsync() => _initializeTask ??= InitializeCoreAsync();

    private Task<ManifestLoadResult> LoadManifestsAsync() =>
        _manifestLoadTask ??= StartupPreload.TakeManifests() ?? Task.Run(() =>
        {
            var manifests = ManifestService.LoadAll();
            foreach (var manifest in manifests.Manifests)
            {
                ProjectIcons.Load(manifest.IconPath);
            }
            return manifests;
        });

    /// <summary>True once the project list has been filled from the manifests.</summary>
    public bool IsProjectListLoaded => _manifestsApplied;

    /// <summary>
    /// Fills the project list right away when the manifests are already loaded, so the main window shows
    /// it in its first frame. Call on the UI thread before the window is shown; otherwise
    /// <see cref="InitializeAsync"/> fills it once loading finishes.
    /// </summary>
    public void ApplyManifestsIfLoaded()
    {
        var task = LoadManifestsAsync();
        if (task.IsCompletedSuccessfully)
            ApplyManifestsOnce(task.Result);
    }

    private void ApplyManifestsOnce(ManifestLoadResult manifestResult)
    {
        if (_manifestsApplied || _disposed) return;
        _manifestsApplied = true;
        ScriptsVm.ApplyManifests(manifestResult);
        foreach (var script in ScriptsVm.Scripts)
        {
            LogsVm.EnsureScriptFilter(script.Id);
        }
    }

    private async Task InitializeCoreAsync()
    {
        var manifestResult = await LoadManifestsAsync().ConfigureAwait(false);
        StartupTrace.Mark("manifests-loaded");

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_disposed) return;

            if (!string.IsNullOrEmpty(AppState.LastExitedAfterQueueLogicalDate))
            {
                AppState.LastExitedAfterQueueLogicalDate = null;
                _ = StateStore.SaveAsync(AppState);
            }
            if (GroupSchedulePlanner.InitializeCatchUp(AppState.Scheduling, DateTime.Now) || SchedulingVm.StateMigrated)
                _ = StateStore.SaveAsync(AppState);
            ApplyManifestsOnce(manifestResult);

            _logHub.LogInfo(
                "system",
                Loc.Format(
                    "Main_StartedLog",
                    Loc.AppName,
                    AppUpdateService.CurrentVersion,
                    ChildSessionEnvironmentService.FormatSystemDiagnosticSummary(_childSystemSupport),
                    ScriptsVm.Scripts.Count),
                Loc.Get("Common_System"));
            AnnounceVersionChange();
            StartDayRolloverMonitor();
        });

        if (_disposed) return;

        var paths = Paths;
        _ = Task.Run(async () =>
        {
            RunMonitor.DeleteExpiredReports(paths, maxAge: TimeSpan.FromDays(_runHistoryStore.RetentionDays));
            await _runHistoryStore.RestoreAfterStartupAsync(_logHub, () => !_disposed && AppState.RunReportEnabled);
        });
        _ = SyncWindowsStartupInBackgroundAsync();
        _ = SyncWakeTaskAsync();
        _historyReady = InitializeReportsAndAutoRunAsync();
        _ = RunStartupDiscoveryAsync(manifestResult.Manifests);
        _ = EmulatorVm.RefreshAsync();
        _ = AboutVm.CheckOnStartupAsync();
        await _childController.CleanupOnStartupAsync().ConfigureAwait(false);
        if (!_disposed) await RefreshChildEnvironmentAsync().ConfigureAwait(false);
    }

    private async Task SyncWindowsStartupInBackgroundAsync()
    {
        if (ChildSessionEnvironmentService.IsCurrentProcessInChildSession())
            return;

        var enabled = AppState.AutoStartWithWindows;
        var (success, error) = await Task.Run(() => _windowsStartupService.Sync(enabled)).ConfigureAwait(false);
        if (!success && !string.IsNullOrWhiteSpace(error))
        {
            _logHub.LogWarning("system", Loc.Format("Settings_AutoStartSyncFailed", error), Loc.Get("Common_System"));
        }
    }

    /// <summary>
    /// Creates, updates or removes the Task Scheduler task that starts OK-Manager (and, with wake on,
    /// wakes the PC) before scheduled runs, so they also happen while OK-Manager is closed.
    /// </summary>
    private async Task SyncWakeTaskAsync()
    {
        if (ChildSessionEnvironmentService.IsCurrentProcessInChildSession())
            return;

        var s = AppState.Scheduling;
        var triggers = ScheduledRunPlanner.BuildWakeTriggers(AppState.ActiveSchedule(), s.WakeLeadMinutes);
        var wake = s.WakeToRun;

        await _wakeSyncGate.WaitAsync();
        try
        {
            var (success, error) = await Task.Run(() => _wakeTaskService.Sync(triggers, wake));
            var message = success || string.IsNullOrWhiteSpace(error) ? string.Empty : Loc.Format("Sched_WakeSyncFailed", error);
            await Dispatcher.UIThread.InvokeAsync(() => SchedulingVm.WakeError = message);
            if (!success && !string.IsNullOrWhiteSpace(error))
                _logHub.LogWarning("system", message, Loc.Get("Common_System"));
        }
        finally
        {
            _wakeSyncGate.Release();
        }
    }

    private async Task InitializeReportsAndAutoRunAsync()
    {
        try
        {
            await ReportsVm.RefreshAsync();
        }
        catch
        {
            // Continue starting auto-run monitor even if history load fails.
        }

        if (_disposed) return;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_disposed) return;
            _runHistoryStore.ObserveSchedule(AppState);
            StartAutoRunMonitor();
            // A cold --run-queue owns the first dispatch. Plans are still checked every 15 seconds.
            if (_allowOnStartAutoRun) _ = EvaluateQueueTriggerAsync();
        });
    }

    private async Task RunStartupDiscoveryAsync(IReadOnlyList<ScriptManifest> catalog)
    {
        try
        {
            var (detectedApps, detectedGames) = await Task.Run(() =>
            {
                var shortcuts = _appDiscovery.ScanShortcuts();
                var apps = _appDiscovery.DiscoverApps(catalog, shortcuts);
                var games = _gameDiscovery.DiscoverInstalledGames(catalog, shortcuts);
                return (apps, games);
            }).ConfigureAwait(false);

            if (_disposed) return;

            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (_disposed) return;

                var added = await ScriptsVm.AddDetectedLocalProjectsAsync(detectedApps);
                foreach (var item in added)
                {
                    _logHub.LogInfo(item.Id, $"自动检测到已安装项目「{item.Name}」: {item.InstallDirectory}", "系统");
                }

                if (added.Count > 0)
                {
                    StatusBarText = added.Count == 1
                        ? Loc.Format("Main_DetectedAppOne", added[0].Name)
                        : Loc.Format("Main_DetectedAppMany", added.Count);
                }

                ScriptsVm.UpdateDetectedGames(detectedGames);
                if (detectedGames.Count > 0)
                {
                    _logHub.LogInfo("system", $"检测到本机已安装游戏进程: {string.Join("、", detectedGames.OrderBy(g => g, StringComparer.OrdinalIgnoreCase))}", "系统");
                }
            });
        }
        catch (Exception ex)
        {
            _logHub.LogWarning("system", $"启动扫描已安装应用与游戏时出错: {ex.Message}", "系统");
        }
    }

    /// <summary>Tells the user once that OK-Manager was updated (or downgraded) since the last start.</summary>
    private void AnnounceVersionChange()
    {
        var current = AppUpdateService.CurrentVersion;
        var previous = AppState.LastRunVersion;
        if (string.Equals(previous, current, StringComparison.OrdinalIgnoreCase)) return;

        if (previous is not null)
        {
            StatusBarText = Loc.Format("Main_UpdatedFromTo", Loc.AppName, previous, current);
            _logHub.LogInfo("system", StatusBarText, Loc.Get("Common_System"));
        }
        AppState.LastRunVersion = current;
        _ = StateStore.SaveAsync(AppState);
    }

    public void LogStartupTiming(string summary) =>
        _logHub.LogInfo("system", $"Startup timing: {summary}", Loc.Get("Common_System"));

    private void WireHandlers()
    {
        ScriptsVm.CheckUpdateHandler = CheckUpdateAsync;
        ScriptsVm.InstallOrUpdateHandler = InstallOrUpdateAsync;
        ScriptsVm.StartScriptHandler = StartScriptAsync;
        ScriptsVm.RunTasksHandler = RunQueueFromUiAsync;
        ScriptsVm.StopScriptHandler = StopScriptAsync;
        ScriptsVm.RefreshEmulatorsHandler = () => EmulatorVm.RefreshAsync();
        ScriptsVm.ValidateCdkHandler = async cdk =>
        {
            var update = await _appUpdateService.ValidateMirrorChyanCdkAsync(cdk);
            if (update is not null)
            {
                AboutVm.ApplyDiscoveredUpdate(update);
            }
        };
        var knownEmulators = Array.Empty<string>();
        EmulatorVm.InstancesUpdated += instances =>
        {
            ScriptsVm.SyncEmulatorInstances(instances);
            // Plans list the instances as run targets. Status changes leave the list alone.
            var keys = instances.Select(i => i.InstanceKey).ToArray();
            if (keys.SequenceEqual(knownEmulators)) return;
            knownEmulators = keys;
            if (IsSchedulingSelected) SchedulingVm.RefreshMembers();
        };
        ScriptsVm.ProjectAdded += script =>
        {
            LogsVm.EnsureScriptFilter(script.Id);
            StatusBarText = Loc.Format("Main_ProjectAdded", script.Name);
        };
        ScriptsVm.QueueItemSelectionChanged += OnQueueItemSelectionChanged;

        SettingsVm.UpdateDiscovered += AboutVm.ApplyDiscoveredUpdate;
        AboutVm.IsWorkInProgress = () =>
            QueueVm.IsQueueRunning || ScriptsVm.Scripts.Any(s => s.IsBusy || s.IsRunning);
        AboutVm.UpdateFound += update =>
        {
            StatusBarText = Loc.Format("Main_AppUpdateFound", Loc.AppName, update.TagName);
            _logHub.LogInfo("system", StatusBarText, Loc.Get("Common_System"));
        };
        SchedulingVm.AutoStartChanged += async enabled =>
        {
            if (ChildSessionEnvironmentService.IsCurrentProcessInChildSession())
                return (true, null);

            var result = await Task.Run(() => _windowsStartupService.Sync(enabled));
            if (!result.Success && !string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                _logHub.LogWarning("system", Loc.Format("Settings_AutoStartSyncFailed", result.ErrorMessage), Loc.Get("Common_System"));
            }
            return result;
        };
        SettingsVm.GameGpuPreferenceChanged += _ => ApplyGameGpuPreference(userChanged: true);
        SettingsVm.ConfirmGameGpuHandler = (title, message, confirmText) =>
            ShowConfirmHandler?.Invoke(title, message, confirmText) ?? Task.FromResult(true);
        ApplyGameGpuPreference(userChanged: false); // in the background: games whose setting Windows reset, new installs
        SettingsVm.DailyResetHourChanged += _ => ReportsVm.Regroup();
        ScriptsVm.DailyResetHourChanged += RefreshDailyStatus;
        ReportsVm.CleanupCompleted = async () =>
        {
            var changed = false;
            foreach (var item in ScriptsVm.Scripts)
            {
                if (item.LastReportPath is not { } path || File.Exists(path)) continue;
                item.LastReportPath = null;
                if (AppState.Scripts.TryGetValue(item.Id, out var state)) state.LastReportPath = null;
                changed = true;
            }
            if (changed) await StateStore.SaveAsync(AppState);
        };
        ReportsVm.IsRunning = () => HasRunningTasks || QueueVm.IsSingleRunActive;
        ReportsVm.ConfirmCleanup = (title, message, text) =>
            ShowConfirmHandler?.Invoke(title, message, text) ?? Task.FromResult(false);
        ReportsVm.PreserveDailyProgress = async () =>
        {
            var snapshotAt = DateTimeOffset.Now;
            var history = await Task.Run(_runHistoryStore.ReadCleanupHistory);
            DailyResetSchedule.PreserveQueueProgress(_runHistoryStore.ForDispatch(history, snapshotAt),
                snapshotAt, AppState, ProjectResetHour);
            await StateStore.SaveAsync(AppState);
        };
        ReportsVm.HistoryUpdated += entries =>
        {
            _history = entries;
            RefreshDailyStatus();
        };

        QueueVm.RunQueueHandler = () => RunQueueFromUiAsync(null);
        QueueVm.StopQueueHandler = StopQueueAsync;
        QueueVm.OpenSchedulingHandler = SelectScheduling;
        SchedulingVm.QueuedCountProvider = () => QueueVm.QueuedCount;
        SchedulingVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SchedulingViewModel.SummaryText))
                QueueVm.ScheduleSummaryText = SchedulingVm.SummaryText;
        };
        QueueVm.ScheduleSummaryText = SchedulingVm.SummaryText;
        QueueVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(QueueViewModel.QueuedCount))
                SchedulingVm.RefreshOverview();
        };
        SchedulingVm.AutoRunModeChanged += mode =>
        {
            var elapsed = DateTimeOffset.Now - _appStartedAt;
            _allowOnStartAutoRun = mode switch
            {
                QueueAutoRunMode.ImmediateOnStart => false,
                QueueAutoRunMode.After15MinutesOnStart => elapsed < QueueAutoRunScheduler.After15MinutesDelay,
                QueueAutoRunMode.After1HourOnStart => elapsed < QueueAutoRunScheduler.After1HourDelay,
                _ => true
            };
        };
        SchedulingVm.ScheduleChanged += () =>
        {
            _runHistoryStore.ObserveSchedule(AppState);
            PowerCountdownVm.CancelIfActive();
            _ = SyncWakeTaskAsync();
        };
        SchedulingVm.PowerActionChanged += action =>
        {
            if (action != PowerCountdownVm.Action)
                PowerCountdownVm.CancelIfActive();
        };
        PowerCountdownVm.ExecuteHandler = ExecutePowerActionAsync;
        PowerCountdownVm.Cancelled += action =>
        {
            var msg = Loc.Format("Sched_PowerCancelledLog", PowerCountdownViewModel.ActionName(action));
            QueueVm.QueueStatusText = msg;
            StatusBarText = msg;
            _logHub.LogInfo("system", msg, Loc.Get("Common_System"));
        };

        ChildSessionVm.CheckEnvironmentHandler = RefreshChildEnvironmentAsync;
        ChildSessionVm.RepairEnvironmentHandler = RepairChildEnvironmentAsync;
        ChildSessionVm.ConnectHandler = ConnectChildSessionAsync;
        ChildSessionVm.DisconnectHandler = DisconnectChildSessionAsync;
        ChildSessionVm.LogoffOtherSessionsHandler = LogoffOtherChildSessionsAsync;
        ChildSessionVm.RestoreBlankPasswordRestrictionHandler = RestoreBlankPasswordRestrictionAsync;
        ChildSessionVm.SetFrameRateHandler = SetChildSessionFrameRateAsync;
        ChildSessionVm.ShowFpsChanged += fps => _rdpHost.SetPreviewToggles(AppState.ChildSessionDirectView, fps);
        ChildSessionVm.DirectViewChanged += directView => _rdpHost.SetPreviewToggles(directView, AppState.ChildSessionShowFps);
        ChildSessionVm.ShowFrameRate(_childController.SessionFrameRate);
        _childController.BlankPasswordConsentHandler = RequestBlankPasswordLogonAsync;
        _childController.UuLogonConsentHandler = RequestUuLogonAsync;
        ChildSessionVm.IsBlankPasswordRemoteLogonAllowed = _childController.IsBlankPasswordRemoteLogonAllowed;
        ChildSessionVm.SetPreviewVisibilityHandler = visible => _childController.SetPreviewVisible(visible);

        _childController.StateChanged += (state, msg) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                ChildSessionVm.ConnectionState = state;
                ChildSessionVm.StatusMessage = msg;
                StatusBarText = msg;
            });
        };

        _childController.PreviewVisibilityChanged += visible =>
        {
            Dispatcher.UIThread.Post(() => ChildSessionVm.IsPreviewVisible = visible);
        };

        _childController.AgentConnectionChanged += connected =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                ChildSessionVm.IsAgentConnected = connected;
                _ = RefreshChildEnvironmentAsync();
            });
        };
    }

    private int _gameGpuApplying;

    /// <summary>
    /// Writes the chosen game GPU into Windows' per-app preference of every supported game it can find. Runs in the
    /// background when the app starts and when the user picks a GPU.
    /// </summary>
    private void ApplyGameGpuPreference(bool userChanged)
    {
        var mode = AppState.GameGpuPreference;
        if (_disposed || !GameGpuPreferenceService.IsActive(mode)) return;
        if (Interlocked.Exchange(ref _gameGpuApplying, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                var processes = CollectKnownGameWindows()
                    .Select(g => g.Process)
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => p!);
                var result = GameGpuPreferenceService.Apply(mode, processes);
                foreach (var path in result.Changed)
                    _logHub.LogInfo("system", Loc.Format("Settings_GameGpuApplied", Path.GetFileName(path), path), Loc.Get("Common_System"));
                var status = result.Games.Count == 0
                    ? Loc.Get("Settings_GameGpuNoGames")
                    : Loc.Format("Settings_GameGpuGames", string.Join(", ", result.Games.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase)));
                Dispatcher.UIThread.Post(() =>
                {
                    if (string.Equals(AppState.GameGpuPreference, mode, StringComparison.Ordinal))
                        SettingsVm.GameGpuStatus = status;
                });
            }
            catch (Exception ex)
            {
                if (userChanged)
                    _logHub.LogWarning("system", Loc.Format("Settings_GameGpuFailed", ex.Message), Loc.Get("Common_System"));
            }
            finally
            {
                Interlocked.Exchange(ref _gameGpuApplying, 0);
            }
        });
    }

    private IReadOnlyList<GameWindowSpec> CollectKnownGameWindows()
    {
        var specs = new List<GameWindowSpec>();
        try
        {
            foreach (var manifest in ManifestService.LoadAll().Manifests)
            {
                if (manifest.GameWindow is { IsEmpty: false } gw)
                    specs.Add(gw);
            }
        }
        catch
        {
            // Best-effort; unknown oversized windows are still handled by the agent's strict fitter.
        }

        if (AppState.CustomProjects is { Count: > 0 } customs)
        {
            foreach (var custom in customs)
            {
                var gw = new GameWindowSpec { Process = custom.GameProcess, Title = custom.GameTitle };
                if (!gw.IsEmpty)
                    specs.Add(gw);
            }
        }

        return specs;
    }

    private Task CheckUpdateAsync(ScriptItemViewModel item) => CheckUpdateAsync(item, CancellationToken.None);

    private async Task<bool> CheckUpdateAsync(ScriptItemViewModel item, CancellationToken ct, bool queue = false)
    {
        // A custom script is the user's own file: there is nothing to check.
        if (item.IsCustom) return false;
        if (item.UsesGit) item.HasGitRepair = PendingRepair(item) is not null;
        if (item.HasGitRepair)
        {
            if (!item.IsRunning && !item.IsBusy) item.StatusMessage = Loc.Get("Git_RepairPending");
            return false;
        }

        item.RunState = ScriptRunState.CheckingUpdate;
        item.StatusMessage = Loc.Get("Main_CheckingLatest");
        StatusBarText = Loc.Format("Main_CheckingProjectUpdate", item.Name);

        try
        {
            // Prefer the version on disk: apps such as MAA update themselves, which leaves the
            // version recorded at install time stale and would offer an update already applied.
            if (item.IsInstalled &&
                _releaseService.TryReadLocalInstalledVersion(item.Manifest) is { } localVersion &&
                ReleaseResolverService.ShouldAdoptLocalVersion(item.InstalledVersion, localVersion))
            {
                item.InstalledVersion = localVersion;
                await ScriptsVm.SaveScriptStateAsync(item);
            }

            ct.ThrowIfCancellationRequested();
            var release = queue && item.UsesGit
                ? await _gitCheckoutService.ForQueueUpdates(_gitInstallProcess.ForExternalTimeout())
                    .CheckLatestAsync(item.Manifest, ct)
                : await _releaseService.CheckLatestReleaseAsync(item.Manifest, ct);
            ct.ThrowIfCancellationRequested();
            item.LatestRelease = release;
            item.RefreshInstallStatus();
            item.RunState = ScriptRunState.Idle;
            item.StatusMessage = item.HasUpdate
                ? Loc.Format("Main_NewVersionDetail", release.TagName, release.AssetName)
                : Loc.Format("Main_UpToDateVersion", release.TagName);
            _logHub.LogInfo(item.Id, $"检测到最新版本: {release.TagName} -> {release.AssetName}", "更新检查");
            StatusBarText = $"{item.Name}: {item.StatusMessage}";
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            item.RunState = ScriptRunState.Idle;
            item.StatusMessage = Loc.Get("Common_Ready");
        }
        catch (Exception ex)
        {
            item.RunState = ScriptRunState.Error;
            var detail = item.UsesGit ? GitCheckoutService.SafeDiagnostic(ex.Message, item.InstallDirectory) : ex.Message;
            item.StatusMessage = Loc.Format("Settings_CheckUpdateFailed", detail);
            _logHub.LogError(item.Id, $"检查更新失败: {detail}", "更新检查");
            StatusBarText = Loc.Format("Main_CheckUpdateFailedStatus", item.Name);
            if (ex is QueueInstallExitUnconfirmedException && queue) throw;
        }
        return false;
    }

    /// <summary>Set by the main window: shows the install window (main window content disabled) and completes when it closes.</summary>
    public Func<InstallDialogViewModel, Task>? ShowInstallDialogHandler { get; set; }

    /// <summary>Set by the main window: shows a modal single-button alert (title, message).</summary>
    public Func<string, string, Task>? ShowAlertHandler { get; set; }

    /// <summary>Set by the main window: shows a modal confirmation dialog (title, message, confirmText).</summary>
    public Func<string, string, string, Task<bool>>? ShowConfirmHandler { get; set; }

    private async Task<InstallResult> InstallOrUpdateAsync(ScriptItemViewModel item)
    {
        var repair = PendingRepair(item);
        if (item.HasGitRepair && repair is null)
        {
            ScriptsVm.RefreshGitRepairs();
            return InstallResult.Failed(StatusBarText = Loc.Get("Git_CheckoutChanged"));
        }
        if (repair is not null && RepairBusy(repair))
            return InstallResult.Failed(StatusBarText = Loc.Get("Git_RepairBusy"));

        using var cts = new CancellationTokenSource();
        var dialog = new InstallDialogViewModel(item.Manifest, cts, _mirrorChyanService.HasCdk);
        var dialogClosed = ShowInstallDialogHandler?.Invoke(dialog) ?? Task.CompletedTask;
        return await InstallOrUpdateCoreAsync(item, dialog, dialogClosed, cts.Token);
    }

    private async Task<InstallResult> InstallOrUpdateCoreAsync(
        ScriptItemViewModel item,
        InstallDialogViewModel? dialog,
        Task dialogClosed,
        CancellationToken ct)
    {
        var repair = PendingRepair(item);
        item.RunState = ScriptRunState.Installing;
        item.ProgressPercent = 0;
        item.StatusMessage = Loc.Get("Install_FetchingVersion");
        StatusBarText = Loc.Format("Main_InstallingProject", item.Name);

        try
        {
            var progress = new Progress<InstallProgressReport>(report =>
            {
                item.ProgressPercent = report.Percentage;
                item.StatusMessage = string.IsNullOrWhiteSpace(report.Detail)
                    ? $"{report.Stage} ({report.Percentage:F0}%)"
                    : $"{report.Stage}: {report.Detail}";
                dialog?.Report(report);
            });

            using var queueDownloads = dialog is null ? _installerService.ForQueueDownloads() : null;
            var installer = queueDownloads ?? _installerService;
            string installedVersion;
            string? checkoutId = null;
            if (item.UsesGit)
            {
                var git = dialog is null
                    ? _gitCheckoutService.ForQueueUpdates(_gitInstallProcess.ForInstallation(item.QueueTimeoutMinutes))
                    : _gitCheckoutService;
                // Local git clone: an update pulls the code and syncs dependencies; 安装 (no virtual
                // environment yet) creates it and installs the dependencies.
                var checkout = item.InstallDirectory;
                checkoutId = GitCheckoutService.SourceId(checkout);
                if (repair is not null)
                {
                    dialog?.SetStage(Loc.Get("Git_RepairChecking"));
                    await git.RepairAsync(item.Manifest, repair, dialog is not null, progress, ct);
                }
                else if (item.IsInstalled && item.HasUpdate && item.LatestRelease is { } target)
                {
                    dialog?.SetStage(Loc.Format("Main_UpdatingTo", target.TagName));
                    await git.UpdateAsync(item.Manifest, target, progress, ct);
                }
                else
                {
                    dialog?.SetStage(Loc.Get("Main_InstallingDeps"));
                    await git.SyncDependenciesAsync(item.Manifest, progress, ct);
                }
                installedVersion = await git.GetCurrentVersionAsync(checkout, ct);
                if (checkoutId is not null && checkoutId != GitCheckoutService.SourceId(checkout))
                    throw new InvalidOperationException(Loc.Get("Git_CheckoutChanged"));
            }
            else if (_releaseService.FindUpdatableApp(item.Manifest) is { } pyApp)
            {
                var release = item.LatestRelease is { } known && known.AssetName == pyApp.UpdateAssetName
                    ? known
                    : await _releaseService.CheckLatestReleaseAsync(item.Manifest, ct);
                item.LatestRelease = release;
                dialog?.SetStage(Loc.Format("Main_IncrementalUpdatingTo", release.TagName));
                await _pyAppifyService.UpdateReleaseAsync(item.Manifest, pyApp, release,
                    _mirrorChyanService, installer, progress, ct);
                installedVersion = release.TagName;
            }
            else
            {
                dialog?.SetDownloadSource(item.Manifest.Source);
                var release = await _releaseService.ResolveForInstallAsync(item.Manifest, item.LatestRelease, ct);
                item.LatestRelease = release;

                // Updating a MirrorChyan install: download only the changed files when MirrorChyan has
                // an incremental package from the installed version; otherwise the full package above.
                // The incremental release is used for this install only, never kept as LatestRelease.
                var toInstall = release;
                if (item.IsInstalled && item.HasUpdate
                    && await _releaseService.TryCheckIncrementalReleaseAsync(item.Manifest, item.InstalledVersion, ct, release) is { } incremental
                    && string.Equals(incremental.TagName, release.TagName, StringComparison.OrdinalIgnoreCase))
                {
                    _logHub.LogInfo(item.Id, $"使用 Mirror酱 增量更新包：{item.InstalledVersion} → {incremental.TagName}。", "安装器");
                    toInstall = incremental;
                }

                var installManifest = _releaseService.CreateInstallManifest(item.Manifest, toInstall);
                dialog?.SetDownloadSource(installManifest.Source);
                dialog?.SetStage(Loc.Format("Main_PreparingDownload", toInstall.TagName));
                try
                {
                    await installer.InstallAsync(installManifest, toInstall, progress, ct);
                }
                catch (HttpRequestException ex) when (!toInstall.IsIncremental
                    && installManifest.Source.Type == DownloadSourceType.MirrorChyan
                    && MirrorChyanService.IsExpiredDownloadStatus(ex.StatusCode)
                    && !ct.IsCancellationRequested)
                {
                    _logHub.LogWarning(item.Id, $"Mirror酱 下载链接已失效（HTTP {(int)ex.StatusCode!.Value}），正在重新获取下载地址并重试。", "安装器");
                    release = await _releaseService.CheckLatestReleaseAsync(item.Manifest, ct);
                    item.LatestRelease = release;
                    installManifest = _releaseService.CreateInstallManifest(item.Manifest, release);
                    dialog?.SetDownloadSource(installManifest.Source);
                    await installer.InstallAsync(installManifest, release, progress, ct);
                }
                catch (Exception ex) when (toInstall.IsIncremental && !ct.IsCancellationRequested &&
                    ex is not (OperationCanceledException or QueueDownloadStalledException))
                {
                    // As MirrorChyan recommends, fall back to the full package when an incremental update fails.
                    var safeMessage = MirrorChyanService.SanitizeLogMessage(ex.Message);
                    _logHub.LogWarning(item.Id, $"增量更新失败（{safeMessage}），改为下载完整安装包。", "安装器");
                    release = await _releaseService.ResolveForInstallAsync(item.Manifest, release, ct);
                    item.LatestRelease = release;
                    installManifest = _releaseService.CreateInstallManifest(item.Manifest, release);
                    dialog?.SetDownloadSource(installManifest.Source);
                    await installer.InstallAsync(installManifest, release, progress, ct);
                }
                installedVersion = release.TagName;
            }

            item.InstalledVersion = installedVersion;
            item.RefreshInstallStatus();
            await SaveInstalledStateAsync(item, repair, checkoutId);

            item.ProgressPercent = 100;
            item.RunState = ScriptRunState.Idle;
            item.StatusMessage = Loc.Format("Main_InstalledVersion", installedVersion);
            StatusBarText = Loc.Format("Main_ProjectReady", item.Name, installedVersion);

            dialog?.RequestClose();
            await dialogClosed;
            return InstallResult.Success;
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested && ex.InnerException is not GitCheckoutRecoveryException)
        {
            item.RefreshInstallStatus();
            item.ProgressPercent = 0;
            item.RunState = ScriptRunState.Idle;
            item.StatusMessage = Loc.Get("Main_InstallCancelled");
            _logHub.LogInfo(item.Id, "用户取消了下载安装。", "安装器");
            StatusBarText = Loc.Format("Main_InstallCancelledStatus", item.Name);

            dialog?.RequestClose();
            await dialogClosed;
            return InstallResult.WasCancelled;
        }
        catch (Exception ex)
        {
            var recovery = ex as GitCheckoutRecoveryException ?? ex.InnerException as GitCheckoutRecoveryException;
            if (recovery?.Repair is { } pending)
                await RememberRepairAsync(item, pending);
            var safeMessage = item.UsesGit ? GitCheckoutService.SafeDiagnostic(ex.Message, item.InstallDirectory)
                                           : MirrorChyanService.SanitizeLogMessage(ex.Message);
            item.RunState = ScriptRunState.Error;
            item.StatusMessage = Loc.Format("Main_InstallFailedFmt", safeMessage);
            _logHub.LogError(item.Id, $"安装失败: {safeMessage}", "安装器");
            StatusBarText = Loc.Format("Main_InstallFailedStatus", item.Name);

            // Keep the window open showing the error until the user closes it (interactive runs only).
            dialog?.Fail(safeMessage);
            await dialogClosed;
            return InstallResult.Failed(safeMessage, ex, ct, repairing: repair is not null);
        }
    }

    private async Task RunPreQueueAutoUpdatesAsync(IReadOnlyList<ScriptItemViewModel> initialQueued,
        QueueGitFailures blockedUpdates, HashSet<string> repaired, CancellationToken ct)
    {
        var targets = initialQueued
            .Where(s => s.CanDownload && s.AutoUpdateBeforeQueue && !s.IsRunning && !s.IsBusy)
            .ToList();
        if (targets.Count == 0)
            return;

        try
        {
            foreach (var script in targets)
            {
                if (ct.IsCancellationRequested)
                    break;

                var checkout = QueueGitFailures.CheckoutFor(script);
                if (script.UsesGit && (checkout is null || blockedUpdates.IsBlocked(checkout) || repaired.Contains(checkout))) continue;
                if (checkout is not null && PendingRepair(script) is { } pending)
                {
                    if (RepairBusy(pending)) continue;
                    QueueVm.QueueStatusText = Loc.Get("Git_RepairChecking");
                    var setup = await InstallOrUpdateCoreAsync(script, dialog: null, Task.CompletedTask, ct);
                    if (setup.Succeeded) repaired.Add(checkout);
                    else blockedUpdates.Block(checkout, setup.Error ?? Loc.Get("Git_RepairPending"));
                    continue;
                }
                QueueVm.QueueStatusText = Loc.Format("Main_QueueCheckingUpdate", script.Name);
                // A previous check can leave HasUpdate set. Only a successful check in this queue may install.
                using (var check = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    check.CancelAfter(InstallerService.QueueNetworkTimeout);
                    bool fresh;
                    try { fresh = await CheckUpdateAsync(script, check.Token, queue: true); }
                    catch (QueueInstallExitUnconfirmedException) when (checkout is not null)
                    {
                        blockedUpdates.Block(checkout, script.StatusMessage);
                        continue;
                    }
                    if (ct.IsCancellationRequested) break;
                    if (!fresh || check.IsCancellationRequested)
                    {
                        if (check.IsCancellationRequested)
                            _logHub.LogWarning(script.Id, "队列前检查更新超时，已跳过本次更新。", "队列");
                        if (script.IsInstalled) script.RunState = ScriptRunState.Idle;
                        continue;
                    }
                }

                if (script.HasUpdate)
                {
                    QueueVm.QueueStatusText = Loc.Format("Main_QueueUpdating", script.Name);
                    var result = await InstallOrUpdateCoreAsync(script, dialog: null, Task.CompletedTask, ct);
                    if (blockedUpdates.Record(checkout, result))
                    {
                        _logHub.LogError(script.Id, $"队列前自动更新失败（{result.Error}），跳过该项目本次运行。", "队列");
                    }
                    else if (!result.Succeeded && !result.Cancelled)
                    {
                        _logHub.LogWarning(script.Id, $"队列前自动更新失败（{result.Error}），继续使用当前版本运行。", "队列");
                        if (script.IsInstalled)
                            script.RunState = ScriptRunState.Idle;
                    }
                }
            }
        }
        finally
        {
            ScriptsVm.NotifyPendingUpdatesChanged();
        }
    }

    private async Task StartScriptAsync(ScriptItemViewModel item)
    {
        using var run = await _runHistoryStore.EnterRunAsync();
        if (_disposed) return;
        if (!item.CanStart || item.IsSingleRun) return;

        var mode = item.OpenUiSessionMode;
        if (mode == ExecutionSessionMode.ChildSession && !await ConfirmMuMuBeforeChildSessionLogonAsync(isAutomatic: false))
            return;

        var modeText = ScriptItemViewModel.FormatSessionMode(mode);
        item.RunState = ScriptRunState.Running;
        item.StatusMessage = Loc.Format("Main_RunningInMode", modeText);
        StatusBarText = Loc.Format("Main_StartedInMode", item.Name, modeText);

        var startedAt = DateTimeOffset.Now;
        Action<ChildSessionConnectionState, string>? showPreviewOnConnect = null;
        if (mode == ExecutionSessionMode.ChildSession)
        {
            if (_childController.ConnectionState == ChildSessionConnectionState.Connected)
            {
                _childController.SetPreviewVisible(true);
            }
            else
            {
                showPreviewOnConnect = (state, _) =>
                {
                    if (state != ChildSessionConnectionState.Connected) return;
                    _childController.StateChanged -= showPreviewOnConnect;
                    showPreviewOnConnect = null;
                    _childController.SetPreviewVisible(true);
                };
                _childController.StateChanged += showPreviewOnConnect;
            }
        }

        ScriptRunResult result;
        try
        {
            result = await _coordinator.RunAsync(item.Manifest, mode);
            await ScriptsVm.RecordReportAsync(item, result.ReportPath);
        }
        finally
        {
            if (showPreviewOnConnect is not null)
                _childController.StateChanged -= showPreviewOnConnect;

            if (mode == ExecutionSessionMode.ChildSession && !QueueVm.IsQueueRunning && !QueueVm.IsSingleRunActive && !_pipeHost.HasRunningScripts)
            {
                await DisconnectChildSessionAsync();
            }
        }

        var endedAt = DateTimeOffset.Now;
        item.RunState = result.ErrorMessage is not null ? ScriptRunState.Error : ScriptRunState.Idle;
        item.StatusMessage = result.WasCancelled
            ? Loc.Get("Main_ManuallyStopped")
            : result.ErrorMessage is not null
                ? Loc.Format("Main_ErrorFmt", result.ErrorMessage)
                : Loc.Format("Main_ExitedWithCode", result.ExitCode);
        StatusBarText = $"{item.Name}: {item.StatusMessage}";

        var itemStatus = result.GetHistoryStatus();
        var historyItem = new RunHistoryItem
        {
            ScriptId = item.Id,
            ScriptName = item.Name,
            TargetName = modeText,
            StartedAt = startedAt,
            EndedAt = endedAt,
            Status = itemStatus,
            ExitCode = result.ExitCode,
            IssueCount = result.IssueCount,
            ErrorMessage = result.ErrorMessage,
            ReportId = result.ReportId,
            ReportPath = result.ReportPath
        };
        await RecordRunHistoryAsync(isQueueRun: false, startedAt, endedAt, result.WasCancelled, new[] { historyItem });
    }

    private async Task StopScriptAsync(ScriptItemViewModel item)
    {
        // A Run-button run goes through the queue runner: cancel it so it does not move on to the next target.
        if (item.IsSingleRun)
            _queueCts?.Cancel();
        item.RunState = ScriptRunState.Stopping;
        item.StatusMessage = Loc.Get("Main_StoppingProcessTree");
        await _coordinator.StopAsync(item.Id);
    }

    private async Task RunQueueFromUiAsync(ScriptItemViewModel? item)
    {
        // Relay commands surface uncaught exceptions on the UI dispatcher.
        var disconnectFailed = false;
        try
        {
            await RunQueueAsync(isAutomatic: false, only: item, onDisconnectFailure: () => disconnectFailed = true);
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            if (!disconnectFailed) StatusBarText = Loc.Get("Main_ExecFailed");
            _logHub.LogError(item?.Id ?? "system", ex.Message, item?.Name ?? Loc.Get("Common_System"));
        }
    }

    private bool ProjectSelectionBusy => HasRunningTasks || QueueVm.IsSingleRunActive ||
        ScriptsVm.Scripts.Any(x => x.IsBusy) || _startingPlans is not null || _isAutoRunCheckActive ||
        _scheduleHandoff.IsEvaluating || PowerCountdownVm.IsActive;

    private bool _commandPending;

    internal async Task RunQueueFromCommandAsync(QueueRunOptions options)
    {
        if (_commandPending)
        {
            _logHub.LogInfo("system", Loc.Get("Plan_Busy"), "队列");
            return;
        }
        _commandPending = true;
        var disconnectFailed = false;
        try
        {
            await InitializeAsync(); // A second instance can connect before the first window opens.
            await _historyReady;
            bool Busy() => options.ProjectIds is null ? !QueueVm.CanStartQueue : ProjectSelectionBusy;
            if (_disposed) return;
            // A running window can have a stale display. Check current durable history
            // before any filtered run, then check occupancy again after the read.
            if (options.Filtered && !Busy() && !await ReportsVm.RefreshSnapshotAsync())
            {
                if (_disposed) return;
                StatusBarText = Loc.Get("Reports_ProgressUnavailable");
                _logHub.LogWarning("system", StatusBarText, "队列");
                return;
            }
            if (_disposed) return;
            if (Busy())
            {
                _logHub.LogInfo("system", "队列为空或已有任务运行，未重复启动。", "队列");
                return;
            }
            await RunQueueAsync(isAutomatic: false, options: options, onDisconnectFailure: () => disconnectFailed = true);
        }
        catch (Exception ex)
        {
            // Both startup and pipe activation run in async UI event handlers.
            if (_disposed) return;
            if (disconnectFailed)
            {
                _logHub.LogError("child-session", ex.Message, Loc.Get("Child_Title"));
                return;
            }
            StatusBarText = Loc.Get("Main_ExecFailed");
            _logHub.LogError("system", $"命令行队列执行失败：{ex.Message}", "队列");
        }
        finally { _commandPending = false; }
    }

    private IEnumerable<RunHistoryEntry> DispatchHistory(DateTimeOffset now) =>
        _runHistoryStore.ForDispatch(_history, now).Concat(_pendingQueueHistory);

    private IEnumerable<RunHistoryItem> AttemptHistory() =>
        DispatchHistory(DateTimeOffset.Now).SelectMany(entry => entry.Items);

    private DailyClaimResult VerifyClaim(RunHistoryItem item, DailyAttemptScope scope, int? projectResetHour) =>
        DailyClaimVerifier.Verify(item, scope.AccountKey, scope.GameDay, scope.ResetHour, Paths, projectResetHour);

    /// <param name="isAutomatic">Started by a schedule or on start-up rather than by the user.</param>
    /// <param name="only">
    /// Run just this project, on its selected targets (Run task), whether or not it is
    /// in the queue. Other projects, the queue status line, the power action and exit-after-queue are left alone.
    /// </param>
    /// <param name="flows">Snapshot independent of manual queue toggles.</param>
    /// <param name="scheduledSlot">Original local time of the batch, used to gate power actions.</param>
    /// <param name="options">One-shot explicit filters. Never saved as a scheduler setting.</param>
    /// <param name="onDisconnectFailure">Keep command handlers from replacing the specific cleanup result.</param>
    private async Task RunQueueAsync(bool isAutomatic, ScriptItemViewModel? only = null,
        IReadOnlyList<PlanFlow>? flows = null, DateTime? scheduledSlot = null, QueueRunOptions? options = null,
        Action? onDisconnectFailure = null)
    {
        using var run = await _runHistoryStore.EnterRunAsync();
        if (_disposed) return;
        if (QueueVm.IsQueueRunning) return;
        if (QueueVm.IsSingleRunActive)
        {
            if (isAutomatic)
                _logHub.LogInfo("system", "有项目正在单独运行，本次自动队列已跳过。", "队列");
            return;
        }
        ProjectQueueSelection? selection = null;
        if (options?.ProjectIds is not null)
        {
            if (ProjectSelectionBusy) return;
            selection = new(options, ScriptsVm.Scripts, AppState, Paths);
            flows = [selection.Flow];
        }
        var single = only is not null;
        var trackQueue = ProjectQueueSelection.TracksQueueProgress(single, selection);
        var scheduledIds = (selection?.Cards.Select(s => s.Id) ?? flows?.SelectMany(flow => flow.Projects).Select(p => p.Id))
            ?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parallel = single || flows is not null ? QueueEnvironment.None : AppState.Scheduling.ActiveParallelEnvironments;
        if (single && (!only!.CanStart || !only.HasValidTask || !only.HasRunTarget)) return;
        PowerCountdownVm.CancelIfActive();

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<ScriptItemViewModel> initialQueued;
        if (single)
        {
            _runOnly = only;
            initialQueued = GetRemainingQueuedScripts(visited, usedChildSession: false);
            if (initialQueued.Count == 0)
            {
                _runOnly = null;
                return;
            }
        }
        else
        {
            var rawQueued = ScriptsVm.Scripts.Where(item => scheduledIds?.Contains(item.Id) ?? item.IsInQueue).ToList();
            if (rawQueued.Count == 0 && selection is null) return;
            initialQueued = flows is null ? GetRemainingQueuedScripts(visited, usedChildSession: false) : rawQueued;
            if (parallel == QueueEnvironment.None && !initialQueued.SequenceEqual(rawQueued))
            {
                var orderText = string.Join(" → ", initialQueued.Select(s => s.Name));
                _logHub.LogInfo("system", $"已优先合并子会话项目以复用同一子会话，执行顺序：{orderText}", "队列");
            }
        }

        if (selection is null &&
            (flows is null ? HasRemainingChildSessionTarget(initialQueued) : FirstChildSessionProject(flows) is not null) &&
            !await ConfirmMuMuBeforeChildSessionLogonAsync(isAutomatic))
        {
            _runOnly = null;
            return;
        }

        // A manual task borrows the runner but must never change the project's daily queue status.
        void SetQueueStatus(ScriptItemViewModel item, QueueItemStatus? status)
        {
            if (trackQueue) item.QueueStatus = status;
        }

        var originalQueueStatusText = QueueVm.QueueStatusText;
        if (single)
        {
            QueueVm.IsSingleRunActive = true;
            only!.IsSingleRun = true;
            _logHub.LogInfo(only.Id, $"单独运行「{only.Name}」（{only.TargetSummaryText}）。", "队列");
        }
        else
        {
            if (selection is not null)
            {
                QueueVm.ScheduledRunLabel = selection.Flow.Name;
                _logHub.LogInfo("system", $"{selection.Flow.Name} · {options!.ProjectIds}", "队列");
            }
            _activeQueueVisitedIds = visited;
            QueueVm.IsQueueRunning = true;
            if (flows is null && scheduledSlot.HasValue) _startingPlans = null;
        }
        if (AppState.Scheduling.KeepAwakeWhileRunning)
            _queueKeepAwake ??= new KeepAwakeHold("queue");
        _childController.IsAutomaticQueue = isAutomatic;
        var generation = ++_queueGeneration;
        StatusBarText = single
            ? Loc.Get("Scripts_QueueBadgeRunning")
            : Loc.Format("Main_QueueRunningCount", selection?.Flow.Steps.Count ?? initialQueued.Count);
        _queueCts = new CancellationTokenSource();
        var ct = _queueCts.Token;
        var failed = false;
        var usedChildSession = false;
        string? childSessionLoginCancelReason = null;
        string? childSessionLoginFailure = null;
        var childRelease = new QueueChildSessionRelease(DisconnectChildSessionAsync);
        async Task DisconnectQueueIfIdleAsync()
        {
            if (await childRelease.DisconnectAsync(idle: !_pipeHost.HasRunningScripts))
                usedChildSession = false;
            else if (childRelease.Error is { } error)
            {
                // Do not reuse a failed session for newly selected targets. Other devices can continue.
                failed = true;
                childSessionLoginFailure ??= error.Message;
            }
        }

        var ownedEmulators = new QueueEmulators(_emulatorManager, ct);
        var parallelPhase = flows is not null || parallel != QueueEnvironment.None;
        var queueStartedAt = DateTimeOffset.Now;
        var liveEntry = new RunHistoryEntry { IsQueueRun = trackQueue, StartedAt = queueStartedAt };
        var scheduledLog = _activeScheduledLog = scheduledSlot.HasValue && Guid.TryParseExact(liveEntry.Id, "N", out var queueId)
            ? new LogHubService.ScheduledRun(_logHub, queueId) : null;
        if (flows is null && scheduledSlot is { } queueSlot) scheduledLog?.Accepted(queueSlot);
        var runItems = liveEntry.Items;
        // The same card may have several steps, including identical tasks in different slots.
        var pendingTargets = new Dictionary<PlannedProject, ScriptItemViewModel>(ReferenceEqualityComparer.Instance);

        void RecordCancellation(ScriptItemViewModel card, PlannedProject? project = null)
        {
            visited.Add(card.Id);
            SetQueueStatus(card, QueueItemStatus.Cancelled);
            var now = DateTimeOffset.Now;
            var target = project?.Target;
            runItems.Add(new RunHistoryItem
            {
                ScriptId = card.Id, ScriptName = card.Name,
                TargetName = card.TargetSummaryFor(target),
                TargetKey = target switch
                {
                    PlanTarget.MainDesktop => QueueAttempt.KeyFor(ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop)),
                    PlanTarget.ChildSession => QueueAttempt.KeyFor(ExecutionTarget.Desktop(ExecutionSessionMode.ChildSession)),
                    null when project is not null && card.ResolveExecutionTargets() is [var onlyTarget] =>
                        QueueAttempt.KeyFor(onlyTarget),
                    _ => PlanTarget.EmulatorKey(target) is null ? null : target
                },
                TaskName = project?.Option ?? card.QueueTaskName,
                March7thAccountKey = card.March7thAccountKeyFor(target),
                StartedAt = now, EndedAt = now, Status = RunHistoryItemStatus.Cancelled, ExitCode = -1
            });
        }

        string DisconnectStatus() => Loc.Get(ct.IsCancellationRequested
            ? "Main_ChildDisconnectAfterStop"
            : runItems.Any(item => item.Status == RunHistoryItemStatus.Failed)
                ? "Main_ChildDisconnectWithFailures"
                : "Main_ChildDisconnectError");
        // Keep the live rows visible until the persisted entry reaches ReportsVm, even
        // when a later slot starts while this queue is saving its history.
        _pendingQueueHistory.Add(liveEntry);
        var skippedTargets = 0;
        var saves = new List<Task>();
        async Task SaveProgressAsync()
        {
            if (!await _runHistoryStore.TrySaveCheckpointAsync(liveEntry))
                _logHub.LogWarning("system", "暂时无法保存运行进度，后续保存将重试。", "运行报告");
        }
        void AppendResult(RunHistoryItem item)
        {
            runItems.Add(item);
            if (!single || item.ExpectedTargetCount > 1)
                saves.Add(SaveProgressAsync());
        }

        foreach (var script in initialQueued)
        {
            SetQueueStatus(script, QueueItemStatus.Pending);
            if (script.RunState == ScriptRunState.Error)
                script.RunState = ScriptRunState.Idle;
        }

        try
        {
            // Emulator targets resolve against the scanned instance list. Right after startup (auto-run on launch,
            // a wake-timer run) the first scan may still be running, and a project whose only target is an emulator
            // would be skipped as having no target.
            if (selection is null && initialQueued.Any(s => s.SupportsEmulator && !s.SupportsDesktop))
                await EmulatorVm.RefreshAsync(); // An instance may have been deleted since startup.
            else if (selection is null && initialQueued.Any(s => s.SupportsEmulator && s.SelectedEmulatorInstanceKeys.Count > 0))
                await EmulatorVm.EnsureScannedAsync();

            // Warn before any downloads. Resolve again at dispatch so the picker can still fix a pending item.
            foreach (var script in initialQueued.Where(s => s.NeedsEmulatorSelection && (flows is null ||
                flows.SelectMany(flow => flow.Projects).Any(p => p.Target is null && p.Id.Equals(s.Id, StringComparison.OrdinalIgnoreCase)))))
            {
                StatusBarText = script.EmulatorSelectionHint;
                _logHub.LogWarning(script.Id, script.EmulatorSelectionHint, "队列");
            }

            // Scoped to this queue, including overlapping plan slots. A future run checks again.
            var blockedUpdates = new QueueGitFailures(item => PendingRepair(item) is not null);
            var repaired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (flows is null) await RunPreQueueAutoUpdatesAsync(initialQueued, blockedUpdates, repaired, ct);
            if (!single)
                QueueVm.QueueStatusText = Loc.Format("Main_QueueRunningCount", selection?.Flow.Steps.Count ?? initialQueued.Count);

            IReadOnlyList<ScriptItemViewModel> PendingInCardOrder() =>
                ScriptsVm.Scripts.Where(s => (scheduledIds?.Contains(s.Id) ?? s.IsInQueue) && !visited.Contains(s.Id)).ToList();

            IReadOnlyList<ScriptItemViewModel> NextEmulatorProjects() => parallelPhase
                ? PendingInCardOrder().Where(s =>
                {
                    var required = blockedUpdates.EnvironmentsFor(s);
                    return required.HasFlag(QueueEnvironment.Emulator) && ParallelQueue.Includes(parallel, required);
                }).Take(1).ToList()
                : GetRemainingQueuedScripts(visited, usedChildSession, scheduledIds);

            async Task<bool> ConnectBeforeEmulatorsAsync(ScriptItemViewModel firstChild)
            {
                using var loginCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (firstChild.QueueTimeoutMinutes is { } minutes)
                    loginCts.CancelAfter(TimeSpan.FromMinutes(minutes));
                usedChildSession = true;
                QueueVm.QueueStatusText = Loc.Get("Main_ChildConnecting");
                try
                {
                    await _childController.EnsureConnectedWithAgentAsync(loginCts.Token);
                    return _childController.IsAgentConnected;
                }
                catch (OperationCanceledException) when (loginCts.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    childSessionLoginFailure = Loc.Format("Main_QueueTimeoutMsg", firstChild.QueueTimeoutMinutes);
                }
                catch (OperationCanceledException ex)
                {
                    if (!ct.IsCancellationRequested) childSessionLoginCancelReason = ex.Message;
                }
                catch (Exception ex)
                {
                    childSessionLoginFailure = ex.Message;
                    _logHub.LogError("child-session", $"连接子会话失败，其他项目将依次运行。{ex.Message}", "队列");
                }
                return false;
            }

            void ShowParallelProgress()
            {
                if (!parallelPhase || ct.IsCancellationRequested) return;
                var names = ScriptsVm.Scripts.Where(s => s.QueueStatus == QueueItemStatus.Running)
                    .Select(s => s.Name).ToList();
                if (names.Count > 0)
                    QueueVm.QueueStatusText = Loc.Format("Main_ParallelRunning", string.Join(" · ", names));
            }

            async Task RunProjectAsync(ScriptItemViewModel script, string? option = null,
                IReadOnlyList<string>? reservedDevices = null, ExecutionSessionMode? reservedDesktop = null,
                DateTime? batchSlot = null, string? planTarget = null)
            {
                var marchTask = script.March7thTaskId is null ? null : option ?? script.March7thTaskId;
                var updateError = blockedUpdates.ErrorFor(script, explicitRun: single && !script.AutoUpdateBeforeQueue);
                if (updateError is null && script.CanStart && marchTask is not null)
                {
                    try
                    {
                        if (marchTask != March7thTaskService.DefaultId)
                            await script.RefreshMarch7thTasksAsync().WaitAsync(ct);
                        if (!script.UsesMarch7thAdb(planTarget) && script.NeedsMarch7thAccounts)
                            await script.RefreshMarch7thAccountsAsync().WaitAsync(ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        // Leave it pending for the queue's cancellation/history pass.
                        visited.Remove(script.Id);
                        return;
                    }
                }
                var gameDay = selection?.Validate(script);
                var choice = option is null ? script.SelectedQueueTaskOption :
                    script.QueueTaskOptions.FirstOrDefault(item => item.StateValue == option);
                var taskName = choice?.Task?.ClassName ?? choice?.Instance ?? marchTask ?? choice?.MissingValue;
                var invalidTask = choice is null || choice.MissingValue is not null
                    ? Loc.Format("Scripts_MissingTask", option ?? choice?.MissingValue ?? "")
                    : script.March7thErrorFor(marchTask, planTarget);
                if (updateError is not null || !script.CanStart)
                {
                    SetQueueStatus(script, QueueItemStatus.Failed);
                    script.StatusMessage = updateError ?? (script.IsInstalled ? Loc.Get("Main_QueueSkipBusy") : Loc.Get("Main_QueueSkipNotInstalled"));
                    failed = true;
                    var now = DateTimeOffset.Now;
                    AppendResult(new RunHistoryItem
                    {
                        ScriptId = script.Id,
                        ScriptName = script.Name,
                        TargetName = script.TargetSummaryFor(planTarget),
                        TaskName = taskName,
                        March7thAccountKey = script.March7thAccountKeyFor(planTarget),
                        StartedAt = now,
                        EndedAt = now,
                        Status = RunHistoryItemStatus.Failed,
                        ExitCode = -1,
                        ErrorMessage = script.StatusMessage
                    });
                    return;
                }

                var targets = script.ResolveExecutionTargets(planTarget);
                if (planTarget is not null && targets.Count == 0)
                    invalidTask ??= Loc.Get("Plan_TargetMissing");
                // A rescan can lose a saved target, or the card can change while waiting for locks.
                // Never count a subset as the full attempt or start an unreserved device.
                if (!single && (!script.HasCompleteEmulatorSelection(targets, reservedDevices, planTarget) ||
                    (flows is not null && OfficialLauncher.Supports(script.Id) &&
                        targets.Any(t => t.Kind == ExecutionTargetKind.Desktop && t.SessionMode != reservedDesktop))))
                    invalidTask ??= Loc.Get("Plan_TargetsChanged");
                if (invalidTask is not null || targets.Count == 0)
                {
                    SetQueueStatus(script, QueueItemStatus.Failed);
                    script.RunState = ScriptRunState.Error;
                    script.StatusMessage = invalidTask ?? (script.NeedsEmulatorSelection
                        ? script.EmulatorSelectionHint : Loc.Get("Main_QueueSkipNoTarget"));
                    _logHub.LogWarning(script.Id, script.StatusMessage, "队列");
                    failed = true;
                    var now = DateTimeOffset.Now;
                    AppendResult(new RunHistoryItem
                    {
                        ScriptId = script.Id,
                        ScriptName = script.Name,
                        TargetName = targets.Count == 0 && planTarget is null ? Loc.Get("Main_TargetUnselected") : script.TargetSummaryFor(planTarget),
                        TaskName = taskName,
                        March7thAccountKey = script.March7thAccountKeyFor(planTarget),
                        StartedAt = now,
                        EndedAt = now,
                        Status = RunHistoryItemStatus.Failed,
                        ExitCode = -1,
                        ErrorMessage = script.StatusMessage
                    });
                    return;
                }

                var task = choice!.Task;
                var instance = choice.Instance;
                if (task is null && instance is null && MaaInstanceService.SupportsInstances(script.Manifest) &&
                    MaaInstanceService.ResolveDefaultInstance(script.InstallDirectory) is { } fallbackInstance)
                {
                    // MXU with no auto-run instance chosen would open and run nothing (#50).
                    _logHub.LogWarning(script.Id,
                        $"MXU 中没有设置「启动后自动执行的实例」，本次运行第一个实例「{fallbackInstance}」。可在项目卡片上选择要运行的实例。", "队列");
                    instance = fallbackInstance;
                }
                taskName ??= instance;
                var marchAccountKey = script.March7thAccountKeyFor(planTarget);
                var marchAccount = script.UsesMarch7thAdb(planTarget) ? null : script.March7thAccount;
                DailyAttemptScope ScopeFor(ExecutionTarget target, DateTimeOffset when) =>
                    DailyAttemptPolicy.Resolve(Paths, script.Id, taskName, QueueAttempt.KeyFor(target),
                        marchAccountKey, AppState, when);

                var selectedCount = targets.Count;
                if (options is { Filtered: true })
                {
                    var filtered = await DailyAttemptPolicy.FilterTargetsAsync(targets, ScopeFor, (scope, now) =>
                    {
                        var history = AttemptHistory().ToArray(); // Do not enumerate live UI lists off-thread.
                        var cleared = AppState.ClearedAttempts;
                        var projectResetHour = AppState.Scripts.GetValueOrDefault(script.Id)?.DailyResetHour;
                        return Task.Run(() => DailyAttemptPolicy.ShouldSkip(
                            options, scope, history, cleared, now, item => VerifyClaim(item, scope, projectResetHour)));
                    });
                    gameDay?.Check();
                    skippedTargets += filtered.Skipped.Count;
                    foreach (var target in filtered.Skipped)
                        _logHub.LogInfo(script.Id, Loc.Format("Main_QueueFilteredTarget", target.ShortDisplayName), "队列");
                    targets = filtered.Remaining;
                    if (targets.Count == 0)
                    {
                        SetQueueStatus(script, null);
                        script.StatusMessage = Loc.Format("Main_QueueFilteredCount", selectedCount);
                        return;
                    }
                }
                var resize = script.QueueResizeFor(planTarget);
                var taskText = task is not null
                    ? resize is null ? Loc.Format("Main_QueueTaskPart", task.ClassName) : Loc.Format("Main_QueueTaskResizePart", task.ClassName, resize)
                    : (instance ?? (marchTask is null ? null : choice.Label)) is { } label ? Loc.Format("Main_QueueTaskPart", label) : string.Empty;
                var runManifest = ManifestService.CreateQueueRunManifest(
                    script.Manifest, marchTask, selectedOkScriptTask: task is not null,
                    march7thAccount: marchAccount);
                BetterGiOneDragonService.PrepareQueueExit(runManifest, script.InstallDirectory, instance, _logHub);
                // ok-script: run the chosen task in console mode and exit when it is done.
                // MaaFramework (MXU / MFAAvalonia): run the chosen instance instead of the auto-run one.
                // BetterGI: pass the chosen One-Dragon profile name after startOneDragon.
                var arguments = task is not null
                    ? OkScriptTaskService.AppendTaskArguments(script.Manifest.Arguments, task, resize)
                    : instance is not null
                        ? BetterGiOneDragonService.SupportsProfiles(script.Manifest)
                            ? BetterGiOneDragonService.AppendProfileArgument(runManifest.Arguments, instance)
                            : MaaInstanceService.AppendInstanceArgument(runManifest.Arguments, instance)
                        : null;

                // Partial target filtering must not clear the original selection as a full success.
                var attempt = new QueueAttempt(DateTimeOffset.Now, selectedCount);
                SetQueueStatus(script, QueueItemStatus.Running);
                ShowParallelProgress();
                script.RunState = ScriptRunState.Running;
                // Optional "project started" push (off by default); not awaited so the run is not delayed.
                _ = _notificationService.NotifyProjectStartAsync(
                    script.Name, script.TargetSummaryFor(planTarget), taskName, isQueueRun: trackQueue, DateTimeOffset.Now);

                var scriptFailed = false;
                var scriptCancelled = false;
                string? lastError = null;

                // Per-project queue timeout: when it fires, scriptCt cancels the active runner (which
                // terminates the process tree) and the queue moves on to the next project.
                var timeoutMinutes = script.QueueTimeoutMinutes;
                using var timeoutCts = timeoutMinutes is { } minutes
                    ? new CancellationTokenSource(TimeSpan.FromMinutes(minutes))
                    : new CancellationTokenSource();
                using var scriptCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
                var scriptCt = scriptCts.Token;
                string? GetTimeoutError() => timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested
                    ? timeoutMinutes is { } tm ? Loc.Format("Main_QueueTimeoutMsg", tm) : Loc.Get("Main_ExecFailed")
                    : null;

                for (var tIndex = 0; tIndex < targets.Count; tIndex++)
                {
                    if (scriptCt.IsCancellationRequested)
                    {
                        // Timeout firing between targets is a failure, not a user stop.
                        if (GetTimeoutError() is { } betweenTargets)
                        {
                            scriptFailed = true;
                            lastError = betweenTargets;
                            _logHub.LogWarning(script.Id, lastError, "队列");
                        }
                        else
                        {
                            scriptCancelled = true;
                        }
                        break;
                    }

                    var target = targets[tIndex];
                    var stepPrefix = targets.Count > 1 ? $"[{tIndex + 1}/{targets.Count}] " : string.Empty;
                    var capturedTargetIndex = tIndex;
                    var targetStartedAt = DateTimeOffset.Now;
                    using var progress = _runHistoryStore.BeginTarget(script.Manifest, targetStartedAt, marchAccountKey);
                    using var stopProgress = scriptCt.Register(progress.Dispose);
                    DailyAttemptScope? requested = null;
                    int? dispatchedResetHour = null;
                    ScriptManifest OnDispatch(ScriptManifest manifest)
                    {
                        selection?.Validate(script);
                        if (target.Kind == ExecutionTargetKind.Desktop && OfficialLauncher.CommitWarning(script.Id) is { } warning)
                            _logHub.LogWarning(script.Id, warning, "官方启动器");
                        // Freeze the requested account before launch. The helper's receipt determines the day.
                        targetStartedAt = DateTimeOffset.Now;
                        requested = ScopeFor(target, targetStartedAt);
                        dispatchedResetHour = AppState.Scripts.GetValueOrDefault(script.Id)?.DailyResetHour;
                        if (gameDay != null)
                        {
                            gameDay.Check(requested.ResetHour);
                            manifest = manifest.ForGameDay(gameDay);
                        }
                        return progress.Observe(manifest, requested, scheduledLog is not null && batchSlot is { } slot
                            ? at => scheduledLog.AssistantStarted(slot, attempt.Id, capturedTargetIndex + 1, at)
                            : null, dispatchedResetHour);
                    }

                    ScriptRunResult result;
                    if (target.Kind == ExecutionTargetKind.Desktop)
                    {
                        var mode = target.SessionMode;
                        if (mode == ExecutionSessionMode.ChildSession && childSessionLoginFailure is not null)
                        {
                            result = new ScriptRunResult(script.Id, -1, WasCancelled: false, ErrorMessage: childSessionLoginFailure);
                        }
                        else if (mode == ExecutionSessionMode.ChildSession && childSessionLoginCancelReason is not null)
                        {
                            _logHub.LogInfo(script.Id, $"已跳过子会话运行：{childSessionLoginCancelReason}", "队列");
                            result = new ScriptRunResult(script.Id, -1, WasCancelled: true, ErrorMessage: childSessionLoginCancelReason);
                        }
                        else
                        {
                            if (mode == ExecutionSessionMode.ChildSession)
                            {
                                usedChildSession = true;
                            }

                            var targetText = target.ShortDisplayName;
                            script.StatusMessage = Loc.Format("Main_QueueExecutingItem", stepPrefix, taskText, targetText);
                            if (!parallelPhase || selection is not null)
                                QueueVm.QueueStatusText = Loc.Format("Main_QueueStatusExecuting", script.Name, stepPrefix, taskText, targetText);

                            PreparedScriptRun? prepared = null;
                            try
                            {
                                // Inside Child Session, omit --headless for ok-script tasks: the desktop is already
                                // isolated, and --headless can freeze ok-script before LauncherTask starts when no
                                // game window exists yet (#21).
                                var targetArguments = task is null
                                    ? arguments
                                    : OkScriptTaskService.AppendTaskArguments(
                                        script.Manifest.Arguments,
                                        task,
                                        resize,
                                        headless: mode != ExecutionSessionMode.ChildSession);
                                prepared = await _runAdapters.PrepareAsync(
                                    runManifest, script.InstallDirectory, target, targetArguments, isQueueRun: true, _logHub, scriptCt);
                                result = await _coordinator.RunAsync(OnDispatch(prepared.Manifest), mode,
                                    prepared.ArgumentsOverride, scriptCt, GetTimeoutError);
                            }
                            catch (OperationCanceledException) when (scriptCt.IsCancellationRequested)
                            {
                                result = new ScriptRunResult(script.Id, -1, WasCancelled: true);
                            }
                            catch (Exception ex)
                            {
                                _logHub.LogError(script.Id, $"准备或运行失败（{target.DisplayName}）: {ex.Message}", "队列");
                                result = new ScriptRunResult(script.Id, -1, WasCancelled: false, ErrorMessage: ex.Message);
                            }
                            finally
                            {
                                prepared?.Dispose();
                            }

                            if (mode == ExecutionSessionMode.ChildSession &&
                                result.WasCancelled &&
                                !timeoutCts.IsCancellationRequested &&
                                !ct.IsCancellationRequested &&
                                !_childController.IsAgentConnected)
                            {
                                childSessionLoginCancelReason = result.ErrorMessage ?? "已取消 Windows 子会话登录。";
                            }
                        }
                    }
                    else
                    {
                        result = await RunEmulatorTargetAsync(
                            script,
                            runManifest,
                            target.EmulatorInstance!,
                            arguments,
                            stepPrefix,
                            taskText,
                            ownedEmulators,
                            parallelPhase,
                            () => flows is not null ? null : ResolveNextEmulatorKey(NextEmulatorProjects(), targets, capturedTargetIndex),
                            GetTimeoutError,
                            OnDispatch,
                            scriptCt);
                    }

                    var targetEndedAt = DateTimeOffset.Now;
                    try { await ScriptsVm.RecordReportAsync(script, result.ReportPath); }
                    catch (Exception ex)
                    {
                        _logHub.LogWarning(script.Id, $"保存报告路径失败：{ex.Message}", "运行报告");
                    }

                    // A timeout cancellation is a failure, not a user stop.
                    var timeoutError = result.TimedOut ? result.ErrorMessage : result.WasCancelled ? GetTimeoutError() : null;
                    var wasTimeout = timeoutError is not null;
                    if (timeoutError is not null)
                    {
                        _logHub.LogWarning(script.Id, timeoutError, "队列");
                    }
                    var itemStatus = result.GetHistoryStatus(wasTimeout);
                    var row = attempt.Record(target, new RunHistoryItem
                    {
                        ScriptId = script.Id,
                        ScriptName = script.Name,
                        TargetName = target.ShortDisplayName,
                        TaskName = taskName,
                        March7thAccountKey = marchAccountKey,
                        StartedAt = targetStartedAt,
                        EndedAt = targetEndedAt,
                        Status = itemStatus,
                        ExitCode = result.ExitCode,
                        IssueCount = result.IssueCount,
                        ErrorMessage = wasTimeout
                            ? timeoutError
                            : result.ErrorMessage ?? (itemStatus == RunHistoryItemStatus.Failed ? Loc.Format("Main_ExitCodeFmt", result.ExitCode) : null),
                        ReportId = result.ReportId,
                        ReportPath = result.ReportPath
                    });
                    Task<string?>? release = null;
                    if (DailyAttemptPolicy.RecordReceipt(row, requested, result,
                        AttemptHistory(), AppState.ClearedAttempts) is { } scope)
                    {
                        if (result.WasCancelled || wasTimeout) progress.Dispose();
                        else progress.Verifying();
                        // A failure proof expires quickly. Check it before reading a potentially long replay.
                        if (itemStatus == RunHistoryItemStatus.Failed)
                            release = result.CloseClaimedClientAsync(row, scriptCt);
                        var claim = await Task.Run(() => DailyAttemptPolicy.VerifySafely(row,
                            item => VerifyClaim(item, scope, dispatchedResetHour)));
                        row.Completed = claim.Completed;
                        row.ScreenshotMatched = claim.ScreenshotMatched;
                        row.ClaimReason = claim.Reason;
                        row.PostClaimFile = claim.PostClaimFile;
                    }
                    progress.Dispose();
                    AppendResult(row);
                    if (await (release ?? result.CloseClaimedClientAsync(row, scriptCt)) is { } closeStatus)
                        _logHub.LogInfo(script.Id, closeStatus, "官方启动器");

                    if (result.WasCancelled || wasTimeout)
                    {
                        if (!wasTimeout)
                        {
                            scriptCancelled = true;
                            lastError = result.ErrorMessage;
                            break;
                        }
                        scriptFailed = true;
                        lastError = timeoutError;
                        break;
                    }

                    if (itemStatus == RunHistoryItemStatus.Failed)
                    {
                        scriptFailed = true;
                        lastError = result.ErrorMessage ?? Loc.Format("Main_ExecFailedFmt", target.ShortDisplayName, result.ExitCode);

                        if (target.Kind == ExecutionTargetKind.Desktop &&
                            target.SessionMode == ExecutionSessionMode.ChildSession)
                        {
                            if (isAutomatic)
                                _logHub.LogWarning(script.Id, lastError, Loc.Get("Sched_Title"));
                            else
                                await TryPromptRepairChildSessionIfNeededAsync();
                        }
                    }
                }

                if (scriptCancelled)
                {
                    SetQueueStatus(script, QueueItemStatus.Cancelled);
                    script.RunState = ScriptRunState.Idle;
                    script.StatusMessage = lastError ?? Loc.Get("Main_Stopped");
                    return;
                }

                if (!scriptFailed && targets.Count < selectedCount)
                {
                    SetQueueStatus(script, null);
                    script.RunState = ScriptRunState.Idle;
                    script.StatusMessage = Loc.Format("Main_QueueFilteredCount", selectedCount - targets.Count);
                }
                else if (!scriptFailed)
                {
                    SetQueueStatus(script, QueueItemStatus.Succeeded);
                    script.RunState = ScriptRunState.Idle;
                    script.StatusMessage = targets.Count > 1
                        ? Loc.Format("Main_CompletedAllTargets", targets.Count)
                        : Loc.Get("Main_CompletedExit0");
                }
                else
                {
                    failed = true;
                    SetQueueStatus(script, QueueItemStatus.Failed);
                    script.RunState = ScriptRunState.Error;
                    script.StatusMessage = lastError ?? Loc.Get("Main_ExecFailed");
                }
            }

            void ProjectFailed(PlannedProject project, Exception error)
            {
                failed = true;
                if (pendingTargets.Remove(project) || selection is not null) visited.Add(project.Id);
                var item = (selection?.Cards ?? ScriptsVm.Scripts)
                    .FirstOrDefault(s => s.Id.Equals(project.Id, StringComparison.OrdinalIgnoreCase));
                if (item is not null)
                {
                    SetQueueStatus(item, QueueItemStatus.Failed);
                    item.RunState = ScriptRunState.Error;
                    item.StatusMessage = error.Message;
                }
                var now = DateTimeOffset.Now;
                AppendResult(new RunHistoryItem
                {
                    ScriptId = project.Id, ScriptName = item?.Name ?? project.Id,
                    TaskName = project.Option, TargetName = item?.TargetSummaryFor(project.Target) ?? "",
                    March7thAccountKey = item?.March7thAccountKeyFor(project.Target),
                    StartedAt = now, EndedAt = now, Status = RunHistoryItemStatus.Failed,
                    ExitCode = -1, ErrorMessage = error.Message
                });
                _logHub.LogError(project.Id, error.Message, flows is null ? "队列" : Loc.Get("Sched_Title"));
            }

            Task RunManualAsync(ScriptItemViewModel script) =>
                ParallelQueue.RunManualProjectAsync(new(script.Id, script.QueueTaskName), visited,
                    () => RunProjectAsync(script, batchSlot: scheduledSlot), ProjectFailed, ct);

            async Task RunPlansAsync()
            {
                var dispatcher = new PlanDispatcher(id => CompletedProjects(DateTimeOffset.Now).Contains(id),
                    ProjectFailed, scheduledSlot.HasValue ? () => _ = _scheduleHandoff.PollAsync() : null)
                {
                    SkippedAsCompleted = project =>
                    {
                        if (!pendingTargets.Remove(project, out var card)) return;
                        visited.Add(card.Id);
                        if (card.QueueStatus == QueueItemStatus.Pending && !pendingTargets.ContainsValue(card))
                            SetQueueStatus(card, null);
                    }
                };
                var active = new List<Task>();
                using var prepare = new SemaphoreSlim(1, 1);

                async Task RunBatchAsync(IReadOnlyList<PlanFlow> batch, DateTime? batchSlot)
                {
                    // Appended slots share a queue, but not their dispatch time.
                    if (batchSlot is { } acceptedSlot) scheduledLog?.Accepted(acceptedSlot);
                    try
                    {
                        var projects = (selection?.Cards ?? ScriptsVm.Scripts)
                            .GroupBy(card => card.Id, StringComparer.OrdinalIgnoreCase)
                            .Where(group => group.Count() == 1)
                            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
                        // Keep missing or ambiguous cards in their own dispatcher failure boundary.
                        var entries = batch.SelectMany(flow => flow.Projects).Where(p => projects.ContainsKey(p.Id)).ToList();
                        foreach (var entry in entries)
                            pendingTargets.TryAdd(entry, projects[entry.Id]);
                        var planned = entries.Distinct().ToList();
                        var items = planned.Select(p => projects[p.Id]).Distinct().ToList();
                        foreach (var item in items)
                        {
                            scheduledIds!.Add(item.Id);
                            if (!item.IsRunning && item.QueueStatus != QueueItemStatus.Succeeded) SetQueueStatus(item, QueueItemStatus.Pending);
                        }
                        await prepare.WaitAsync(ct);
                        try
                        {
                            if (selection is null && items.Any(p => p.SupportsEmulator)) await EmulatorVm.EnsureScannedAsync();
                            if (selection is null && FirstChildSessionProject(batch) is { } child && !_childController.IsAgentConnected &&
                                childSessionLoginFailure is null && childSessionLoginCancelReason is null)
                            {
                                if (!await ConnectBeforeEmulatorsAsync(child) && !ct.IsCancellationRequested)
                                    childSessionLoginFailure ??= childSessionLoginCancelReason ?? Loc.Get("Main_ExecFailed");
                            }
                        }
                        finally { prepare.Release(); }

                        // Reserve devices and desktop input per entry: one project can run in different locations.
                        var devices = planned.ToDictionary(p => p, p => projects[p.Id].EmulatorKeysFor(p.Target).ToArray());
                        var desktops = planned.ToDictionary(p => p, p => projects[p.Id].ResolveExecutionTargets(p.Target)
                            .FirstOrDefault(t => t.Kind == ExecutionTargetKind.Desktop)?.SessionMode);
                        await dispatcher.RunAsync(batch,
                            p => devices[p],
                            async p =>
                            {
                                var item = projects[p.Id];
                                selection?.Validate(item);
                                await RunPreQueueAutoUpdatesAsync([item], blockedUpdates, repaired, ct);
                                if (ct.IsCancellationRequested) return;
                                visited.Add(item.Id);
                                try
                                {
                                    await RunProjectAsync(item, p.Option, devices[p], desktops[p], batchSlot, p.Target);
                                    // A cancelled refresh can put the card back in the pending set.
                                    if (visited.Contains(item.Id)) pendingTargets.Remove(p);
                                }
                                finally { ShowParallelProgress(); }
                            }, ct, p => desktops[p], p => (selection?.RequireCard(p.Id) ?? projects[p.Id]) is { UsesGit: true } script
                                ? new GitQueueAccess(script.Manifest.InstallDirectory, script.AutoUpdateBeforeQueue)
                                : null);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                    catch (Exception ex)
                    {
                        failed = true;
                        _logHub.LogError("system", ex.Message, Loc.Get("Sched_Title"));
                    }
                }

                void Enqueue(IReadOnlyList<PlanFlow> incoming, DateTime? slot)
                {
                    foreach (var group in incoming.GroupBy(flow => flow.ScheduledSlot ?? slot))
                        active.Add(RunBatchAsync(group.ToList(), group.Key));
                }

                // Keep the queue and its cancellation token alive until all overlapping slots finish.
                // Manual plans keep their own queue and power policy.
                _startingPlans = null;
                _appendPlans = scheduledSlot is null ? null : (incoming, slot, label) =>
                {
                    if (slot > scheduledSlot) scheduledSlot = slot;
                    QueueVm.ScheduledRunLabel = label;
                    Enqueue(incoming, slot);
                };
                try
                {
                    Enqueue(flows!, scheduledSlot);
                    while (active.Count != 0)
                    {
                        var done = await Task.WhenAny(active);
                        active.Remove(done);
                        await done;
                    }
                }
                finally
                {
                    if (scheduledSlot.HasValue) _scheduleHandoff.BeginClosing();
                    _appendPlans = null;
                }
            }

            if (flows is not null)
            {
                await RunPlansAsync();
                if (ct.IsCancellationRequested)
                    foreach (var (project, card) in pendingTargets)
                        RecordCancellation(card, project);
            }
            else if (parallelPhase)
            {
                _logHub.LogInfo("system", $"本次队列启用并行执行（{parallel}）。", "队列");
                await ParallelQueue.RunAsync(parallel, PendingInCardOrder, blockedUpdates.EnvironmentsFor, async script =>
                {
                    try { await RunManualAsync(script); }
                    finally { ShowParallelProgress(); }
                }, () => _childController.IsAgentConnected, ConnectBeforeEmulatorsAsync, ct);
                parallelPhase = false;

                if (usedChildSession && !HasRemainingChildSessionTarget(PendingInCardOrder()))
                    await DisconnectQueueIfIdleAsync();
            }

            // Plans have already accounted for their own pending entries. The card queue
            // cannot tell a skipped or failed step from another slot of the same project.
            while (flows is null)
            {
                var remaining = GetRemainingQueuedScripts(visited, usedChildSession, scheduledIds);
                if (remaining.Count == 0)
                    break;

                if (ct.IsCancellationRequested)
                {
                    foreach (var pending in remaining) RecordCancellation(pending);
                    break;
                }

                if (trackQueue)
                {
                    foreach (var pending in remaining)
                        pending.QueueStatus ??= QueueItemStatus.Pending;
                }

                await RunManualAsync(remaining[0]);

                if (usedChildSession &&
                    !HasRemainingChildSessionTarget(GetRemainingQueuedScripts(visited, usedChildSession, scheduledIds)))
                    await DisconnectQueueIfIdleAsync();
            }

            if (single)
            {
                StatusBarText = $"{only!.Name}: {only.StatusMessage}";
                return;
            }

            // Projects not reached after a stop (or left pending if disabled/completed concurrently).
            foreach (var script in ScriptsVm.Scripts.Where(s => s.QueueStatus == QueueItemStatus.Pending && (scheduledIds?.Contains(s.Id) ?? true)))
            {
                SetQueueStatus(script, ct.IsCancellationRequested ? QueueItemStatus.Cancelled : null);
            }

            if (childRelease.Error is not null)
                QueueVm.QueueStatusText = DisconnectStatus();
            else if (ct.IsCancellationRequested)
                QueueVm.QueueStatusText = Loc.Get("Main_QueueStopped");
            else if (!failed && childSessionLoginCancelReason is null && skippedTargets > 0)
                QueueVm.QueueStatusText = Loc.Format("Main_QueueFilteredCount", skippedTargets);
            else if (!failed && childSessionLoginCancelReason is null)
                QueueVm.QueueStatusText = Loc.Get("Main_QueueAllDone");
            else
                QueueVm.QueueStatusText = Loc.Get("Main_QueuePartialFailed");
            StatusBarText = QueueVm.QueueStatusText;
        }
        finally
        {
            var devicesClosed = false;
            async Task CloseDevicesAsync()
            {
                // A live edit can remove a project that was going to reuse an emulator.
                foreach (var owned in ownedEmulators.RemainingForShutdown)
                    await StopQueueEmulatorAsync(owned, EmulatorManagerService.LogScriptId);
                await childRelease.DisconnectAsync(idle: usedChildSession && !_pipeHost.HasRunningScripts, final: true);
                devicesClosed = true;
            }

            async Task<bool> ReleaseQueueAsync()
            {
                // A cancelled login skips the remaining child targets, while unrelated
                // projects can still finish. Do not power off or mark the whole day complete.
                var cancelled = ct.IsCancellationRequested || childSessionLoginCancelReason is not null;
                _childController.IsAutomaticQueue = false;
                // Release before advertising an idle queue. Saving history can yield to another run.
                _queueKeepAwake?.Dispose();
                _queueKeepAwake = null;
                _activeQueueVisitedIds = null;
                if (devicesClosed && trackQueue && flows is null)
                {
                    try { await ScriptsVm.ClearFinishedQueueEntriesAsync(runItems); }
                    catch (Exception ex)
                    {
                        failed = true;
                        _logHub.LogWarning("system", $"保存队列变更失败：{ex.Message}", "队列");
                    }
                }
                if (single)
                {
                    _runOnly = null;
                    only!.IsSingleRun = false;
                    QueueVm.QueueStatusText = originalQueueStatusText;
                    QueueVm.IsSingleRunActive = false;
                }
                else
                {
                    if (selection is not null) QueueVm.ScheduledRunLabel = null;
                    QueueVm.IsQueueRunning = false;
                }
                if (ct.IsCancellationRequested) scheduledLog?.CancelObserved();
                _activeScheduledLog = null;
                _queueCts?.Dispose();
                _queueCts = null;
                return cancelled;
            }

            bool wasCancelled;
            try
            {
                // An overlapping queue can use the live entry until all its checkpoints have settled.
                wasCancelled = await _scheduleHandoff.FinishAsync(scheduledSlot, CloseDevicesAsync, ReleaseQueueAsync);
            }
            catch (Exception error)
            {
                if (ReferenceEquals(error, childRelease.Error))
                {
                    onDisconnectFailure?.Invoke();
                    // Saving the old checkpoints can yield to the next queue. Only its owner may update the bar.
                    if (!_disposed && generation == _queueGeneration)
                    {
                        StatusBarText = DisconnectStatus();
                        if (!single) QueueVm.QueueStatusText = StatusBarText;
                    }
                }
                // A disconnect failure must not turn a partial checkpoint into a completed queue.
                try
                {
                    await Task.WhenAll(saves);
                    if (saves.Count > 0) await ReportsVm.RefreshAsync();
                }
                catch (Exception ex) { _logHub.LogWarning("system", ex.Message, Loc.Get("Sched_Title")); }
                finally { _pendingQueueHistory.Remove(liveEntry); }
                throw;
            }

            var scheduling = AppState.Scheduling;
            var finalRun = trackQueue && (ReportsVm.HasHistorySnapshot || scheduledSlot is null ||
                GroupSchedulePlanner.FindDue(scheduling, DateTime.Now) is null) &&
                GroupSchedulePlanner.AllowPower(AppState, scheduledSlot, DateTime.Now);
            var powerAction = scheduling.PowerAction;
            var powerActionScheduled = finalRun && scheduling.ShouldStartPowerCountdown(isAutomatic, wasCancelled, runItems.Count);
            var shouldExitOnSuccess = finalRun && scheduling.ShouldExitAppAfterQueue(
                wasCancelled, failed, runItems.Count, powerActionScheduled);

            if (runItems.Count > 0)
            {
                // Keep cleanup excluded until no pending write can resurrect a deleted run.
                await Task.WhenAll(saves);
                await RecordRunHistoryAsync(
                    isQueueRun: trackQueue,
                    queueStartedAt,
                    DateTimeOffset.Now,
                    wasCancelled,
                    runItems,
                    awaitNotifications: shouldExitOnSuccess,
                    entryId: liveEntry.Id);
            }

            _pendingQueueHistory.Remove(liveEntry);

            if (trackQueue && !wasCancelled && skippedTargets == 0 && runItems.Count > 0)
            {
                var completedLogicalDate = QueueAutoRunScheduler.FormatLogicalDate(
                    DailyResetSchedule.GetLogicalDate(DateTimeOffset.Now, AppState.DailyResetHour));
                if (!string.Equals(AppState.LastCompletedQueueLogicalDate, completedLogicalDate, StringComparison.Ordinal))
                {
                    AppState.LastCompletedQueueLogicalDate = completedLogicalDate;
                    await StateStore.SaveAsync(AppState);
                }
            }

            // A later run may have started and even finished while we were saving history.
            if (powerActionScheduled && !_disposed && generation == _queueGeneration && !HasRunningTasks &&
                GroupSchedulePlanner.AllowPower(AppState, scheduledSlot, DateTime.Now) &&
                powerAction == scheduling.PowerAction && scheduling.ShouldStartPowerCountdown(isAutomatic, wasCancelled, runItems.Count))
            {
                _countdownSlot = scheduledSlot;
                StartPowerCountdown(powerAction, scheduling.PowerActionCountdownSeconds);
            }
            else if (shouldExitOnSuccess && !_disposed && generation == _queueGeneration && !HasRunningTasks &&
                     GroupSchedulePlanner.AllowPower(AppState, scheduledSlot, DateTime.Now))
            {
                _logHub.LogInfo("system", Loc.Get("Sched_ExitOnSuccessLog"), Loc.Get("Common_System"));
                await SchedulingVm.SaveNowAsync();
                await NotificationsVm.SaveNowAsync();
                await MarkUserExitAsync();
                ReleasePreRunKeepAwake();
                RequestExitHandler?.Invoke();
            }
        }
    }

    /// <summary>Counts down before the post-queue power action, so the user can still cancel it.</summary>
    private void StartPowerCountdown(PostQueuePowerAction action, int seconds)
    {
        seconds = Math.Clamp(seconds, 10, 600);
        PowerCountdownVm.Start(action, seconds);
        var name = PowerCountdownViewModel.ActionName(action);
        var msg = Loc.Format("Sched_PowerCountdownLog", name, seconds);
        QueueVm.QueueStatusText = msg;
        StatusBarText = msg;
        _logHub.LogInfo("system", msg, Loc.Get("Common_System"));
        ShowPowerCountdownHandler?.Invoke(PowerCountdownVm);
        _ = SystemToastService.ShowAsync(PowerCountdownVm.Title, Loc.Format("Sched_PowerCountdownToast", name, seconds));
    }

    private async Task ExecutePowerActionAsync(PostQueuePowerAction action)
    {
        var generation = _queueGeneration;
        bool CanExecute() => !_disposed && generation == _queueGeneration && !HasRunningTasks &&
            !QueueVm.IsSingleRunActive && AppState.Scheduling.PowerAction == action &&
            GroupSchedulePlanner.AllowPower(AppState, _countdownSlot, DateTime.Now);

        if (!CanExecute())
        {
            // Something started during the countdown: never cut it off.
            _logHub.LogInfo("system", Loc.Get("Sched_PowerSkippedBusy"), Loc.Get("Common_System"));
            return;
        }

        var name = PowerCountdownViewModel.ActionName(action);
        await SchedulingVm.SaveNowAsync();
        await NotificationsVm.SaveNowAsync();
        if (action == PostQueuePowerAction.Shutdown && CanExecute())
            await MarkUserExitAsync();
        if (!CanExecute())
        {
            _logHub.LogInfo("system", Loc.Get("Sched_PowerSkippedBusy"), Loc.Get("Common_System"));
            return;
        }
        ReleasePreRunKeepAwake();
        _logHub.LogInfo("system", Loc.Format("Sched_PowerExecutingLog", name), Loc.Get("Common_System"));

        var (ok, err) = await Task.Run(() => SystemPowerService.Execute(action));
        if (!ok)
        {
            var msg = Loc.Format("Sched_PowerFailed", name, err ?? string.Empty);
            QueueVm.QueueStatusText = msg;
            StatusBarText = msg;
            _logHub.LogError("system", msg, Loc.Get("Common_System"));
        }
        else if (action is PostQueuePowerAction.Sleep or PostQueuePowerAction.Hibernate)
        {
            QueueVm.QueueStatusText = Loc.Get("Queue_Idle");
        }
    }

    /// <summary>Set by the main window: shows the always-on-top power countdown.</summary>
    public Action<PowerCountdownViewModel>? ShowPowerCountdownHandler { get; set; }

    internal void SetManagerWindow(nint handle) => _mainRunner.SetManagerWindow(handle);

    /// <summary>Set by the application host: exits the app cleanly without a confirmation dialog.</summary>
    public Action? RequestExitHandler { get; set; }

    private async Task<ScriptRunResult> RunEmulatorTargetAsync(
        ScriptItemViewModel script,
        ScriptManifest runManifest,
        EmulatorInstanceInfo instance,
        string? arguments,
        string stepPrefix,
        string taskText,
        QueueEmulators ownedEmulators,
        bool parallelPhase,
        Func<string?> resolveNextEmulatorKey,
        Func<string?> getTimeoutError,
        Func<ScriptManifest, ScriptManifest> onDispatch,
        CancellationToken ct)
    {
        var label = $"{instance.BrandName} #{instance.Index}";
        PreparedScriptRun? prepared = null;

        try
        {
            var current = await ownedEmulators.EnsureOnlineAsync(instance,
                status => Dispatcher.UIThread.Post(() =>
                {
                    EmulatorVm.UpdateInstanceInfo(instance with { Status = status });
                    if (status == EmulatorInstanceStatus.Starting)
                    {
                        script.StatusMessage = Loc.Format("Main_QueueStartingEmulator", stepPrefix, label);
                        if (!parallelPhase)
                            QueueVm.QueueStatusText = Loc.Format("Main_QueueStatusStartingEmulator", label, script.Name);
                    }
                }), ct, hideWindow: AppState.AutoHideEmulatorWindow);
            Dispatcher.UIThread.Post(() => EmulatorVm.UpdateInstanceInfo(current));

            script.StatusMessage = Loc.Format("Main_QueueExecutingItem", stepPrefix, taskText, label);
            if (!parallelPhase)
                QueueVm.QueueStatusText = Loc.Format("Main_QueueStatusExecuting", script.Name, stepPrefix, taskText, label);

            var liveTarget = ExecutionTarget.Emulator(current);
            prepared = await _runAdapters.PrepareAsync(
                runManifest, script.InstallDirectory, liveTarget, arguments, isQueueRun: true, _logHub, ct);

            return await _coordinator.RunAsync(
                onDispatch(prepared.Manifest), ExecutionSessionMode.MainDesktop, prepared.ArgumentsOverride, ct, getTimeoutError);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new ScriptRunResult(script.Id, -1, WasCancelled: true);
        }
        catch (Exception ex)
        {
            _logHub.LogError(script.Id, $"模拟器「{label}」执行失败: {ex.Message}", "队列");
            return new ScriptRunResult(script.Id, -1, WasCancelled: false, ErrorMessage: ex.Message);
        }
        finally
        {
            prepared?.Dispose();

            if (ownedEmulators.TakeForShutdown(instance.InstanceKey, resolveNextEmulatorKey()) is { } owned)
            {
                script.StatusMessage = Loc.Format("Main_QueueStoppingEmulator", stepPrefix, label);
                await StopQueueEmulatorAsync(owned, script.Id);
            }
        }
    }

    private async Task StopQueueEmulatorAsync(EmulatorInstanceInfo instance, string scriptId)
    {
        try
        {
            var stopped = await _emulatorManager.StopInstanceAsync(
                instance,
                status => Dispatcher.UIThread.Post(() =>
                    EmulatorVm.UpdateInstanceInfo(instance with { Status = status })),
                CancellationToken.None);
            Dispatcher.UIThread.Post(() => EmulatorVm.UpdateInstanceInfo(stopped));
        }
        catch (Exception ex)
        {
            _logHub.LogWarning(scriptId, $"关闭模拟器「{instance.BrandName} #{instance.Index}」时出现异常: {ex.Message}", "模拟器");
        }
    }

    private void OnQueueItemSelectionChanged(ScriptItemViewModel item)
    {
        if (QueueVm.ScheduledRunLabel is not null || !QueueVm.IsQueueRunning || _activeQueueVisitedIds is not { } visited)
            return;
        if (item.IsRunning || visited.Contains(item.Id))
            return;

        if (item.IsInQueue)
        {
            item.QueueStatus = QueueItemStatus.Pending;
            if (item.RunState == ScriptRunState.Error)
                item.RunState = ScriptRunState.Idle;
            _logHub.LogInfo("system", $"队列运行中已加入「{item.Name}」。", "队列");
        }
        else if (!item.IsInQueue)
        {
            _logHub.LogInfo("system", $"队列运行中已移出「{item.Name}」。", "队列");
        }
    }

    private IReadOnlyList<ScriptItemViewModel> GetRemainingQueuedScripts(
        HashSet<string> visited,
        bool usedChildSession, HashSet<string>? scheduledIds = null)
    {
        var childSessionActive = usedChildSession
            || _childController.IsAgentConnected
            || _childController.ConnectionState == ChildSessionConnectionState.Connected;

        return QueueExecutionOrder.SelectRemaining(
            ScriptsVm.Scripts,
            _runOnly is { } only
                ? s => ReferenceEquals(s, only) && !visited.Contains(s.Id)
                : s => (scheduledIds?.Contains(s.Id) ?? s.IsInQueue) && !visited.Contains(s.Id),
            s => s.CanStart && HasChildSessionTarget(s),
            childSessionActive);
    }

    private static string? ResolveNextEmulatorKey(
        IReadOnlyList<ScriptItemViewModel> remainingQueued,
        IReadOnlyList<ExecutionTarget> currentTargets,
        int targetIndex)
    {
        if (targetIndex + 1 < currentTargets.Count)
        {
            var next = currentTargets[targetIndex + 1];
            return next.Kind == ExecutionTargetKind.Emulator ? next.EmulatorInstance?.InstanceKey : null;
        }

        if (remainingQueued.Count > 0)
        {
            var nextTargets = remainingQueued[0].ResolveExecutionTargets();
            if (nextTargets.Count > 0 && nextTargets[0].Kind == ExecutionTargetKind.Emulator)
                return nextTargets[0].EmulatorInstance?.InstanceKey;
        }

        return null;
    }

    /// <summary>The first planned project that will run in the child session, by its plan or else by its card.</summary>
    private ScriptItemViewModel? FirstChildSessionProject(IEnumerable<PlanFlow> flows) =>
        flows.SelectMany(flow => flow.Projects)
            .Select(p => (p.Target, Script: ScriptsVm.Scripts.FirstOrDefault(s => s.Id.Equals(p.Id, StringComparison.OrdinalIgnoreCase))))
            .FirstOrDefault(p => p.Script is { CanStart: true } && HasChildSessionTarget(p.Script, p.Target)).Script;

    private static bool HasChildSessionTarget(ScriptItemViewModel script, string? planTarget = null)
        => script.ResolveExecutionTargets(planTarget).Any(t =>
            t.Kind == ExecutionTargetKind.Desktop && t.SessionMode == ExecutionSessionMode.ChildSession);

    private static bool HasRemainingChildSessionTarget(IReadOnlyList<ScriptItemViewModel> remainingQueued)
    {
        for (var i = 0; i < remainingQueued.Count; i++)
        {
            if (remainingQueued[i].CanStart && HasChildSessionTarget(remainingQueued[i]))
            {
                return true;
            }
        }

        return false;
    }

    private async Task StopQueueAsync()
    {
        QueueVm.QueueStatusText = Loc.Get("Main_QueueStopping");
        if (_queueCts is { IsCancellationRequested: false }) _activeScheduledLog?.StopRequested();
        _queueCts?.Cancel();
        await _coordinator.StopAllAsync();
    }

    private async Task RefreshChildEnvironmentAsync()
    {
        var status = await Task.Run(() => _childController.CheckEnvironment());
        var blankAllowed = _childController.IsBlankPasswordRemoteLogonAllowed;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ChildSessionVm.ApplyEnvironmentStatus(status);
            ChildSessionVm.IsBlankPasswordRemoteLogonAllowed = blankAllowed;
        });
    }

    private async Task RepairChildEnvironmentAsync()
    {
        ChildSessionVm.StatusMessage = Loc.Get("Main_ChildRepairing");
        var (success, message) = await _childController.RepairEnvironmentAsync();
        await RefreshChildEnvironmentAsync();
        ChildSessionVm.StatusMessage = message;
        StatusBarText = success ? Loc.Get("Main_ChildRepairDone") : message;

        if (success && ShowConfirmHandler is not null)
        {
            var restartNow = await Dispatcher.UIThread.InvokeAsync(() =>
                ShowConfirmHandler(
                    Loc.Get("Child_RestartPromptTitle"),
                    Loc.Format("Child_RestartPromptMessage", message),
                    Loc.Get("Child_RestartNowBtn")));
            if (restartNow)
            {
                RestartComputer();
            }
        }
    }

    private async Task TryPromptRepairChildSessionIfNeededAsync()
    {
        if (_hasPromptedChildSessionRepair || ShowConfirmHandler is null)
            return;

        var status = await Task.Run(() => _childController.CheckEnvironment());
        await Dispatcher.UIThread.InvokeAsync(() => ChildSessionVm.ApplyEnvironmentStatus(status));

        if (!status.IsSystemVersionSupported || status.IsReady)
            return;

        _hasPromptedChildSessionRepair = true;
        var details = status.DiagnosticMessages.Count > 0
            ? string.Join(Environment.NewLine, status.DiagnosticMessages)
            : Loc.Get("Child_EnvNotReady");
        var shouldRepair = await Dispatcher.UIThread.InvokeAsync(() =>
            ShowConfirmHandler(
                Loc.Get("Child_RepairPromptTitle"),
                Loc.Format("Child_RepairPromptMessage", details),
                Loc.Get("Child_RepairNowBtn")));

        if (shouldRepair)
        {
            await RepairChildEnvironmentAsync();
        }
    }

    private void RestartComputer()
    {
        try
        {
            _logHub.LogInfo("child-session", "用户确认一键修复后立即重启电脑。", "环境修复");
            Process.Start(new ProcessStartInfo
            {
                FileName = "shutdown.exe",
                Arguments = "/r /t 0",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }
        catch (Exception ex)
        {
            _logHub.LogError("child-session", $"触发系统重启失败: {ex.Message}", "环境修复");
            StatusBarText = Loc.Format("Child_RestartFailed", ex.Message);
        }
    }

    private async Task ConnectChildSessionAsync()
    {
        if (!await ConfirmMuMuBeforeChildSessionLogonAsync(isAutomatic: false))
            return;
        await ConnectChildSessionAsync(allowBlankPasswordPrompt: true);
    }

    /// <summary>
    /// MuMu closes its running emulator instances when a Child Session logs on (see <see cref="MuMuChildSessionCheck"/>)
    /// unless its remote service can be paused for the logon, as the controller does.
    /// Before a user-started run or connection asks to continue; before an automatic run only warns with a
    /// Windows notification. False when the user chose not to continue. No-op once a Child Session is logged on.
    /// </summary>
    private async Task<bool> ConfirmMuMuBeforeChildSessionLogonAsync(bool isAutomatic)
    {
        var childSessionActive = _childController.IsAgentConnected
            || _childController.ConnectionState == ChildSessionConnectionState.Connected;
        if (!MuMuChildSessionCheck.ShouldWarn(childSessionActive, MuMuChildSessionCheck.IsMuMuInstanceRunning,
                MuMuRemoteServicePause.IsServiceInstalled) ||
            MuMuChildSessionCheck.GetUuRemoteState().Client) // One more specific prompt at actual sign-in.
            return true;

        if (isAutomatic)
        {
            _logHub.LogWarning("child-session", Loc.Get("Child_MuMuWarnAutoLog"), "子会话");
            _ = SystemToastService.ShowAsync(Loc.Get("Child_MuMuWarnTitle"), Loc.Get("Child_MuMuWarnToast"));
            return true;
        }

        if (ShowConfirmHandler is null)
            return true;

        var confirmed = await ShowConfirmHandler(
            Loc.Get("Child_MuMuWarnTitle"),
            Loc.Get("Child_MuMuWarnMessage"),
            Loc.Get("Child_MuMuWarnContinueBtn"));
        if (!confirmed)
            _logHub.LogInfo("child-session", "检测到 MuMu 模拟器正在运行，用户取消了启动子会话。", "子会话");
        return confirmed;
    }

    private async Task<bool> RequestUuLogonAsync()
    {
        if (ShowConfirmHandler is null) return false;
        return await Dispatcher.UIThread.InvokeAsync(() => ShowConfirmHandler(
            Loc.Get("Child_MuMuWarnTitle"), Loc.Get("Child_UuLogonMessage"), Loc.Get("Child_MuMuWarnContinueBtn")));
    }

    private async Task ConnectChildSessionAsync(bool allowBlankPasswordPrompt)
    {
        ChildSessionVm.ConnectionState = ChildSessionConnectionState.Connecting;
        ChildSessionVm.StatusMessage = Loc.Get("Main_ChildConnecting");
        try
        {
            await _childController.ConnectAsync(showPreview: false);
            await RefreshChildEnvironmentAsync();
            ChildSessionVm.ConnectionState = ChildSessionConnectionState.Connected;
            ChildSessionVm.StatusMessage = Loc.Get("Main_ChildConnected");
        }
        catch (OperationCanceledException ex)
        {
            ChildSessionVm.ConnectionState = _childController.ConnectionState;
            ChildSessionVm.StatusMessage = ex.Message;
        }
        catch (BlankPasswordBlockedException ex) when (allowBlankPasswordPrompt && ShowConfirmHandler is not null)
        {
            ChildSessionVm.ConnectionState = ChildSessionConnectionState.Error;
            ChildSessionVm.StatusMessage = ex.Message;
            _logHub.LogWarning("child-session", $"子会话连接失败: {ex.Message}", "子会话");

            if (await RequestBlankPasswordLogonAsync())
                await ConnectChildSessionAsync(allowBlankPasswordPrompt: false);
        }
        catch (Exception ex)
        {
            ChildSessionVm.ConnectionState = ChildSessionConnectionState.Error;
            ChildSessionVm.StatusMessage = ex.Message;
            _logHub.LogError("child-session", $"子会话连接失败: {ex.Message}", "子会话");
            await TryPromptRepairChildSessionIfNeededAsync();
        }
    }

    /// <summary>
    /// Passwordless account: asks to lift the "blank passwords at console only" policy, which blocks the
    /// Child Session's local remote-desktop sign-in, and lifts it. True when sign-in can be retried.
    /// Used by the Connect button and by runs that connect the Child Session themselves.
    /// </summary>
    private async Task<bool> RequestBlankPasswordLogonAsync()
    {
        if (ShowConfirmHandler is null)
            return false;

        var allow = await Dispatcher.UIThread.InvokeAsync(() =>
            ShowConfirmHandler(
                Loc.Get("Child_BlankPasswordPromptTitle"),
                Loc.Get("Child_BlankPasswordPromptMessage"),
                Loc.Get("Child_BlankPasswordAllowBtn")));
        if (!allow)
            return false;

        var (success, message) = _childController.SetBlankPasswordRemoteLogonAllowed(true);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ChildSessionVm.IsBlankPasswordRemoteLogonAllowed = _childController.IsBlankPasswordRemoteLogonAllowed;
            if (!success)
            {
                ChildSessionVm.StatusMessage = message;
                StatusBarText = message;
            }
        });
        return success;
    }

    private async Task<bool> SetChildSessionFrameRateAsync(int fps)
    {
        var (success, message) = await Task.Run(() => _childController.SetSessionFrameRate(fps));
        if (success)
        {
            var childSessionActive = _childController.IsAgentConnected
                || _childController.ConnectionState == ChildSessionConnectionState.Connected;
            message = Loc.Format(childSessionActive ? "Child_FrameRateSetSignOut" : "Child_FrameRateSet", fps);
        }
        ChildSessionVm.StatusMessage = message;
        StatusBarText = message;
        return success;
    }

    private async Task RestoreBlankPasswordRestrictionAsync()
    {
        var (_, message) = await Task.Run(() => _childController.SetBlankPasswordRemoteLogonAllowed(false));
        ChildSessionVm.IsBlankPasswordRemoteLogonAllowed = _childController.IsBlankPasswordRemoteLogonAllowed;
        ChildSessionVm.StatusMessage = message;
        StatusBarText = message;
    }

    private async Task DisconnectChildSessionAsync()
    {
        await _childController.DisconnectAsync();
        await RefreshChildEnvironmentAsync();
        ChildSessionVm.ConnectionState = ChildSessionConnectionState.Disconnected;
        ChildSessionVm.IsPreviewVisible = false;
        ChildSessionVm.StatusMessage = Loc.Get("Main_ChildDisconnected");
    }

    private async Task LogoffOtherChildSessionsAsync()
    {
        var sessions = await Task.Run(() => _childController.EnumerateOtherUserSessions());
        if (sessions.Count == 0)
        {
            var emptyMsg = Loc.Get("Child_NoOtherSessions");
            ChildSessionVm.StatusMessage = emptyMsg;
            StatusBarText = emptyMsg;
            await RefreshChildEnvironmentAsync();
            return;
        }

        var sessionLines = string.Join(
            Environment.NewLine,
            sessions.Select(s =>
            {
                var stateLabel = s.IsDisconnected
                    ? Loc.Get("Common_Disconnected")
                    : s.IsActive
                        ? Loc.Get("Common_Connected")
                        : s.State;
                return $"• #{s.SessionId} ({stateLabel})";
            }));

        if (ShowConfirmHandler is not null)
        {
            var confirmed = await ShowConfirmHandler(
                Loc.Get("Child_LogoffOtherConfirmTitle"),
                Loc.Format("Child_LogoffOtherConfirmMsg", sessions.Count, sessionLines),
                Loc.Get("Child_LogoffOtherConfirmBtn"));
            if (!confirmed)
                return;
        }

        var (loggedOffCount, failedCount, loggedOffIds) = await _childController.LogoffOtherUserSessionsAsync(
            sessions.Select(s => s.SessionId));

        await RefreshChildEnvironmentAsync();
        if (_childController.ConnectionState == ChildSessionConnectionState.Disconnected)
        {
            ChildSessionVm.ConnectionState = ChildSessionConnectionState.Disconnected;
            ChildSessionVm.IsPreviewVisible = false;
        }

        var resultMsg = failedCount == 0
            ? Loc.Format("Child_LogoffOtherSuccess", loggedOffCount, string.Join(", ", loggedOffIds.Select(id => $"#{id}")))
            : Loc.Format("Child_LogoffOtherPartial", loggedOffCount, failedCount);

        ChildSessionVm.StatusMessage = resultMsg;
        StatusBarText = resultMsg;
    }

    private async Task RecordRunHistoryAsync(
        bool isQueueRun,
        DateTimeOffset startedAt,
        DateTimeOffset endedAt,
        bool wasCancelled,
        IReadOnlyList<RunHistoryItem> items,
        bool awaitNotifications = false,
        string? entryId = null)
    {
        try
        {
            var (outcome, summary) = RunHistoryStoreService.Summarize(isQueueRun, wasCancelled, items);
            var entry = new RunHistoryEntry
            {
                IsQueueRun = isQueueRun,
                StartedAt = startedAt,
                EndedAt = endedAt,
                Outcome = outcome,
                Summary = summary,
                Items = items.ToList()
            };
            if (entryId is not null) entry.Id = entryId;
            await _runHistoryStore.AddAsync(entry);
            ReportsVm.PrependRun(entry);
            var notifyTask = _notificationService.NotifyRunAsync(entry);
            if (awaitNotifications)
            {
                await Task.WhenAny(notifyTask, Task.Delay(TimeSpan.FromSeconds(10)));
            }
        }
        catch (Exception ex)
        {
            _logHub.LogWarning("system", $"保存运行历史失败: {ex.Message}", "运行报告");
        }
    }

    [ObservableProperty]
    private ViewModelBase _currentPage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScriptsSelected))]
    [NotifyPropertyChangedFor(nameof(IsReportsSelected))]
    [NotifyPropertyChangedFor(nameof(IsLogsSelected))]
    [NotifyPropertyChangedFor(nameof(IsChildSessionSelected))]
    [NotifyPropertyChangedFor(nameof(IsEmulatorSelected))]
    [NotifyPropertyChangedFor(nameof(IsSettingsSelected))]
    [NotifyPropertyChangedFor(nameof(IsNotificationsSelected))]
    [NotifyPropertyChangedFor(nameof(IsSchedulingSelected))]
    [NotifyPropertyChangedFor(nameof(IsAboutSelected))]
    private string _activeNavKey = "Scripts";

    [ObservableProperty]
    private string _statusBarText;

    public string WindowTitle => Loc.Format("App_WindowTitle", AppUpdateService.CurrentVersion);

    public bool IsScriptsSelected => ActiveNavKey == "Scripts";
    public bool IsReportsSelected => ActiveNavKey == "Reports";
    public bool IsLogsSelected => ActiveNavKey == "Logs";
    public bool IsChildSessionSelected => ActiveNavKey == "ChildSession";
    public bool IsEmulatorSelected => ActiveNavKey == "Emulator";
    public bool IsSettingsSelected => ActiveNavKey == "Settings";
    public bool IsNotificationsSelected => ActiveNavKey == "Notifications";
    public bool IsSchedulingSelected => ActiveNavKey == "Scheduling";
    public bool IsAboutSelected => ActiveNavKey == "About";

    [RelayCommand]
    private void SelectScripts()
    {
        ActiveNavKey = "Scripts";
        CurrentPage = ScriptsVm;
    }

    [RelayCommand]
    private void SelectScheduling()
    {
        SchedulingVm.RefreshMembers();
        SchedulingVm.RefreshWakeTimerState();
        ActiveNavKey = "Scheduling";
        CurrentPage = SchedulingVm;
    }

    [RelayCommand]
    private void SelectReports()
    {
        ActiveNavKey = "Reports";
        CurrentPage = ReportsVm;
        _ = ReportsVm.RefreshAsync();
    }

    [RelayCommand]
    private void SelectLogs()
    {
        ActiveNavKey = "Logs";
        CurrentPage = LogsVm;
    }

    [RelayCommand]
    private async Task SelectChildSessionAsync()
    {
        if (!_childSystemSupport.IsSupported)
        {
            var title = Loc.Get("Child_UnsupportedAlertTitle");
            var message = Loc.Format("Child_UnsupportedAlertMessage", _childSystemSupport.OsDisplayName);
            StatusBarText = message;
            if (ShowAlertHandler is not null)
            {
                await ShowAlertHandler(title, message);
            }
            return;
        }

        ActiveNavKey = "ChildSession";
        CurrentPage = ChildSessionVm;
        _ = RefreshChildEnvironmentAsync();
        _ = ChildSessionVm.LoadLogonTasksAsync();
    }

    [RelayCommand]
    private void SelectEmulator()
    {
        ActiveNavKey = "Emulator";
        CurrentPage = EmulatorVm;
        _ = EmulatorVm.RefreshAsync();
    }

    [RelayCommand]
    private void SelectNotifications()
    {
        ActiveNavKey = "Notifications";
        CurrentPage = NotificationsVm;
    }

    [RelayCommand]
    private void SelectSettings()
    {
        SettingsVm.Reload();
        ActiveNavKey = "Settings";
        CurrentPage = SettingsVm;
    }

    [RelayCommand]
    private void SelectAbout()
    {
        ActiveNavKey = "About";
        CurrentPage = AboutVm;
    }

    private void RefreshDailyStatus()
    {
        if (QueueVm.IsQueueRunning) return;
        var now = DateTimeOffset.Now;
        ScriptsVm.ApplyDailyRunStatus(
            DailyResetSchedule.GetLatestItemPerScriptForDay(_history, now, AppState, ProjectResetHour),
            DailyResetSchedule.GetQueueProgress(_history, now, AppState, ProjectResetHour));
    }

    private void StartDayRolloverMonitor()
    {
        _lastDayCheck = DateTimeOffset.Now;
        _dayRolloverTimer?.Stop();
        _dayRolloverTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _dayRolloverTimer.Tick += (_, _) =>
        {
            var previous = _lastDayCheck;
            var now = DateTimeOffset.Now;
            _lastDayCheck = now;
            if (DailyResetSchedule.GetLogicalDate(now, AppState.DailyResetHour) !=
                DailyResetSchedule.GetLogicalDate(previous, AppState.DailyResetHour))
            {
                _allowOnStartAutoRun = true;
                ReportsVm.Regroup();
            }
            else if ((previous.Date != now.Date || previous.Hour != now.Hour) &&
                ScriptsVm.Scripts.Any(item => !DailyResetSchedule.SameProjectDay(AppState, item.Id, previous, now, ProjectResetHour)))
                RefreshDailyStatus();
        };
        _dayRolloverTimer.Start();
    }

    private int ProjectResetHour(string id) => DailyClaimVerifier.ResolveResetHour(Paths, id, AppState);

    private HashSet<string> CompletedProjects(DateTimeOffset now) =>
        GroupSchedulePlanner.SuccessfulProjects(DispatchHistory(now), now, AppState, ProjectResetHour);

    private async Task StartPlansAsync(IReadOnlyList<PlanFlow> flows, DateTime? slot, string label)
    {
        var plan = ++_planGeneration;
        QueueVm.ScheduledRunLabel = label;
        var starting = new object();
        if (slot.HasValue) _startingPlans = starting;
        try { await RunQueueAsync(slot.HasValue, flows: flows, scheduledSlot: slot); }
        catch (Exception ex) { _logHub.LogError("system", ex.Message, Loc.Get("Sched_Title")); }
        finally
        {
            if (_startingPlans == starting) _startingPlans = null;
            // History saving may have yielded to the next plan. Never clear its live results.
            if (plan == _planGeneration && !QueueVm.IsQueueRunning) QueueVm.ScheduledRunLabel = null;
        }
    }

    /// <summary>Simple mode: run the queue as Start Queue would, with whatever it holds now.</summary>
    private async Task StartScheduledQueueAsync(DateTime slot)
    {
        var starting = new object();
        _startingPlans = starting;
        try { await RunQueueAsync(isAutomatic: true, scheduledSlot: slot); }
        catch (Exception ex) { _logHub.LogError("system", ex.Message, Loc.Get("Sched_Title")); }
        finally
        {
            if (_startingPlans == starting) _startingPlans = null;
        }
    }

    private Task EvaluateQueueTriggerAsync()
    {
        var mode = AppState.QueueStartMode;
        if (mode == QueueAutoRunMode.Scheduled)
            return _scheduleHandoff.PollAsync();

        ReleasePreRunKeepAwake();
        return mode == QueueAutoRunMode.Never ? Task.CompletedTask : EvaluateAutoRunAsync(mode);
    }

    private void StartAutoRunMonitor()
    {
        _autoRunTimer?.Stop();
        _autoRunTimer = new DispatcherTimer { Interval = GroupSchedulePlanner.PollInterval };
        _autoRunTimer.Tick += async (_, _) =>
        {
            SchedulingVm.RefreshOverview();
            await EvaluateQueueTriggerAsync();
        };
        _autoRunTimer.Start();
    }

    private async Task EvaluateAutoRunAsync(QueueAutoRunMode mode)
    {
        if (_disposed || _isAutoRunCheckActive || _scheduleHandoff.IsEvaluating) return;
        _isAutoRunCheckActive = true;
        try
        {
            var now = DateTimeOffset.Now;
            var idle = mode == QueueAutoRunMode.After15MinutesIdle
                ? SystemIdleService.GetIdleTime()
                : TimeSpan.Zero;

            var isAnyScriptBusy = ScriptsVm.Scripts.Any(s => s.IsBusy || s.IsRunning);
            var shouldRun = QueueAutoRunScheduler.ShouldTrigger(
                mode,
                _appStartedAt,
                now,
                idle,
                AppState.DailyResetHour,
                AppState.LastAutoQueueRunLogicalDate,
                hasPendingQueuedTasks: QueueVm.QueuedCount > 0,
                isQueueRunning: QueueVm.IsQueueRunning,
                isAnyScriptBusy: isAnyScriptBusy,
                allowOnStartModes: _allowOnStartAutoRun);

            if (!shouldRun) return;

            var today = DailyResetSchedule.GetLogicalDate(now, AppState.DailyResetHour);
            AppState.LastAutoQueueRunLogicalDate = QueueAutoRunScheduler.FormatLogicalDate(today);
            await StateStore.SaveAsync(AppState);

            var modeLabel = SchedulingVm.SelectedAutoRunOption?.Label ?? mode.ToString();
            _logHub.LogInfo("system", Loc.Format("Queue_AutoRunTriggeredLog", modeLabel), Loc.Get("Common_System"));
            await RunQueueAsync(isAutomatic: true);
        }
        catch (Exception ex)
        {
            _logHub.LogWarning("system", $"自动队列调度检查异常: {ex.Message}", Loc.Get("Common_System"));
        }
        finally
        {
            _isAutoRunCheckActive = false;
        }
    }

    /// <summary>
    /// Starts the queue at the scheduled times, and keeps the PC awake for a run that is about to start
    /// (after a wake timer, Windows otherwise goes back to sleep within minutes).
    /// </summary>
    private Task EvaluateScheduleAsync(bool stopped) => EvaluateScheduleAtAsync(stopped, DateTimeOffset.Now);

    private Task EvaluateScheduleAtAsync(bool stopped, DateTimeOffset timestamp)
    {
        if (_disposed || _isAutoRunCheckActive || AppState.QueueStartMode != QueueAutoRunMode.Scheduled)
            return Task.CompletedTask;
        try
        {
            var s = AppState.Scheduling;
            var now = timestamp.LocalDateTime;

            var next = ScheduledRunPlanner.NextRun(s.ActiveTimes(), now);
            var awaitWindow = TimeSpan.FromMinutes(Math.Max(s.WakeLeadMinutes, 1) + 2);
            if (ScheduledRunPlanner.IsAwaitingRun(next, now, awaitWindow))
                _preRunKeepAwake ??= new KeepAwakeHold("scheduled-run");
            else
                ReleasePreRunKeepAwake();

            var batch = GroupSchedulePlanner.FindDue(s, now);
            // An automatic queue can take more plans once preparation ends. Always consume a stop.
            var stopping = stopped || QueueVm.IsStopping;
            if (batch is null || (_startingPlans is not null && !stopping)) return Task.CompletedTask;
            var known = ScriptsVm.Scripts.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // A simple run uses the live queue. Only advanced plans can join an existing plan run.
            var append = batch.UsesQueue ? null : _appendPlans;
            var availability = batch.Availability(now,
                stopping || QueueVm.IsSingleRunActive || (append is null && QueueVm.IsQueueRunning),
                append is null ? ScriptsVm.Scripts.Select(x => x.RunState) : []);
            if (!ReportsVm.HasHistorySnapshot && !batch.UsesQueue && batch.Groups.Any(g => g.SkipCompleted))
            {
                // Do not put any await before MarkFired. Other groups keep their position.
                if (availability != ScheduledAvailability.Busy && !_readingHistory)
                    _ = RecoverHistoryAsync();
                batch = batch.WithoutHistory(now, availability);
                if (batch == null) return Task.CompletedTask;
            }
            HashSet<string>? today = ReportsVm.HasHistorySnapshot ? null : [];
            IReadOnlySet<string> CompletedAt(DateTime slot) => slot.AddMinutes(1) > now || !ReportsVm.HasHistorySnapshot
                ? today ??= CompletedProjects(timestamp)
                : GroupSchedulePlanner.SuccessfulProjects(DispatchHistory(timestamp), timestamp,
                    AppState, ProjectResetHour, new DateTimeOffset(slot));
            var decisions = batch.Decide(availability, CompletedAt, known.Contains,
                id => (today ??= CompletedProjects(timestamp)).Contains(id),
                hasQueuedProjects: batch.UsesQueue && ScriptsVm.Scripts.Any(x => x.IsInQueue));
            if (decisions.Count == 0) return Task.CompletedTask;

            batch.MarkFired();
            foreach (var decision in decisions)
            {
                _runHistoryStore.ObserveSchedule(AppState, (decision.Slot, decision.Decision));
                _logHub.LogScheduleDecision(decision.Slot, decision.Decision, decision.Slot.AddMinutes(1) <= now);
            }
            var requested = decisions.Where(d => d.Decision == ScheduleDecision.Requested).ToList();
            if (requested.Count == 0) return SaveScheduleAsync();

            var day = DailyResetSchedule.GetLogicalDate(timestamp, AppState.DailyResetHour);
            AppState.LastAutoQueueRunLogicalDate = QueueAutoRunScheduler.FormatLogicalDate(day);
            var save = SaveScheduleAsync();
            ReleasePreRunKeepAwake();
            var flows = requested.SelectMany(d => d.Flows).ToList();
            var latest = requested[^1].Slot;
            var dueText = string.Join(" / ", requested.Select(d => d.Label));
            if (batch.UsesQueue) _ = StartScheduledQueueAsync(latest);
            else if (append is not null) append(flows, latest, dueText);
            else _ = StartPlansAsync(flows, latest, dueText);
            return save;
        }
        catch (Exception ex)
        {
            Warn(ex);
            return Task.CompletedTask;
        }

        async Task SaveScheduleAsync()
        {
            try { await StateStore.SaveAsync(AppState); }
            catch (Exception ex) { Warn(ex); }
        }

        void Warn(Exception ex) =>
            _logHub.LogWarning("system", $"定时运行检查异常: {ex.Message}", Loc.Get("Common_System"));
    }

    private bool _readingHistory;

    private async Task RecoverHistoryAsync()
    {
        _readingHistory = true;
        try
        {
            // Re-evaluate the current clock and live state. Never replay an old decision.
            if (await ReportsVm.RefreshSnapshotAsync() && !_disposed)
                _ = _scheduleHandoff.PollAsync();
        }
        catch (Exception ex) { _logHub.LogWarning("system", ex.Message, Loc.Get("Sched_Title")); }
        finally { _readingHistory = false; }
    }

    private void ReleasePreRunKeepAwake()
    {
        _preRunKeepAwake?.Dispose();
        _preRunKeepAwake = null;
    }

    public bool HasRunningTasks => QueueVm.IsQueueRunning || ScriptsVm.Scripts.Any(s => s.IsRunning);

    /// <summary>
    /// Records that the app was exited after today's queue completed, so a subsequent
    /// Windows auto-start on the same logical day exits immediately.
    /// </summary>
    public async Task MarkUserExitAsync()
    {
        var now = DateTimeOffset.Now;
        if (!QueueAutoRunScheduler.HasAlreadyAutoRunToday(
                AppState.LastCompletedQueueLogicalDate,
                now,
                AppState.DailyResetHour))
        {
            return;
        }

        var today = QueueAutoRunScheduler.FormatLogicalDate(
            DailyResetSchedule.GetLogicalDate(now, AppState.DailyResetHour));
        if (!string.Equals(AppState.LastExitedAfterQueueLogicalDate, today, StringComparison.Ordinal))
        {
            AppState.LastExitedAfterQueueLogicalDate = today;
            await StateStore.SaveAsync(AppState);
        }
    }

    public async Task ShutdownAsync()
    {
        await NotificationsVm.SaveNowAsync();
        await SchedulingVm.SaveNowAsync();
        PowerCountdownVm.CancelIfActive();
        _queueCts?.Cancel();
        await _coordinator.StopAllAsync();
        await _childController.DisconnectAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loc.LanguageChanged -= OnLanguageChanged;
        _dayRolloverTimer?.Stop();
        _dayRolloverTimer = null;
        _autoRunTimer?.Stop();
        _autoRunTimer = null;
        _queueKeepAwake?.Dispose();
        ReleasePreRunKeepAwake();
        _queueCts?.Dispose();
        _mainRunner.Dispose();
        _childController.Dispose();
        _installerService.Dispose();
        _appUpdateService.Dispose();
        _mirrorChyanService.Dispose();
        _gitHubReleaseService.Dispose();
        _logHub.Dispose();
    }
}

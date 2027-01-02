using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.App.Services;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

/// <summary>A task or instance shared by manual and queued runs.</summary>
public sealed record QueueTaskOption(OkScriptTask? Task, string Label, string? Instance = null,
    string? MissingValue = null, string? March7thTaskId = null)
{
    public const string InstanceStatePrefix = "instance:";
    public static QueueTaskOption CreateRunProject() => new(null, Loc.Get("Scripts_DefaultWorkflow"));
    public static QueueTaskOption CreateDefaultInstance() => new(null, Loc.Get("Scripts_QueueDefaultInstance"));
    public static QueueTaskOption CreateInstance(string name) => new(null, name, name);

    public string StateValue => MissingValue ?? Task?.ClassName ?? March7thTaskId ??
        (Instance is null ? string.Empty : InstanceStatePrefix + Instance);

    public override string ToString() => Label;
}

/// <summary>An entry of the queue resolution dropdown; Resolution null = do not resize.</summary>
public sealed record ResolutionOption(GameResolution? Resolution, string Label)
{
    public static ResolutionOption CreateNoResize() => new(null, Loc.Get("Scripts_NoResize"));

    public static ResolutionOption For(GameResolution resolution) => new(resolution, resolution.ToString());

    public override string ToString() => Label;
}

/// <summary>An entry of the queue timeout dropdown; Minutes == 0 means no limit.</summary>
public sealed record QueueTimeoutOption(int Minutes, string Label)
{
    public static QueueTimeoutOption For(int minutes) => new(minutes, FormatLabel(minutes));

    public static string FormatLabel(int minutes)
    {
        if (minutes <= QueueTimeout.NoLimit)
            return Loc.Get("Scripts_QueueTimeoutNoLimit");
        if (minutes < 60)
            return Loc.Format("Scripts_QueueTimeoutMinutes", minutes);
        var hoursText = (minutes / 60.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        return Loc.Format("Scripts_QueueTimeoutHours", hoursText);
    }

    public override string ToString() => Label;
}

public sealed record SessionModeOption(ExecutionSessionMode Mode, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class EmulatorTargetOptionViewModel : ViewModelBase
{
    public EmulatorTargetOptionViewModel(EmulatorInstanceInfo info, bool isSelected)
    {
        Info = info;
        _isSelected = isSelected;
    }

    public EmulatorInstanceInfo Info { get; private set; }
    public string InstanceKey => Info.InstanceKey;
    public string DisplayName => $"{Info.BrandName} #{Info.Index}（{Info.Name}）";
    public string ShortName => $"{Info.BrandName} #{Info.Index}";
    public string AdbAddress => Info.AdbAddress;

    public string StatusText => Info.Status switch
    {
        EmulatorInstanceStatus.Online => Loc.Get("Emulator_StatusOnline"),
        EmulatorInstanceStatus.Starting => Loc.Get("Emulator_StatusStartingShort"),
        EmulatorInstanceStatus.Stopping => Loc.Get("Emulator_StatusStoppingShort"),
        EmulatorInstanceStatus.Offline => Loc.Get("Emulator_StatusOffline"),
        EmulatorInstanceStatus.Error => Loc.Get("Emulator_StatusError"),
        _ => Loc.Get("Common_Unknown")
    };

    [ObservableProperty]
    private bool _isSelected;

    public void UpdateInfo(EmulatorInstanceInfo info)
    {
        Info = info;
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ShortName));
        OnPropertyChanged(nameof(AdbAddress));
        OnPropertyChanged(nameof(StatusText));
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(StatusText));
    }
}

public partial class ScriptItemViewModel : ViewModelBase
{
    public ScriptManifest Manifest { get; }
    private readonly AppPaths _paths;
    private readonly bool _isChildSessionSupportedBySystem;
    private SessionModeOption _mainDesktopOption;
    private SessionModeOption _childSessionOption;

    private GameResolution? _childSessionMaxResolution;

    public ScriptItemViewModel(
        ScriptManifest manifest,
        InstalledScriptState? state,
        AppPaths paths,
        bool isChildSessionSupportedBySystem = true,
        GameResolution? childSessionMaxResolution = null)
    {
        Manifest = manifest;
        _paths = paths;
        _isChildSessionSupportedBySystem = isChildSessionSupportedBySystem;
        _childSessionMaxResolution = childSessionMaxResolution;

        var supportsChildSession = manifest.SupportsDesktop && manifest.SupportsChildSession && _isChildSessionSupportedBySystem;
        InstalledVersion = state?.InstalledVersion;
        var initialMode = state?.PreferredSessionMode is { } preferred &&
                          (preferred == ExecutionSessionMode.MainDesktop || supportsChildSession)
            ? preferred
            : manifest.DefaultSessionMode;

        _mainDesktopOption = new SessionModeOption(ExecutionSessionMode.MainDesktop, Loc.Get("Common_MainDesktop"));
        _childSessionOption = new SessionModeOption(ExecutionSessionMode.ChildSession, Loc.Get("Common_ChildSession"));
        _availableSessionModes = supportsChildSession
            ? new[] { _mainDesktopOption, _childSessionOption }
            : new[] { _mainDesktopOption };

        _selectedSessionModeOption = initialMode == ExecutionSessionMode.ChildSession && supportsChildSession
            ? _childSessionOption
            : _mainDesktopOption;

        _desktopTargetEnabled = manifest.SupportsDesktop && (state?.DesktopTargetEnabled ?? manifest.DesktopTargetEnabledByDefault);
        _savedEmulatorInstanceKeys = state?.SelectedEmulatorInstanceKeys?
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? new List<string>();

        // Do not silently choose a device for an ambiguous saved March 7th selection.
        if (IsBaah && _savedEmulatorInstanceKeys.Count > 1)
            _savedEmulatorInstanceKeys.RemoveRange(1, _savedEmulatorInstanceKeys.Count - 1);
        if (UsesSavedDesktopConnection && _savedEmulatorInstanceKeys.Count > 0)
            _desktopTargetEnabled = false;

        // Older versions read a non-null QueueTask as enrollment, including the empty string.
        _isQueueEnabled = state?.QueueTask is not null;
        _savedRunTask = state?.QueueTask ?? state?.RunTask;
        _savedMarch7thLabel = state?.March7thTaskLabel;
        _savedAccount = state?.March7thAccount;
        _dailyResetHour = state?.DailyResetHour;
        var initialTimeout = QueueTimeout.Resolve(state?.QueueTimeoutMinutes);
        _queueTimeoutOptions = BuildQueueTimeoutOptions();
        _selectedQueueTimeoutOption = _queueTimeoutOptions.First(o => o.Minutes == initialTimeout);
        _autoUpdateBeforeQueue = CanDownload && (state?.AutoUpdateBeforeQueue ?? false);
        _lastReportPath = state?.LastReportPath is { } report && File.Exists(report) ? report : null;

        GameResolution? savedResize = null;
        if (GameResolution.TryParse(state?.QueueResize, out var parsed) && parsed is not null)
        {
            savedResize = parsed;
        }
        var initialCap = EffectiveResolutionCap;
        savedResize = GameResolution.ClampToMax(savedResize, initialCap);
        _resolutionOptions = BuildResolutionOptions(savedResize, initialCap);
        _selectedResolutionOption = _resolutionOptions.First(o => o.Resolution == savedResize);
        _queueTaskOptions = new[] { QueueTaskOption.CreateRunProject() };
        _selectedQueueTaskOption = _queueTaskOptions[0];
        _statusMessage = Loc.Get("Common_Ready");

        RefreshInstallStatus();
    }

    private GameResolution? EffectiveResolutionCap =>
        SelectedSessionMode == ExecutionSessionMode.ChildSession ? _childSessionMaxResolution : null;

    private static IReadOnlyList<ResolutionOption> BuildResolutionOptions(GameResolution? extra, GameResolution? maxResolution)
    {
        var presets = GameResolution.PresetsWithin(maxResolution);
        var options = new List<ResolutionOption> { ResolutionOption.CreateNoResize() };
        options.AddRange(presets.Select(ResolutionOption.For));
        if (extra is not null
            && (maxResolution is null || extra.FitsWithin(maxResolution))
            && !presets.Contains(extra))
        {
            options.Add(ResolutionOption.For(extra));
        }
        return options;
    }

    public void UpdateChildSessionMaxResolution(GameResolution? maxResolution)
    {
        if (Equals(_childSessionMaxResolution, maxResolution))
            return;
        _childSessionMaxResolution = maxResolution;
        RefreshResolutionOptions();
    }

    private void RefreshResolutionOptions()
    {
        var cap = EffectiveResolutionCap;
        var previous = _selectedResolutionOption.Resolution;
        var clamped = GameResolution.ClampToMax(previous, cap);
        var selectionChanged = !Equals(previous, clamped);

        var wasRefreshing = IsRefreshingQueueOptions;
        if (!selectionChanged)
            IsRefreshingQueueOptions = true;
        try
        {
            ResolutionOptions = BuildResolutionOptions(clamped, cap);
            SelectedResolutionOption = ResolutionOptions.First(o => o.Resolution == clamped);
        }
        finally
        {
            IsRefreshingQueueOptions = wasRefreshing;
        }
    }

    public void RefreshLocalization()
    {
        IsRefreshingQueueOptions = true;
        try
        {
            var currentMode = SelectedSessionMode;
            _mainDesktopOption = new SessionModeOption(ExecutionSessionMode.MainDesktop, Loc.Get("Common_MainDesktop"));
            _childSessionOption = new SessionModeOption(ExecutionSessionMode.ChildSession, Loc.Get("Common_ChildSession"));
            AvailableSessionModes = SupportsChildSession
                ? new[] { _mainDesktopOption, _childSessionOption }
                : new[] { _mainDesktopOption };
            SelectedSessionModeOption = currentMode == ExecutionSessionMode.ChildSession && SupportsChildSession
                ? _childSessionOption
                : _mainDesktopOption;

            var cap = EffectiveResolutionCap;
            var currentResize = GameResolution.ClampToMax(_selectedResolutionOption.Resolution, cap);
            ResolutionOptions = BuildResolutionOptions(currentResize, cap);
            SelectedResolutionOption = ResolutionOptions.First(o => o.Resolution == currentResize);

            OnPropertyChanged(nameof(DailyResetOptions));
            OnPropertyChanged(nameof(DailyResetIndex));
            var currentTimeout = _selectedQueueTimeoutOption.Minutes;
            QueueTimeoutOptions = BuildQueueTimeoutOptions();
            SelectedQueueTimeoutOption = QueueTimeoutOptions.First(o => o.Minutes == currentTimeout);

            RebuildTaskOptions();
        }
        finally
        {
            IsRefreshingQueueOptions = false;
        }

        foreach (var emu in EmulatorTargetOptions)
        {
            emu.RefreshLocalization();
        }

        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(EmulatorPickerLabel));
        OnPropertyChanged(nameof(DesktopPickerLabel));
        OnPropertyChanged(nameof(MainDesktopLabel));
        OnPropertyChanged(nameof(CardTitle));
        OnPropertyChanged(nameof(CardSubtitle));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(TitleVersion));
        OnPropertyChanged(nameof(SourceSummary));
        OnPropertyChanged(nameof(RemoveButtonText));
        OnPropertyChanged(nameof(RemoveButtonTooltip));
        OnPropertyChanged(nameof(VersionDisplay));
        OnPropertyChanged(nameof(InstallButtonText));
        OnPropertyChanged(nameof(InstallButtonTooltip));
        OnPropertyChanged(nameof(StopTooltip));
        OnPropertyChanged(nameof(OpenUiSessionModeText));
        OnPropertyChanged(nameof(RunAloneTooltip));
        OnPropertyChanged(nameof(OpenButtonText));
        OnPropertyChanged(nameof(QueueToggleName));
        OnPropertyChanged(nameof(TaskPickerName));
        OnPropertyChanged(nameof(TaskTargetName));
        OnPropertyChanged(nameof(TaskPickerTooltip));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(QueueBadgeText));
        OnPropertyChanged(nameof(TargetSummaryText));
        OnPropertyChanged(nameof(TargetSequenceText));
        OnPropertyChanged(nameof(RunTaskName));
        OnPropertyChanged(nameof(RunTasksTooltip));
        OnPropertyChanged(nameof(HasRunTarget));
        OnPropertyChanged(nameof(NeedsEmulatorSelection));
        OnPropertyChanged(nameof(EmulatorSelectionHint));
        if (RunState == ScriptRunState.Idle && QueueStatus is null)
        {
            StatusMessage = Loc.Get("Common_Ready");
        }
    }

    public string Id => Manifest.Id;
    public string Name => Manifest.GetLocalizedName();
    // Catalog names use "Project (game)" in English and "项目（游戏）" in Chinese.
    // Keep custom names verbatim and always expose the full catalog name in the tooltip.
    private (string Title, string? Game) CardName
    {
        get
        {
            var name = Name;
            if (IsCustom) return (name, null);
            var start = name.EndsWith('）') ? name.IndexOf('（')
                : name.EndsWith(')') ? name.IndexOf(" (", StringComparison.Ordinal) : -1;
            return start > 0 ? (name[..start].TrimEnd(), name[start..^1].TrimStart(' ', '（', '(')) : (name, null);
        }
    }

    public string CardTitle => CardName.Title;
    public string CardSubtitle => HasGitRepair && RunState == ScriptRunState.Idle ? Loc.Get("Git_RepairPending")
        : !IsInstalled && !IsBusy ? StatusBadgeText
        : IsLoadingMarch7thTasks ? Loc.Get("Scripts_LoadingTasks")
        : StatusMessage == Loc.Get("Common_Ready") ? CardName.Game ?? StatusMessage : StatusMessage;

    // Git checkout versions include a branch prefix. Keep the full version and update details in the tooltip.
    public string CardVersion => !HasGitRepair && IsInstalled && InstalledVersion is { } version
        ? version[(version.LastIndexOf('@') + 1)..] : string.Empty;

    public Bitmap? Icon => ProjectIcons.Load(Manifest.IconPath);
    public bool HasIcon => Icon is not null;

    /// <summary>Stand-in for a missing icon: the first letter of the project's name.</summary>
    public string IconInitial => string.IsNullOrWhiteSpace(Name) ? "?" : char.ToUpperInvariant(Name.Trim()[0]).ToString();

    /// <summary>Version shown after the title: the installed one, with the newer release when there is one.</summary>
    public string TitleVersion => HasGitRepair || !IsInstalled
        ? string.Empty
        : HasUpdate && LatestRelease is not null
            ? $"{InstalledVersion ?? Loc.Get("Scripts_LocalLabel")} → {LatestRelease.TagName}"
            : InstalledVersion ?? string.Empty;
    /// <summary>The project's page (its GitHub repository), when the manifest names one.</summary>
    public string? HomepageUrl => Uri.TryCreate(Manifest.HomepageUrl, UriKind.Absolute, out var uri) &&
                                  uri.Scheme == Uri.UriSchemeHttps
        ? uri.AbsoluteUri
        : null;
    public bool HasHomepage => HomepageUrl is not null;

    [RelayCommand]
    private void OpenHomepage()
    {
        if (HomepageUrl is { } url)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    }

    public string Description => Manifest.GetLocalizedDescription();
    public string Category => Manifest.Category;
    public string SourceSummary => IsCustom
        ? Loc.Format("Custom_SourceSummary", ExecutablePath)
        : IsLocal
        ? $"{Loc.Get("Scripts_LocalLabel")}: {InstallDirectory}"
        : UsesGit
            ? $"Git Clone: {InstallDirectory}"
            : DescribeSource(Manifest.Source);

    public static string DescribeSource(DownloadSource source) => source.Type switch
    {
        DownloadSourceType.MirrorChyan => Loc.Format("Source_Describe_MirrorChyan", source.ResourceId),
        DownloadSourceType.Local => Loc.Get("Source_Describe_Local"),
        DownloadSourceType.GitCheckout => Loc.Get("Source_Describe_GitCheckout"),
        DownloadSourceType.GitHubRelease => Loc.Format("Source_Describe_GitHub", source.Repo),
        _ => Loc.Format("Source_Describe_DirectUrl", source.DirectUrl)
    };
    public bool RequiresAdmin => Manifest.RequiresAdmin;
    public bool UsesMirrorChyan => Manifest.Source.Type == DownloadSourceType.MirrorChyan;
    public bool IsLocal => Manifest.Source.Type == DownloadSourceType.Local;
    public bool UsesGit => Manifest.Source.Type == DownloadSourceType.GitCheckout;
    /// <summary>A script the user added from their own file: never downloaded, edited from its card.</summary>
    public bool IsCustom => Manifest.Source.Type == DownloadSourceType.Custom;
    public string RemoveButtonText => Loc.Get(IsCustom ? "Custom_Remove" : "Scripts_Uninstall");
    public string RemoveButtonTooltip => Loc.Get(IsCustom ? "Custom_RemoveTooltip" : "Scripts_UninstallTooltip");
    public bool CanDownload => !IsCustom && (!IsLocal || Manifest.GetDownloadSources().Any(s => s.Type is not (DownloadSourceType.Local or DownloadSourceType.GitCheckout or DownloadSourceType.Custom)));
    public bool SupportsDesktop => Manifest.SupportsDesktop;
    public bool SupportsChildSession => Manifest.SupportsDesktop && Manifest.SupportsChildSession && _isChildSessionSupportedBySystem;
    private bool IsBaah => Manifest.AppAdapter == ScriptAppAdapter.Baah;
    private bool UsesPcClientLabel => SupportsEmulator && !IsBaah;
    private bool SingleEmulator => IsBaah || IsMarch7th;
    private bool UsesSavedDesktopConnection => SingleEmulator || Manifest.AppAdapter == ScriptAppAdapter.M9a;
    public string EmulatorPickerLabel => Loc.Get(SingleEmulator ? "Baah_Emulator" : "Scripts_EmulatorInstancesMulti");
    public string DesktopPickerLabel => Loc.Get(IsBaah ? "Baah_SavedConnection" : "Scripts_DesktopSessionSingle");
    public string MainDesktopLabel => Loc.Get(IsBaah ? "Common_MainDesktop" : "Scripts_PcClientMainDesktop");
    public bool SupportsEmulator => Manifest.SupportsEmulator;
    public bool ShowDesktopOnlySessionPicker => SupportsDesktop && !SupportsEmulator;
    public string InstallDirectory => _paths.ResolveInstallDirectory(Manifest);
    public string ExecutablePath => _paths.ResolveExecutablePath(Manifest);

    [ObservableProperty]
    private IReadOnlyList<SessionModeOption> _availableSessionModes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSessionMode))]
    [NotifyPropertyChangedFor(nameof(IsMainDesktopSelected))]
    [NotifyPropertyChangedFor(nameof(IsChildSessionSelected))]
    [NotifyPropertyChangedFor(nameof(OpenUiSessionMode))]
    [NotifyPropertyChangedFor(nameof(OpenUiSessionModeText))]
    [NotifyPropertyChangedFor(nameof(RunAloneTooltip))]
    [NotifyPropertyChangedFor(nameof(TargetSummaryText))]
    [NotifyPropertyChangedFor(nameof(TargetSequenceText))]
    [NotifyPropertyChangedFor(nameof(RunTasksTooltip))]
    [NotifyPropertyChangedFor(nameof(RunTaskName))]
    private SessionModeOption _selectedSessionModeOption;

    partial void OnSelectedSessionModeOptionChanged(SessionModeOption value)
    {
        if (_resolutionOptions is not null)
            RefreshResolutionOptions();
    }

    public ExecutionSessionMode SelectedSessionMode => SelectedSessionModeOption.Mode;

    private bool _desktopTargetEnabled;
    private readonly List<string> _savedEmulatorInstanceKeys;
    private bool _isUpdatingTargets;

    /// <summary>Raised whenever desktop target or emulator instance selection changes due to user action.</summary>
    public event Action? TargetSelectionChanged;

    public bool DesktopTargetEnabled => SupportsDesktop && (!SupportsEmulator || _desktopTargetEnabled);

    public bool IsMainDesktopSelected
    {
        get => DesktopTargetEnabled && SelectedSessionMode == ExecutionSessionMode.MainDesktop;
        set
        {
            if (!SupportsDesktop) return;
            if (value)
            {
                SetDesktopTarget(enabled: true, ExecutionSessionMode.MainDesktop);
            }
            else if (SupportsEmulator && SelectedSessionMode == ExecutionSessionMode.MainDesktop && _desktopTargetEnabled)
            {
                SetDesktopTarget(enabled: false, SelectedSessionMode);
            }
        }
    }

    public bool IsChildSessionSelected
    {
        get => DesktopTargetEnabled && SupportsChildSession && SelectedSessionMode == ExecutionSessionMode.ChildSession;
        set
        {
            if (!SupportsChildSession) return;
            if (value)
            {
                SetDesktopTarget(enabled: true, ExecutionSessionMode.ChildSession);
            }
            else if (SupportsEmulator && SelectedSessionMode == ExecutionSessionMode.ChildSession && _desktopTargetEnabled)
            {
                SetDesktopTarget(enabled: false, SelectedSessionMode);
            }
        }
    }

    private void SetDesktopTarget(bool enabled, ExecutionSessionMode mode)
    {
        var changed = _desktopTargetEnabled != enabled || SelectedSessionMode != mode;
        if (!changed) return;

        _isUpdatingTargets = true;
        try
        {
            if (enabled && UsesSavedDesktopConnection)
            {
                _savedEmulatorInstanceKeys.Clear();
                foreach (var option in EmulatorTargetOptions)
                    option.IsSelected = false;
            }
            _desktopTargetEnabled = enabled;
            SelectedSessionModeOption = mode == ExecutionSessionMode.ChildSession && SupportsChildSession
                ? _childSessionOption
                : _mainDesktopOption;
            NotifyTargetPropertiesChanged();
        }
        finally
        {
            _isUpdatingTargets = false;
        }

        TargetSelectionChanged?.Invoke();
    }

    public ObservableCollection<EmulatorTargetOptionViewModel> EmulatorTargetOptions { get; } = new();

    public bool HasNoEmulatorOptions => EmulatorTargetOptions.Count == 0;

    public Func<Task>? RefreshEmulatorsHandler { get; set; }

    [RelayCommand]
    private async Task RefreshEmulatorsAsync()
    {
        if (RefreshEmulatorsHandler is not null)
        {
            await RefreshEmulatorsHandler();
        }
    }

    public IReadOnlyList<string> SelectedEmulatorInstanceKeys => _savedEmulatorInstanceKeys;

    public string TargetSummaryText
    {
        get
        {
            var targets = ResolveExecutionTargets();
            if (targets.Count == 0)
                return Loc.Get(NeedsEmulatorSelection ? "Scripts_SelectEmulator" : "Scripts_TargetSelect");

            var hasDesktop = targets.Any(t => t.Kind == ExecutionTargetKind.Desktop);
            var emulators = targets.Where(t => t.Kind == ExecutionTargetKind.Emulator).ToList();

            if (hasDesktop && emulators.Count == 0)
                return FormatDesktopTargetLabel(SelectedSessionMode, UsesPcClientLabel);

            if (!hasDesktop && emulators.Count == 1)
                return emulators[0].ShortDisplayName;

            if (!hasDesktop)
                return Loc.Format("Scripts_TargetEmulatorsCount", emulators.Count);

            return Loc.Format("Scripts_TargetDesktopAndEmulators", FormatDesktopTargetLabel(SelectedSessionMode, UsesPcClientLabel), emulators.Count);
        }
    }

    public string TargetSequenceText
    {
        get
        {
            var targets = ResolveExecutionTargets();
            if (targets.Count == 0)
                return NeedsEmulatorSelection ? EmulatorSelectionHint : Loc.Get("Scripts_TargetNone");

            return Loc.Format("Scripts_TargetOrder", string.Join(" → ", targets.Select(t => t.ShortDisplayName)));
        }
    }

    /// <summary>The places a task plan can choose for this project instead of the targets on its card.</summary>
    public IEnumerable<PlanOption> PlanTargetOptions
    {
        get
        {
            if (SupportsDesktop)
                yield return new(PlanTarget.MainDesktop, FormatDesktopTargetLabel(ExecutionSessionMode.MainDesktop, UsesPcClientLabel));
            if (SupportsChildSession)
                yield return new(PlanTarget.ChildSession, FormatDesktopTargetLabel(ExecutionSessionMode.ChildSession, UsesPcClientLabel));
            if (!SupportsEmulator) yield break;
            foreach (var option in EmulatorTargetOptions)
                yield return new(PlanTarget.Emulator(option.InstanceKey), option.DisplayName);
        }
    }

    /// <summary>Emulator instances to reserve for a run, with the card's selection when the plan sets no target.</summary>
    public IReadOnlyList<string> EmulatorKeysFor(string? planTarget) =>
        planTarget is null ? _savedEmulatorInstanceKeys
        : PlanTarget.EmulatorKey(planTarget) is { } key ? [key] : [];

    public string TargetSummaryFor(string? planTarget) =>
        planTarget is null ? TargetSummaryText
        : ResolveExecutionTargets(planTarget) is [var target] ? target.ShortDisplayName
        : Loc.Format("Plan_TargetMissingLabel", PlanTarget.EmulatorKey(planTarget) ?? planTarget);

    /// <summary>Resize for a run, never larger than the child session it is planned to run in.</summary>
    public GameResolution? QueueResizeFor(string? planTarget) => planTarget == PlanTarget.ChildSession
        ? GameResolution.ClampToMax(QueueResize, _childSessionMaxResolution)
        : QueueResize;

    /// <param name="planTarget">
    /// A <see cref="PlanTarget"/> key that replaces the card's selection. Nothing is returned when that place is
    /// not available, so the run fails visibly instead of starting somewhere the user did not choose.
    /// </param>
    public IReadOnlyList<ExecutionTarget> ResolveExecutionTargets(string? planTarget = null)
    {
        if (planTarget is not null)
        {
            if (planTarget == PlanTarget.MainDesktop && SupportsDesktop)
                return [ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop, isPcClient: UsesPcClientLabel)];
            if (planTarget == PlanTarget.ChildSession && SupportsChildSession)
                return [ExecutionTarget.Desktop(ExecutionSessionMode.ChildSession, isPcClient: UsesPcClientLabel)];
            return SupportsEmulator && PlanTarget.EmulatorKey(planTarget) is { } key &&
                EmulatorTargetOptions.FirstOrDefault(o => string.Equals(o.InstanceKey, key, StringComparison.OrdinalIgnoreCase)) is { } planned
                ? [ExecutionTarget.Emulator(planned.Info)] : [];
        }

        var list = new List<ExecutionTarget>();
        if (DesktopTargetEnabled)
        {
            list.Add(ExecutionTarget.Desktop(SelectedSessionMode, isPcClient: UsesPcClientLabel));
        }

        if (SupportsEmulator)
        {
            foreach (var opt in EmulatorTargetOptions)
            {
                if (opt.IsSelected)
                    list.Add(ExecutionTarget.Emulator(opt.Info));
            }
        }

        return list;
    }

    public bool HasCompleteEmulatorSelection(IReadOnlyList<ExecutionTarget> targets, IReadOnlyList<string>? reserved,
        string? planTarget = null)
    {
        if (!SupportsEmulator) return true;
        var available = targets.Where(t => t.Kind == ExecutionTargetKind.Emulator)
            .Select(t => t.EmulatorInstance!.InstanceKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return available.SetEquals(EmulatorKeysFor(planTarget)) && (reserved is null || available.SetEquals(reserved));
    }

    public void SyncEmulatorInstances(IReadOnlyList<EmulatorInstanceInfo> instances)
    {
        if (!SupportsEmulator) return;

        _isUpdatingTargets = true;
        try
        {
            var selectedSet = new HashSet<string>(_savedEmulatorInstanceKeys, StringComparer.OrdinalIgnoreCase);
            var existingByKey = EmulatorTargetOptions.ToDictionary(o => o.InstanceKey, StringComparer.OrdinalIgnoreCase);
            var incomingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var info in instances)
            {
                if (IsMarch7th && info.Type != EmulatorType.MuMu) continue;
                incomingKeys.Add(info.InstanceKey);
                if (existingByKey.TryGetValue(info.InstanceKey, out var existing))
                {
                    existing.UpdateInfo(info);
                    existing.IsSelected = selectedSet.Contains(info.InstanceKey);
                }
                else
                {
                    var option = new EmulatorTargetOptionViewModel(info, selectedSet.Contains(info.InstanceKey));
                    option.PropertyChanged += (_, e) =>
                    {
                        if (e.PropertyName == nameof(EmulatorTargetOptionViewModel.IsSelected) && !_isUpdatingTargets)
                        {
                            OnEmulatorOptionToggled(option);
                        }
                    };
                    EmulatorTargetOptions.Add(option);
                }
            }

            for (var i = EmulatorTargetOptions.Count - 1; i >= 0; i--)
            {
                if (!incomingKeys.Contains(EmulatorTargetOptions[i].InstanceKey))
                {
                    EmulatorTargetOptions.RemoveAt(i);
                }
            }

            OnPropertyChanged(nameof(HasNoEmulatorOptions));
            NotifyTargetPropertiesChanged();
        }
        finally
        {
            _isUpdatingTargets = false;
        }
    }

    private void OnEmulatorOptionToggled(EmulatorTargetOptionViewModel option)
    {
        if (option.IsSelected)
        {
            if (UsesSavedDesktopConnection)
                _desktopTargetEnabled = false;
            if (SingleEmulator)
            {
                _isUpdatingTargets = true;
                try
                {
                    _savedEmulatorInstanceKeys.Clear();
                    foreach (var other in EmulatorTargetOptions)
                        if (other != option) other.IsSelected = false;
                }
                finally { _isUpdatingTargets = false; }
            }
            if (!_savedEmulatorInstanceKeys.Contains(option.InstanceKey, StringComparer.OrdinalIgnoreCase))
                _savedEmulatorInstanceKeys.Add(option.InstanceKey);
        }
        else
        {
            _savedEmulatorInstanceKeys.RemoveAll(k => string.Equals(k, option.InstanceKey, StringComparison.OrdinalIgnoreCase));
        }

        NotifyTargetPropertiesChanged();
        TargetSelectionChanged?.Invoke();
    }

    private void NotifyTargetPropertiesChanged()
    {
        if (IsMarch7th)
        {
            OnPropertyChanged(nameof(ShowMarch7thAccounts));
            NotifyAccountValidation();
        }
        OnPropertyChanged(nameof(DesktopTargetEnabled));
        OnPropertyChanged(nameof(IsMainDesktopSelected));
        OnPropertyChanged(nameof(IsChildSessionSelected));
        OnPropertyChanged(nameof(OpenUiSessionMode));
        OnPropertyChanged(nameof(OpenUiSessionModeText));
        OnPropertyChanged(nameof(RunAloneTooltip));
        OnPropertyChanged(nameof(TargetSummaryText));
        OnPropertyChanged(nameof(TargetSequenceText));
        OnPropertyChanged(nameof(RunTaskName));
        OnPropertyChanged(nameof(RunTasksTooltip));
        OnPropertyChanged(nameof(HasRunTarget));
        OnPropertyChanged(nameof(NeedsEmulatorSelection));
        OnPropertyChanged(nameof(EmulatorSelectionHint));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionDisplay))]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    [NotifyPropertyChangedFor(nameof(InstallButtonTooltip))]
    [NotifyPropertyChangedFor(nameof(ShowInstallButton))]
    [NotifyPropertyChangedFor(nameof(TitleVersion))]
    [NotifyPropertyChangedFor(nameof(CardVersion))]
    private string? _installedVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VersionDisplay))]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    [NotifyPropertyChangedFor(nameof(InstallButtonTooltip))]
    [NotifyPropertyChangedFor(nameof(ShowInstallButton))]
    [NotifyPropertyChangedFor(nameof(TitleVersion))]
    private ReleaseInfo? _latestRelease;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    [NotifyPropertyChangedFor(nameof(InstallButtonTooltip))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(VersionDisplay))]
    [NotifyPropertyChangedFor(nameof(ShowInstallButton))]
    [NotifyPropertyChangedFor(nameof(TitleVersion))]
    [NotifyPropertyChangedFor(nameof(CardVersion))]
    [NotifyPropertyChangedFor(nameof(CardSubtitle))]
    private bool _isInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSubtitle))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(ShowInstallButton))]
    [NotifyPropertyChangedFor(nameof(IsCardError))]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    [NotifyPropertyChangedFor(nameof(ShowOpenSlotStop))]
    [NotifyPropertyChangedFor(nameof(CanEditRunSettings))]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    private ScriptRunState _runState = ScriptRunState.Idle;

    partial void OnRunStateChanged(ScriptRunState oldValue, ScriptRunState newValue)
    {
        // Instances/profiles are made in the launcher itself (e.g. after 打开): list them again once it stops running.
        if (oldValue == ScriptRunState.Running && newValue != ScriptRunState.Running &&
            IsInstalled && !HasOneTimeTasks &&
            (MaaInstanceService.SupportsInstances(Manifest) || BetterGiOneDragonService.SupportsProfiles(Manifest)))
            RefreshOneTimeTasks();
    }

    [ObservableProperty]
    private double _progressPercent;

    /// <summary>report.html of the latest run; null until a run wrote one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    [NotifyPropertyChangedFor(nameof(ReportTooltip))]
    private string? _lastReportPath;

    public bool HasReport => LastReportPath is not null;

    public string ReportTooltip => Loc.Get(HasReport ? "Scripts_RunReportTooltip" : "Scripts_NoReportYet");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSubtitle))]
    private string _statusMessage;

    public bool IsBusy => RunState is ScriptRunState.CheckingUpdate or ScriptRunState.Installing
        or ScriptRunState.Stopping or ScriptRunState.Uninstalling;
    public bool IsRunning => RunState == ScriptRunState.Running;
    public bool CanStart => IsInstalled && RunState is ScriptRunState.Idle or ScriptRunState.Error;
    public bool CanStop => RunState == ScriptRunState.Running;
    public bool CanRemove => !IsBusy && !IsRunning;

    public bool HasUpdate =>
        LatestRelease is not null &&
        (!IsInstalled || AppUpdateService.IsUpdateAvailable(InstalledVersion, LatestRelease.Version));

    public string VersionDisplay
    {
        get
        {
            var local = IsInstalled ? (InstalledVersion ?? Loc.Get("Scripts_InstalledLocal")) : Loc.Get("Scripts_BadgeNotInstalled");
            return LatestRelease is null
                ? local
                : Loc.Format("Scripts_LatestVersionFmt", local, LatestRelease.TagName);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInstallButton))]
    [NotifyPropertyChangedFor(nameof(InstallButtonText))]
    [NotifyPropertyChangedFor(nameof(InstallButtonTooltip))]
    [NotifyPropertyChangedFor(nameof(CardSubtitle))]
    [NotifyPropertyChangedFor(nameof(CardVersion))]
    [NotifyPropertyChangedFor(nameof(TitleVersion))]
    private bool _hasGitRepair;

    public string InstallButtonText => HasGitRepair ? Loc.Get("Git_RepairButton") : !IsInstalled
        ? Loc.Get("Scripts_InstallBtn")
        : HasUpdate ? Loc.Get("Scripts_UpdateBtn") : Loc.Get("Scripts_ReinstallBtn");

    public string InstallButtonTooltip => HasGitRepair ? Loc.Get("Git_RepairTip") : Loc.Format(
        !IsInstalled ? "Scripts_InstallTip" : HasUpdate ? "Scripts_UpdateTip" : "Scripts_ReinstallTip", Name);

    public string StopTooltip => Loc.Format("Scripts_StopTip", Name);

    public ExecutionSessionMode OpenUiSessionMode =>
        IsChildSessionSelected ? ExecutionSessionMode.ChildSession : ExecutionSessionMode.MainDesktop;

    public string OpenUiSessionModeText => FormatSessionMode(OpenUiSessionMode);

    public string OpenButtonText => Loc.Get(IsCustom ? "Scripts_Launch" : "Scripts_RunAlone");
    public string RunAloneTooltip => Loc.Format(IsCustom ? "Scripts_LaunchTip" : "Scripts_RunAloneTip", Name, OpenUiSessionModeText);
    public string QueueToggleName => $"{Name} · {Loc.Get("Scripts_QueueToggleName")}";
    public string TaskPickerName => $"{Name} · {Loc.Get("Scripts_TaskLabel")}";
    public string TaskTargetName => $"{Name} · {Loc.Get("Scripts_TaskTarget")}";
    public bool HasRunTarget => DesktopTargetEnabled || (SupportsEmulator && EmulatorTargetOptions.Any(o => o.IsSelected));
    public bool NeedsEmulatorSelection => SupportsEmulator && !SupportsDesktop && !HasRunTarget;
    public string EmulatorSelectionHint => Loc.Format("Scripts_SelectEmulatorFor", Name);
    public bool HasValidTask => _selectedQueueTaskOption.MissingValue is null && March7thAccountError is null;
    public string RunTaskName => Loc.Format("Scripts_RunTasksTip", Name, _selectedQueueTaskOption.Label, TargetSequenceText);
    public string RunTasksTooltip => _selectedQueueTaskOption.MissingValue is not null ? _selectedQueueTaskOption.Label
        : March7thAccountError is { } error ? error
        : !HasRunTarget ? TargetSequenceText
        : RunTaskName;

    [ObservableProperty]
    private bool _showRunSettings;

    [RelayCommand]
    private void ToggleRunSettings() => ShowRunSettings = !ShowRunSettings;

    public bool CanEditRunSettings => !IsBusy && !IsRunning && !IsSingleRun;

    public string TaskPickerTooltip => Loc.Get(
        !HasOneTimeTasks && BetterGiOneDragonService.SupportsProfiles(Manifest)
            ? "Scripts_QueueBetterGiProfileTooltip"
            : !HasOneTimeTasks && MaaInstanceService.SupportsInstances(Manifest)
                ? "Scripts_QueueInstanceTooltip"
                : "Scripts_QueueTaskTooltip");

    /// <summary>A manual task uses the Run task slot for Stop.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOpenSlotStop))]
    [NotifyPropertyChangedFor(nameof(CanEditRunSettings))]
    private bool _isSingleRun;

    /// <summary>Show Stop here for an interactive launch or a queue entry.</summary>
    public bool ShowOpenSlotStop => CanStop && !IsSingleRun;

    public bool ShowInstallButton => CanDownload && (HasGitRepair ? !IsRunning : !IsInstalled || HasUpdate);

    /// <summary>True while the card is being dragged to a new position.</summary>
    [ObservableProperty]
    private bool _isDragging;

    public string StatusBadgeText => RunState switch
    {
        ScriptRunState.Running => Loc.Get("Scripts_BadgeRunning"),
        ScriptRunState.Installing => Loc.Get("Scripts_BadgeInstalling"),
        ScriptRunState.CheckingUpdate => Loc.Get("Scripts_BadgeChecking"),
        ScriptRunState.Stopping => Loc.Get("Scripts_BadgeStopping"),
        ScriptRunState.Uninstalling => Loc.Get("Scripts_BadgeUninstalling"),
        ScriptRunState.Error => Loc.Get("Scripts_BadgeError"),
        _ => IsInstalled ? Loc.Get("Scripts_BadgeInstalled") : Loc.Get("Scripts_BadgeNotInstalled")
    };

    public void RefreshInstallStatus()
    {
        IsInstalled = File.Exists(ExecutablePath);
        RefreshOneTimeTasks();
    }

    /// <summary>One-time tasks from the ok-script project's config.py; empty for other projects.</summary>
    public IReadOnlyList<OkScriptTask> OneTimeTasks { get; private set; } = Array.Empty<OkScriptTask>();

    public bool HasOneTimeTasks => OneTimeTasks.Count > 0;

    /// <summary>Saved instances of a MaaFramework launcher (MXU / MFAAvalonia) started with --autostart; empty otherwise.</summary>
    public IReadOnlyList<string> MaaInstances { get; private set; } = Array.Empty<string>();

    public bool HasMaaInstances => MaaInstances.Count > 0;

    // Enrollment is independent of the selection used for automation.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInQueue))]
    private bool _isQueueEnabled;

    partial void OnIsQueueEnabledChanged(bool value)
    {
        if (!IsRunning) QueueStatus = null;
    }

    private string? _savedRunTask;
    private string? _savedMarch7thLabel;
    private IReadOnlyList<March7thTask>? _march7thTasks;
    private Task? _march7thRefresh;
    private bool IsMarch7th => !IsCustom && Id.Equals(March7thQueueArguments.ScriptId, StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CardSubtitle))]
    private bool _isLoadingMarch7thTasks;

    /// <summary>True while the dropdown options are rebuilt, so the rebuild is not saved as a user choice.</summary>
    public bool IsRefreshingQueueOptions { get; private set; }

    [ObservableProperty]
    private IReadOnlyList<QueueTaskOption> _queueTaskOptions;

    private QueueTaskOption _selectedQueueTaskOption;

    /// <summary>The queue task choice. Null writes (the ComboBox clearing while its list changes or hides) are ignored.</summary>
    public QueueTaskOption? SelectedQueueTaskOption
    {
        get => _selectedQueueTaskOption;
        set
        {
            if (value is null || Equals(value, _selectedQueueTaskOption)) return;
            // Record the choice before PropertyChanged fires: its handler saves the state.
            if (!IsRefreshingQueueOptions)
            {
                _savedRunTask = value.StateValue;
                if (value.March7thTaskId is not null)
                    _savedMarch7thLabel = value.Label;
                if (IsInQueue && !IsRunning)
                    QueueStatus = null;
            }
            SetProperty(ref _selectedQueueTaskOption, value);
            OnPropertyChanged(nameof(March7thAccountTip));
            OnPropertyChanged(nameof(ShowResolution));
            OnPropertyChanged(nameof(HasValidTask));
            OnPropertyChanged(nameof(RunTaskName));
            OnPropertyChanged(nameof(RunTasksTooltip));
        }
    }

    public bool ShowTaskPicker => QueueTaskOptions.Count > 1 || HasOneTimeTasks || (IsMarch7th && IsInstalled);

    public IReadOnlyList<string> DailyResetOptions =>
        [DailyClaimVerifier.ProfileResetHour(_paths, Id) is { } profileHour
            ? Loc.Format("Scripts_ResetProfile", DailyResetSchedule.FormatResetHour(profileHour))
            : Loc.Get("Scripts_ResetInherit"),
         .. Enumerable.Range(0, 24).Select(hour => Loc.Format("Scripts_ResetHour", DailyResetSchedule.FormatResetHour(hour)))];

    private int? _dailyResetHour;
    public int? DailyResetHour => _dailyResetHour;

    // Index zero inherits the profile or global hour. Ignore transient deselection on language changes.
    public int DailyResetIndex
    {
        get => (_dailyResetHour ?? -1) + 1;
        set
        {
            if (IsRefreshingQueueOptions || value is < 0 or > 24 || value == DailyResetIndex) return;
            _dailyResetHour = value == 0 ? null : value - 1;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DailyResetHour));
        }
    }

    // ---- Queue: per-project run timeout dropdown ----

    private static IReadOnlyList<QueueTimeoutOption> BuildQueueTimeoutOptions() =>
        QueueTimeout.Presets.Select(QueueTimeoutOption.For).ToArray();

    [ObservableProperty]
    private IReadOnlyList<QueueTimeoutOption> _queueTimeoutOptions;

    private QueueTimeoutOption _selectedQueueTimeoutOption;

    /// <summary>The queue timeout choice. Null writes (during ComboBox rebuilds) are ignored.</summary>
    public QueueTimeoutOption? SelectedQueueTimeoutOption
    {
        get => _selectedQueueTimeoutOption;
        set
        {
            if (value is null || Equals(value, _selectedQueueTimeoutOption)) return;
            if (SetProperty(ref _selectedQueueTimeoutOption, value))
            {
                OnPropertyChanged(nameof(QueueTimeoutStateValue));
                OnPropertyChanged(nameof(QueueTimeoutMinutes));
            }
        }
    }

    /// <summary>Value saved in <see cref="InstalledScriptState.QueueTimeoutMinutes"/> (0 = no limit).</summary>
    public int QueueTimeoutStateValue => _selectedQueueTimeoutOption.Minutes;

    /// <summary>The active timeout in minutes for queue runs; null = no limit.</summary>
    public int? QueueTimeoutMinutes => QueueTimeout.ToActiveMinutes(_selectedQueueTimeoutOption.Minutes);

    /// <summary>When true, check and install updates for this project automatically before the queue runs.</summary>
    [ObservableProperty]
    private bool _autoUpdateBeforeQueue;


    [ObservableProperty]
    private IReadOnlyList<ResolutionOption> _resolutionOptions;

    private ResolutionOption _selectedResolutionOption;

    public ResolutionOption? SelectedResolutionOption
    {
        get => _selectedResolutionOption;
        set
        {
            if (value is not null) SetProperty(ref _selectedResolutionOption, value);
        }
    }

    public bool IsInQueue => IsQueueEnabled;
    public OkScriptTask? QueueTask => _selectedQueueTaskOption.Task;

    /// <summary>The MaaFramework instance to run with <c>-i</c>; null = the launcher's auto-run instance.</summary>
    public string? QueueInstance => _selectedQueueTaskOption.Instance;

    // Retain a missing ID so a later queue run can retry discovery and history keeps the right task.
    public string? March7thTaskId => IsMarch7th ? RunTaskStateValue : null;
    public string? March7thTaskLabel => _selectedQueueTaskOption.March7thTaskId is null ? null : _selectedQueueTaskOption.Label;

    /// <summary>Stable task identifier for history, daily completion and notifications.</summary>
    public string? QueueTaskName => QueueTask?.ClassName ?? QueueInstance ?? March7thTaskId;
    public GameResolution? QueueResize => QueueTask is null ? null : _selectedResolutionOption.Resolution;
    public bool ShowResolution => QueueTask is not null;

    public string RunTaskStateValue => _selectedQueueTaskOption.StateValue;
    public string? QueueTaskStateValue => IsInQueue ? RunTaskStateValue : null;
    public string? QueueResizeStateValue => _selectedResolutionOption.Resolution?.ToString();

    /// <summary>Result of this project in the current/last queue run; null = not run yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueBadgeText))]
    [NotifyPropertyChangedFor(nameof(IsQueueCompleted))]
    [NotifyPropertyChangedFor(nameof(IsCardError))]
    private QueueItemStatus? _queueStatus;

    /// <summary>Failed in the queue or ended in an error state (and not currently running): red indicator.</summary>
    public bool IsCardError => !IsRunning && (QueueStatus == QueueItemStatus.Failed || RunState == ScriptRunState.Error);

    /// <summary>A later manual launch or task must not undo today’s queue completion.</summary>
    public bool IsQueueCompleted => QueueStatus == QueueItemStatus.Succeeded;

    /// <summary>
    /// Header shown above this card when it is the first of its group ("In queue · 2" / "Not in queue · 4");
    /// null for the other cards. Set by <see cref="ScriptsViewModel"/> whenever the list or the groups change.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGroupHeader))]
    private string? _groupHeaderText;

    public bool ShowGroupHeader => GroupHeaderText is not null;

    public string QueueBadgeText => QueueStatus switch
    {
        QueueItemStatus.Running => Loc.Get("Scripts_QueueBadgeRunning"),
        QueueItemStatus.Succeeded => Loc.Get("Scripts_QueueBadgeSucceeded"),
        QueueItemStatus.Failed => Loc.Get("Scripts_QueueBadgeFailed"),
        QueueItemStatus.Cancelled => Loc.Get("Scripts_QueueBadgeCancelled"),
        _ => Loc.Get("Scripts_QueueBadgeQueued")
    };

    private void RebuildTaskOptions()
    {
        List<QueueTaskOption> options;
        QueueTaskOption defaultOption;
        if (IsMarch7th)
        {
            var tasks = _march7thTasks ?? [];
            var main = tasks.FirstOrDefault(t => t.Id == March7thTaskService.DefaultId);
            defaultOption = new(null, main?.Name ?? Loc.Get("Scripts_March7thFullRun"),
                March7thTaskId: March7thTaskService.DefaultId);
            options = [defaultOption];
            foreach (var task in tasks)
                if (task.Id != March7thTaskService.DefaultId)
                    options.Add(new(null, task.Name, March7thTaskId: task.Id));

            // Show the last choice without executing a discovered program during startup.
            // Non-default tasks are checked against the live list again before running.
            if (_march7thTasks is null && _savedRunTask != March7thTaskService.DefaultId &&
                March7thTaskService.IsTaskId(_savedRunTask))
                options.Add(new(null, _savedMarch7thLabel ?? _savedRunTask!, March7thTaskId: _savedRunTask));
        }
        else if (HasOneTimeTasks)
        {
            options = OneTimeTasks.Select(t => new QueueTaskOption(t, t.DisplayName(Loc.CurrentLanguage))).ToList();
            var task = OkScriptTaskService.SelectDefaultTask(OneTimeTasks, queueArguments: Manifest.QueueArguments);
            defaultOption = options.First(o => o.Task == task);
        }
        else if (MaaInstanceService.SupportsInstances(Manifest) || BetterGiOneDragonService.SupportsProfiles(Manifest))
        {
            defaultOption = QueueTaskOption.CreateDefaultInstance();
            options = [defaultOption, .. MaaInstances.Select(QueueTaskOption.CreateInstance)];
        }
        else
        {
            defaultOption = QueueTaskOption.CreateRunProject();
            options = [defaultOption];
        }

        // Keep an unavailable selection through scans and updates. Never run an unrelated fallback task.
        var selected = string.IsNullOrEmpty(_savedRunTask) || (!IsMarch7th && OkScriptTaskService.IsHiddenQueueTaskName(_savedRunTask))
            ? defaultOption
            : options.FirstOrDefault(o => o.StateValue == _savedRunTask);
        if (selected is null)
        {
            selected = new QueueTaskOption(null, Loc.Format("Scripts_MissingTask", _savedRunTask), MissingValue: _savedRunTask);
            options.Insert(0, selected);
        }
        _savedRunTask = selected.StateValue;
        QueueTaskOptions = options;
        SelectedQueueTaskOption = selected;
        if (IsMarch7th) RebuildMarch7thAccounts();
        OnPropertyChanged(nameof(ShowMarch7thAccounts));
        OnPropertyChanged(nameof(ShowTaskPicker));
    }

    public void RefreshOneTimeTasks()
    {
        OneTimeTasks = IsInstalled && !IsMarch7th
            ? OkScriptTaskService.FilterQueueTasks(OkScriptTaskService.LoadTasks(InstallDirectory))
            : Array.Empty<OkScriptTask>();
        MaaInstances = IsInstalled && OneTimeTasks.Count == 0
            ? MaaInstanceService.SupportsInstances(Manifest)
                ? MaaInstanceService.LoadInstanceNames(InstallDirectory)
                : BetterGiOneDragonService.SupportsProfiles(Manifest)
                    ? BetterGiOneDragonService.LoadProfileNames(InstallDirectory)
                    : Array.Empty<string>()
            : Array.Empty<string>();
        OnPropertyChanged(nameof(OneTimeTasks));
        OnPropertyChanged(nameof(HasOneTimeTasks));
        OnPropertyChanged(nameof(HasMaaInstances));
        OnPropertyChanged(nameof(TaskPickerTooltip));
        RefreshTaskOptions();
    }

    // The manager runs elevated. Only query a project's CLI on a picker or run request.
    public Task RefreshMarch7thTasksAsync()
    {
        if (!IsMarch7th || !IsInstalled) return Task.CompletedTask;
        if (_march7thRefresh is { IsCompleted: false }) return _march7thRefresh;
        return _march7thRefresh = LoadMarch7thTasksAsync();
    }

    private async Task LoadMarch7thTasksAsync()
    {
        IsLoadingMarch7thTasks = true;
        try
        {
            var tasks = await March7thTaskService.LoadAsync(InstallDirectory);
            if (!IsInstalled) return;
            SetMarch7thTasks(tasks);
            if (tasks.Count == 0)
                StatusMessage = Loc.Get("Scripts_March7thListFailed");
            else if (StatusMessage == Loc.Get("Scripts_March7thListFailed"))
                StatusMessage = Loc.Get("Common_Ready");
        }
        finally
        {
            IsLoadingMarch7thTasks = false;
        }
    }

    public void SetMarch7thTasks(IReadOnlyList<March7thTask> tasks)
    {
        _march7thTasks = tasks;
        RefreshTaskOptions();
    }

    private void RefreshTaskOptions()
    {
        IsRefreshingQueueOptions = true;
        try
        {
            RebuildTaskOptions();
        }
        finally
        {
            IsRefreshingQueueOptions = false;
        }
    }

    public static string NormalizeVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return string.Empty;
        return version.Trim().TrimStart('v', 'V');
    }

    public static string FormatSessionMode(ExecutionSessionMode mode) => mode switch
    {
        ExecutionSessionMode.ChildSession => Loc.Get("Common_ChildSession"),
        _ => Loc.Get("Common_MainDesktop")
    };

    public static string FormatDesktopTargetLabel(ExecutionSessionMode mode, bool isPcClient) => isPcClient
        ? (mode == ExecutionSessionMode.ChildSession ? Loc.Get("Scripts_PcClientChildSession") : Loc.Get("Scripts_PcClientMainDesktop"))
        : FormatSessionMode(mode);
}

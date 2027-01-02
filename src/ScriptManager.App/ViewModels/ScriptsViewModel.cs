using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public enum RemovalChoice { Cancel, KeepFiles, DeleteFiles }

public partial class ScriptsViewModel : ViewModelBase
{
    private readonly AppPaths _paths;
    private readonly ManifestService _manifestService;
    private readonly StateStoreService _stateStore;
    private readonly AppState _appState;
    private readonly bool _isChildSessionSupportedBySystem;

    public ScriptsViewModel(
        AppPaths paths,
        ManifestService manifestService,
        StateStoreService stateStore,
        AppState appState,
        QueueViewModel queue,
        bool isChildSessionSupportedBySystem = true)
    {
        _paths = paths;
        _manifestService = manifestService;
        _stateStore = stateStore;
        _appState = appState;
        _isChildSessionSupportedBySystem = isChildSessionSupportedBySystem;
        Queue = queue;
        Scripts.CollectionChanged += (_, _) =>
        {
            UpdateQueueCount();
            NotifyPendingUpdatesChanged();
            RefreshGroupHeaders();
        };
        _bannerMessage = Loc.Get("Scripts_Loading");
    }

    /// <summary>The run queue, shown as a panel on the project page.</summary>
    public QueueViewModel Queue { get; }

    private readonly Dictionary<string, ScriptManifest> _catalog = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Manifests of the user's custom scripts (<see cref="AppState.CustomProjects"/>), by id.</summary>
    private readonly Dictionary<string, ScriptManifest> _customManifests = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _detectedGameProcesses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Projects the user has added.</summary>
    public ObservableCollection<ScriptItemViewModel> Scripts { get; } = new();

    /// <summary>Catalog projects (from scripts/*.json) that can still be added.</summary>
    public ObservableCollection<CatalogProjectViewModel> AvailableProjects { get; } = new();

    /// <summary>Subset of <see cref="AvailableProjects"/> matching <see cref="AddProjectSearchText"/>.</summary>
    public ObservableCollection<CatalogProjectViewModel> FilteredAvailableProjects { get; } = new();

    [ObservableProperty]
    private string _addProjectSearchText = string.Empty;

    partial void OnAddProjectSearchTextChanged(string value) => ApplyAvailableProjectFilter();

    public ObservableCollection<string> LoadWarnings { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoProjects))]
    private bool _isLoading = true;

    public bool HasProjects => Scripts.Count > 0;
    public bool HasNoProjects => !IsLoading && Scripts.Count == 0;
    public bool HasAvailableProjects => AvailableProjects.Count > 0;
    public bool HasNoAvailableProjects => AvailableProjects.Count == 0;
    public bool HasNoMatchingProjects => AvailableProjects.Count > 0 && FilteredAvailableProjects.Count == 0;

    [ObservableProperty]
    private bool _isAddProjectOpen;

    // CDK prompt: shown when adding a MirrorChyan project, or from a card's "设置 CDK" button.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProjectPickerVisible))]
    [NotifyPropertyChangedFor(nameof(IsSourcePickerVisible))]
    private bool _isCdkPromptOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CdkPromptSubtitle))]
    private string _cdkPromptProjectName = string.Empty;

    public string CdkPromptSubtitle => Loc.Format("Scripts_CdkDialogSubtitle", CdkPromptProjectName);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCdkCommand))]
    private string _cdkInput = string.Empty;

    partial void OnCdkInputChanged(string value) => CdkError = string.Empty;

    [ObservableProperty]
    private string _cdkError = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCdkCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCdkCommand))]
    private bool _isValidatingCdk;

    private ScriptManifest? _cdkPromptManifest;
    private bool _cdkPromptAddsProject;

    // Step 2 of adding: choose where the project comes from.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProjectPickerVisible))]
    [NotifyPropertyChangedFor(nameof(IsSourcePickerVisible))]
    [NotifyPropertyChangedFor(nameof(ChooseSourceSubtitle))]
    private CatalogProjectViewModel? _selectedProject;

    public string ChooseSourceSubtitle => SelectedProject is { } p
        ? Loc.Format("Scripts_ChooseSourceSubtitle", p.Name)
        : string.Empty;

    [ObservableProperty]
    private string _sourceError = string.Empty;

    public ObservableCollection<SourceOptionViewModel> SourceOptions { get; } = new();

    private SourceOptionViewModel? _pendingSource;

    public bool IsProjectPickerVisible => !IsCdkPromptOpen && SelectedProject is null && CustomEditor is null;
    public bool IsSourcePickerVisible => !IsCdkPromptOpen && SelectedProject is not null && CustomEditor is null;
    public bool IsCustomEditorVisible => !IsCdkPromptOpen && CustomEditor is not null;

    /// <summary>The add / edit form of a custom script; null when it is not shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProjectPickerVisible))]
    [NotifyPropertyChangedFor(nameof(IsSourcePickerVisible))]
    [NotifyPropertyChangedFor(nameof(IsCustomEditorVisible))]
    private CustomScriptEditorViewModel? _customEditor;

    /// <summary>Set by the view: shows a file picker (title, patterns such as "*.exe") and returns the chosen path.</summary>
    public Func<string, IReadOnlyList<string>, Task<string?>>? PickFileHandler { get; set; }

    /// <summary>Set by the view: shows a folder picker and returns the chosen local path.</summary>
    public Func<string, Task<string?>>? PickFolderHandler { get; set; }

    /// <summary>Set by the view: shows a modal error alert (title, message).</summary>
    public Func<string, string, Task>? AlertHandler { get; set; }

    /// <summary>Validates a candidate MirrorChyan CDK (e.g. by checking OK-Manager update). Throws if invalid.</summary>
    public Func<string, Task>? ValidateCdkHandler { get; set; }

    public event Action<ScriptItemViewModel>? ProjectAdded;

    [ObservableProperty]
    private bool _isBusyAll;

    [ObservableProperty]
    private string _bannerMessage = string.Empty;

    public Func<ScriptItemViewModel, Task>? CheckUpdateHandler { get; set; }
    public Func<ScriptItemViewModel, Task<InstallResult>>? InstallOrUpdateHandler { get; set; }
    public Func<ScriptItemViewModel, Task>? StartScriptHandler { get; set; }
    public Func<ScriptItemViewModel, Task>? RunTasksHandler { get; set; }
    public Func<ScriptItemViewModel, Task>? StopScriptHandler { get; set; }
    public Func<Task>? RefreshEmulatorsHandler { get; set; }

    private IReadOnlyList<EmulatorInstanceInfo> _knownEmulators = Array.Empty<EmulatorInstanceInfo>();

    public void RefreshLocalization()
    {
        RefreshGroupHeaders();
        foreach (var script in Scripts)
        {
            script.RefreshLocalization();
        }
        RefreshAvailableProjects();
        if (IsLoading)
            BannerMessage = Loc.Get("Scripts_Loading");
        else
            UpdateBanner(LoadWarnings.Count);
        OnPropertyChanged(nameof(ChooseSourceSubtitle));
        OnPropertyChanged(nameof(CdkPromptSubtitle));
        CustomEditor?.RefreshLocalization();
        OnPropertyChanged(nameof(CheckOrUpdateAllButtonText));
    }

    public void SyncEmulatorInstances(IReadOnlyList<EmulatorInstanceInfo> instances)
    {
        _knownEmulators = instances;
        foreach (var script in Scripts)
        {
            script.SyncEmulatorInstances(instances);
        }
    }

    [RelayCommand]
    private async Task RefreshEmulatorsAsync()
    {
        if (RefreshEmulatorsHandler is not null)
        {
            await RefreshEmulatorsHandler();
        }
    }

    public void ReloadManifests()
    {
        ApplyManifests(_manifestService.LoadAll());
    }

    public void ApplyManifests(ManifestLoadResult result)
    {
        Scripts.Clear();
        LoadWarnings.Clear();
        _catalog.Clear();

        foreach (var err in result.Errors)
        {
            LoadWarnings.Add(err);
        }

        foreach (var manifest in result.Manifests)
        {
            _catalog[manifest.Id] = manifest;
        }

        _customManifests.Clear();
        foreach (var custom in _appState.CustomProjects)
        {
            if (!string.IsNullOrWhiteSpace(custom.Id) && !_catalog.ContainsKey(custom.Id))
                _customManifests[custom.Id] = CustomScriptService.CreateManifest(custom);
        }

        // Only projects the user added are shown: queued projects first, each group in the saved order.
        var items = new List<ScriptItemViewModel>();
        foreach (var id in _appState.AddedProjectIds)
        {
            if (_catalog.TryGetValue(id, out var manifest))
            {
                items.Add(CreateItem(manifest));
            }
            else if (_customManifests.TryGetValue(id, out var customManifest))
            {
                items.Add(CreateCustomItem(customManifest));
            }
        }
        foreach (var item in items.Where(i => i.IsInQueue).Concat(items.Where(i => !i.IsInQueue)))
        {
            Scripts.Add(item);
        }

        IsLoading = false;
        RefreshAvailableProjects();
        UpdateBanner(result.Errors.Count);
    }

    public void UpdateDetectedGames(IReadOnlySet<string> detectedGameProcesses)
    {
        _detectedGameProcesses = new HashSet<string>(detectedGameProcesses, StringComparer.OrdinalIgnoreCase);
        RefreshAvailableProjects();
    }

    /// <summary>
    /// Adds apps auto-detected from Start Menu / Desktop / Pinned Taskbar shortcuts as local projects
    /// when they are not already in the user's project list.
    /// </summary>
    public async Task<IReadOnlyList<ScriptItemViewModel>> AddDetectedLocalProjectsAsync(IReadOnlyList<DetectedInstalledApp> detectedApps)
    {
        var added = new List<ScriptItemViewModel>();
        foreach (var detected in detectedApps)
        {
            if (_appState.IgnoredDiscoveryIds.Contains(detected.ScriptId, StringComparer.OrdinalIgnoreCase) ||
                _appState.AddedProjectIds.Contains(detected.ScriptId, StringComparer.OrdinalIgnoreCase) ||
                Scripts.Any(s => string.Equals(s.Id, detected.ScriptId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!_catalog.TryGetValue(detected.ScriptId, out var catalogManifest))
                continue;

            string? installDir;
            if (detected.SourceType == DownloadSourceType.GitCheckout)
            {
                if (!catalogManifest.IsOkScript || ManifestService.ValidateGitCheckout(detected.InstallDirectory) is not null)
                    continue;
                installDir = Path.GetFullPath(detected.InstallDirectory);
            }
            else
            {
                installDir = ManifestService.FindLocalInstallDirectory(catalogManifest, detected.InstallDirectory);
                if (installDir is null)
                    continue;
            }

            var state = GetOrCreateState(catalogManifest.Id);
            state.SourceType = detected.SourceType;
            state.LocalDirectory = installDir;
            _appState.AddedProjectIds.Add(catalogManifest.Id);

            var manifest = ManifestService.CreateEffectiveManifest(catalogManifest, detected.SourceType, installDir);
            var item = AttachItem(new ScriptItemViewModel(manifest, state, _paths, _isChildSessionSupportedBySystem));
            AddToList(item);
            added.Add(item);
            ProjectAdded?.Invoke(item);
        }

        if (added.Count > 0)
        {
            await _stateStore.SaveAsync(_appState);
            RefreshAvailableProjects();
            UpdateBanner(LoadWarnings.Count);
        }

        return added;
    }

    /// <summary>Fired when the user changes a project's queue membership.</summary>
    public event Action<ScriptItemViewModel>? QueueItemSelectionChanged;
    public event Action<string>? ProjectRemoved;
    public event Action? DailyResetHourChanged;

    /// <summary>Projects included in the queue, in card order.</summary>
    public IReadOnlyList<ScriptItemViewModel> QueuedScripts => Scripts.Where(s => s.IsInQueue).ToList();

    private void UpdateQueueCount()
    {
        Queue.QueuedCount = Scripts.Count(s => s.IsInQueue);
        OnPropertyChanged(nameof(ShowEmptyQueueDropZone));
    }

    private bool _clearingQueue;
    private bool _applyingDragDrop;

    /// <summary>True when there are projects in the list but none are queued, so an empty-queue drop target is shown.</summary>
    public bool ShowEmptyQueueDropZone => HasProjects && Queue.QueuedCount == 0;

    /// <summary>Keep selections by default. Only remove projects whose targets all succeeded.</summary>
    public async Task ClearFinishedQueueEntriesAsync(IEnumerable<RunHistoryItem> items)
    {
        if (!_appState.Scheduling.RemoveSuccessfulQueueEntries) return;
        var finished = QueueAttempt.Results(items).GroupBy(x => x.ScriptId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.All(x => x.Status == RunHistoryItemStatus.Succeeded))
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entries = Scripts.Where(x => x.IsInQueue && finished.Contains(x.Id)).ToList();
        if (entries.Count == 0) return;
        _clearingQueue = true;
        try
        {
            foreach (var item in entries)
            {
                item.IsQueueEnabled = false;
                var state = GetOrCreateState(item.Id);
                state.RunTask = item.RunTaskStateValue;
                state.QueueTask = null;
            }
        }
        finally { _clearingQueue = false; }

        // Stable partition in one pass so a partial run does not reverse the remaining cards.
        var next = 0;
        for (var i = 0; i < Scripts.Count; i++)
        {
            if (!Scripts[i].IsInQueue) continue;
            if (next != i) Scripts.Move(i, next);
            next++;
        }
        UpdateQueueCount();
        RefreshGroupHeaders();
        await SaveProjectOrderAsync();
    }

    private GameResolution? _childSessionMaxResolution;

    public void UpdateChildSessionMaxResolution(GameResolution? maxResolution)
    {
        _childSessionMaxResolution = maxResolution;
        foreach (var script in Scripts)
        {
            script.UpdateChildSessionMaxResolution(maxResolution);
        }
    }

    private ScriptItemViewModel CreateItem(ScriptManifest catalogManifest)
    {
        _appState.Scripts.TryGetValue(catalogManifest.Id, out var savedState);
        var manifest = ManifestService.CreateEffectiveManifest(
            catalogManifest, savedState?.SourceType, savedState?.LocalDirectory);
        return AttachItem(new ScriptItemViewModel(manifest, savedState, _paths, _isChildSessionSupportedBySystem, _childSessionMaxResolution));
    }

    private ScriptItemViewModel CreateCustomItem(ScriptManifest manifest)
    {
        _appState.Scripts.TryGetValue(manifest.Id, out var savedState);
        return AttachItem(new ScriptItemViewModel(manifest, savedState, _paths, _isChildSessionSupportedBySystem, _childSessionMaxResolution));
    }

    internal GitRepair? PendingRepair(ScriptItemViewModel item) =>
        item.UsesGit && _appState.PendingGitRepairs is { } repairs &&
        GitCheckoutService.SourceId(item.Manifest.InstallDirectory) is { } source &&
        repairs.TryGetValue(source, out var repair) ? repair : null;

    internal void RefreshGitRepairs()
    {
        foreach (var script in Scripts.Where(s => s.UsesGit))
            script.HasGitRepair = PendingRepair(script) is not null;
    }

    private ScriptItemViewModel AttachItem(ScriptItemViewModel item)
    {
        item.HasGitRepair = PendingRepair(item) is not null;
        item.RefreshEmulatorsHandler = RefreshEmulatorsAsync;
        item.SyncEmulatorInstances(_knownEmulators);
        item.TargetSelectionChanged += async () => await SaveScriptStateAsync(item);
        item.PropertyChanged += async (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ScriptItemViewModel.IsInQueue):
                    if (_clearingQueue || _applyingDragDrop) break;
                    UpdateQueueCount();
                    QueueItemSelectionChanged?.Invoke(item);
                    // After the switch has finished handling its click, not in the middle of it.
                    Dispatcher.UIThread.Post(() => _ = PlaceByQueueAsync(item));
                    await SaveScriptStateAsync(item);
                    break;
                case nameof(ScriptItemViewModel.DailyResetHour):
                    if (item.IsRefreshingQueueOptions) break;
                    await SaveScriptStateAsync(item);
                    DailyResetHourChanged?.Invoke();
                    break;
                case nameof(ScriptItemViewModel.SelectedQueueTaskOption):
                case nameof(ScriptItemViewModel.SelectedMarch7thAccount):
                case nameof(ScriptItemViewModel.SelectedSessionModeOption):
                case nameof(ScriptItemViewModel.SelectedResolutionOption):
                case nameof(ScriptItemViewModel.SelectedQueueTimeoutOption):
                case nameof(ScriptItemViewModel.AutoUpdateBeforeQueue):
                    if (!item.IsRefreshingQueueOptions) await SaveScriptStateAsync(item);
                    break;
                case nameof(ScriptItemViewModel.HasUpdate):
                    NotifyPendingUpdatesChanged();
                    break;
            }
        };
        return item;
    }

    private void RefreshAvailableProjects()
    {
        AvailableProjects.Clear();

        var gamesWithInstalledApp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var script in Scripts)
        {
            var gameKey = GameWindowSpec.NormalizeProcessOrNull(script.Manifest.GameWindow?.Process);
            if (gameKey is not null)
                gamesWithInstalledApp.Add(gameKey);
        }

        var unadded = _catalog.Values
            .Where(m => !Scripts.Any(s => string.Equals(s.Id, m.Id, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var ordered = CatalogProjectOrdering.Order(unadded, _detectedGameProcesses, gamesWithInstalledApp);
        foreach (var entry in ordered)
        {
            AvailableProjects.Add(new CatalogProjectViewModel(
                entry.Manifest,
                entry.IsGameDetected,
                entry.GameAlreadyHasApp));
        }

        OnPropertyChanged(nameof(HasProjects));
        OnPropertyChanged(nameof(HasNoProjects));
        OnPropertyChanged(nameof(ShowEmptyQueueDropZone));
        OnPropertyChanged(nameof(HasAvailableProjects));
        OnPropertyChanged(nameof(HasNoAvailableProjects));
        ApplyAvailableProjectFilter();
    }

    private void ApplyAvailableProjectFilter()
    {
        FilteredAvailableProjects.Clear();
        foreach (var project in AvailableProjects)
        {
            if (project.MatchesSearch(AddProjectSearchText))
            {
                FilteredAvailableProjects.Add(project);
            }
        }
        OnPropertyChanged(nameof(HasNoMatchingProjects));
    }

    private void UpdateBanner(int warningCount = 0)
    {
        BannerMessage = Scripts.Count == 0
            ? Loc.Get("Scripts_BannerEmpty")
            : warningCount > 0
                ? Loc.Format("Scripts_BannerCountWithWarnings", Scripts.Count, warningCount)
                : Loc.Format("Scripts_BannerCount", Scripts.Count);
    }

    [RelayCommand]
    private void OpenAddProject()
    {
        RefreshAvailableProjects();
        ResetAddDialog();
        IsAddProjectOpen = true;
    }

    [RelayCommand]
    private void CloseAddProject()
    {
        IsAddProjectOpen = false;
        ResetAddDialog();
    }

    private void ResetAddDialog()
    {
        CustomEditor = null;
        IsCdkPromptOpen = false;
        SelectedProject = null;
        SourceOptions.Clear();
        SourceError = string.Empty;
        AddProjectSearchText = string.Empty;
        _pendingSource = null;
        _cdkPromptManifest = null;
        _cdkPromptAddsProject = false;
        CdkInput = string.Empty;
        CdkError = string.Empty;
    }

    /// <summary>Step 1 → 2: the user picked a project; offer its download sources plus "local".</summary>
    [RelayCommand]
    private void AddProject(CatalogProjectViewModel? project)
    {
        if (project is null) return;

        SourceOptions.Clear();
        foreach (var source in project.Manifest.GetDownloadSources())
        {
            SourceOptions.Add(new SourceOptionViewModel(source.Type, source, project.Manifest.IsOkScript));
        }
        if (project.Manifest.ShareLinks is { } shareLinks &&
            (!string.IsNullOrWhiteSpace(shareLinks.Baidu) || !string.IsNullOrWhiteSpace(shareLinks.Quark)))
        {
            SourceOptions.Add(SourceOptionViewModel.CreateNetdisk(shareLinks));
        }
        SourceOptions.Add(new SourceOptionViewModel(DownloadSourceType.Local, null));
        // Installing from source only works for ok-script projects (pyappify.yml / main.py / requirements.txt).
        if (project.Manifest.IsOkScript)
            SourceOptions.Add(new SourceOptionViewModel(DownloadSourceType.GitCheckout, null));

        SourceError = string.Empty;
        SelectedProject = project;
    }

    [RelayCommand]
    private void BackToProjectPicker()
    {
        SelectedProject = null;
        SourceOptions.Clear();
        SourceError = string.Empty;
    }

    [RelayCommand]
    private async Task OpenOfficialWebsiteAsync(ScriptManifest? manifest)
    {
        if (manifest?.OfficialWebsite is not { } website) return;

        try
        {
            BrowserLauncher.OpenUrl(website.AbsoluteUri);
        }
        catch (Exception)
        {
            if (AlertHandler is not null)
                await AlertHandler(Loc.Get("Scripts_OfficialWebsite"), Loc.Format("About_LinkFailed", website.AbsoluteUri));
        }
    }

    [RelayCommand]
    private void OpenShareLink(string? link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return;

        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    [RelayCommand]
    private async Task ChooseSourceAsync(SourceOptionViewModel? option)
    {
        var project = SelectedProject;
        if (option is null || project is null) return;
        SourceError = string.Empty;

        if (option.Type == DownloadSourceType.GitCheckout)
        {
            if (!project.Manifest.IsOkScript) return;
            if (PickFolderHandler is null) return;
            var repoFolder = await PickFolderHandler(Loc.Format("Scripts_PickGitFolder", project.Name));
            if (string.IsNullOrWhiteSpace(repoFolder)) return;

            var gitError = ManifestService.ValidateGitCheckout(repoFolder);
            if (gitError is not null)
            {
                SourceError = gitError;
                return;
            }

            // Adding a clone sets up its dependencies (creates .venv if needed, pip install).
            await AddProjectWithSourceAsync(project.Manifest, option, Path.GetFullPath(repoFolder));
            return;
        }

        if (option.Type == DownloadSourceType.Local)
        {
            if (PickFolderHandler is null) return;
            var folder = await PickFolderHandler(Loc.Format("Scripts_PickInstallFolder", project.Name));
            if (string.IsNullOrWhiteSpace(folder)) return;

            var installDir = ManifestService.FindLocalInstallDirectory(project.Manifest, folder);
            if (installDir is null)
            {
                var expectedExes = string.Join(" / ", project.Manifest.GetExecutableCandidates());
                SourceError = Loc.Format("Scripts_LocalExeNotFound", folder, expectedExes, project.Name);
                return;
            }

            await AddProjectWithSourceAsync(project.Manifest, option, installDir);
            return;
        }

        if (option.Type == DownloadSourceType.MirrorChyan && string.IsNullOrWhiteSpace(_appState.MirrorChyanCdk))
        {
            // No MirrorChyan CDK saved yet: ask for it, then add and download.
            _pendingSource = option;
            ShowCdkPrompt(project.Manifest, addsProject: true);
            return;
        }

        await AddProjectWithSourceAsync(project.Manifest, option, localDirectory: null);
    }

    private void ShowCdkPrompt(ScriptManifest manifest, bool addsProject)
    {
        _cdkPromptManifest = manifest;
        _cdkPromptAddsProject = addsProject;
        CdkPromptProjectName = manifest.GetLocalizedName();
        CdkInput = _appState.MirrorChyanCdk ?? string.Empty;
        CdkError = string.Empty;
        IsCdkPromptOpen = true;
    }

    private bool CanConfirmCdk() => !IsValidatingCdk && !string.IsNullOrWhiteSpace(CdkInput);

    [RelayCommand(CanExecute = nameof(CanConfirmCdk))]
    private async Task ConfirmCdkAsync()
    {
        var manifest = _cdkPromptManifest;
        if (manifest is null) return;

        var cdk = CdkInput.Trim();
        if (string.IsNullOrWhiteSpace(cdk)) return;

        CdkError = string.Empty;
        if (ValidateCdkHandler is not null)
        {
            IsValidatingCdk = true;
            try
            {
                await ValidateCdkHandler(cdk);
            }
            catch (Exception ex)
            {
                CdkError = ex.Message;
                if (AlertHandler is not null)
                {
                    await AlertHandler(Loc.Get("Cdk_InvalidAlertTitle"), ex.Message);
                }
                return;
            }
            finally
            {
                IsValidatingCdk = false;
            }
        }

        _appState.MirrorChyanCdk = cdk;
        await _stateStore.SaveAsync(_appState);

        if (_pendingSource is not null)
        {
            await AddProjectWithSourceAsync(manifest, _pendingSource, localDirectory: null);
            return;
        }

        CloseAddProject();
    }

    private bool CanCancelCdk() => !IsValidatingCdk;

    [RelayCommand(CanExecute = nameof(CanCancelCdk))]
    private void CancelCdk()
    {
        if (_cdkPromptAddsProject)
        {
            // Back to the source picker.
            IsCdkPromptOpen = false;
            _pendingSource = null;
            _cdkPromptManifest = null;
            CdkInput = string.Empty;
            CdkError = string.Empty;
        }
        else
        {
            CloseAddProject();
        }
    }

    [RelayCommand]
    private void OpenMirrorChyanSite()
    {
        Process.Start(new ProcessStartInfo("https://mirrorchyan.com/?source=ok-manager_scripts") { UseShellExecute = true });
    }

    private InstalledScriptState GetOrCreateState(string id)
    {
        if (!_appState.Scripts.TryGetValue(id, out var state))
        {
            state = new InstalledScriptState { ScriptId = id };
            _appState.Scripts[id] = state;
        }
        return state;
    }

    private async Task AddProjectWithSourceAsync(ScriptManifest catalogManifest, SourceOptionViewModel option, string? localDirectory)
    {
        var id = catalogManifest.Id;
        _appState.Scripts.TryGetValue(id, out var savedState);
        var manifest = ManifestService.CreateEffectiveManifest(catalogManifest, option.Type, localDirectory);
        var item = AttachItem(new ScriptItemViewModel(manifest, savedState, _paths, _isChildSessionSupportedBySystem));

        // Download sources: download and install right away in the modal install window.
        // The project is only added once that succeeds; on cancel or failure the user is
        // taken back to the source picker.
        if (!item.IsLocal && InstallOrUpdateHandler is not null)
        {
            IsCdkPromptOpen = false;
            _pendingSource = null;

            var result = await InstallOrUpdateHandler(item);
            if (!result.Succeeded)
            {
                SourceError = result.Cancelled ? Loc.Get("Scripts_DownloadCancelledRetry") : Loc.Format("Scripts_DownloadFailedFmt", result.Error);
                return;
            }
        }

        var state = GetOrCreateState(id);
        _appState.IgnoredDiscoveryIds.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
        state.SourceType = option.Type;
        state.LocalDirectory = option.Type is DownloadSourceType.Local or DownloadSourceType.GitCheckout ? localDirectory : null;
        if (!_appState.AddedProjectIds.Contains(id, StringComparer.OrdinalIgnoreCase))
        {
            _appState.AddedProjectIds.Add(id);
        }
        await _stateStore.SaveAsync(_appState);

        var existing = Scripts.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            Scripts.Remove(existing);
        }

        AddToList(item);
        ProjectAdded?.Invoke(item);

        CloseAddProject();
        RefreshAvailableProjects();
        UpdateBanner();
    }

    /// <summary>Set by the view: shows a modal confirmation and returns true when confirmed.</summary>
    public Func<string, string, string, Task<bool>>? ConfirmHandler { get; set; }

    public Func<string, string, Task<RemovalChoice>>? ChooseRemovalHandler { get; set; }

    private async Task RemoveAndSaveAsync(string id)
    {
        var added = _appState.AddedProjectIds;
        var ignored = _appState.IgnoredDiscoveryIds;
        bool SameId(string value) => string.Equals(value, id, StringComparison.OrdinalIgnoreCase);
        var position = added.FindIndex(SameId);
        var wasIgnored = ignored.Exists(SameId);
        _appState.Scripts.TryGetValue(id, out var owner);
        _appState.RemoveCatalogProject(id);
        try { await _stateStore.SaveAsync(_appState); }
        catch
        {
            if (owner is not null) _appState.Scripts.TryAdd(id, owner);
            if (position >= 0 && !added.Exists(SameId)) added.Insert(Math.Min(position, added.Count), id);
            if (!wasIgnored) ignored.RemoveAll(SameId);
            throw;
        }
    }

    [RelayCommand]
    private async Task UninstallProjectAsync(ScriptItemViewModel? item)
    {
        if (item is null || !item.CanRemove || ConfirmHandler is null) return;

        if (item.IsCustom)
        {
            await RemoveCustomScriptAsync(item);
            return;
        }

        var installDir = item.InstallDirectory;
        var title = Loc.Format("Scripts_UninstallDialogTitle", item.Name);
        var deleteFiles = false;
        if (!item.UsesGit && Directory.Exists(installDir) && UninstallService.GetUnsafeReason(installDir, _paths) is null)
        {
            if (ChooseRemovalHandler is null) return;
            var choice = await ChooseRemovalHandler(title, Loc.Format("Scripts_RemoveKeepFiles", item.Name, installDir));
            if (choice == RemovalChoice.Cancel) return;
            deleteFiles = choice == RemovalChoice.DeleteFiles;
            if (deleteFiles && !await ConfirmHandler(title, Loc.Format("Scripts_UninstallConfirmFiles", item.Name, installDir),
                    Loc.Get("Scripts_DeleteFiles"))) return;
        }
        else
        {
            var message = item.UsesGit ? Loc.Format("Scripts_UninstallConfirmGit", item.Name, installDir)
                : Loc.Format("Scripts_RemoveKeepFiles", item.Name, installDir);
            if (!await ConfirmHandler(title, message, Loc.Get("Scripts_KeepFiles"))) return;
        }

        if (!item.CanRemove || !Scripts.Contains(item) || item.InstallDirectory != installDir) return;
        item.RunState = ScriptRunState.Uninstalling;
        try
        {
            if (deleteFiles)
            {
                item.StatusMessage = Loc.Get("Scripts_DeletingFiles");
                await UninstallService.DeleteDirectoryAsync(installDir);
                await UninstallService.DeleteDirectoryAsync(Path.Combine(_paths.DownloadsDirectory, item.Id));
            }

            await RemoveAndSaveAsync(item.Id);
        }
        catch (Exception ex)
        {
            item.RefreshInstallStatus();
            item.RunState = ScriptRunState.Error;
            item.StatusMessage = Loc.Format("Scripts_UninstallFailedFmt", ex.Message);
            return;
        }

        Scripts.Remove(item);
        ProjectRemoved?.Invoke(item.Id);
        RefreshAvailableProjects();
        UpdateBanner();
    }

    public int PendingUpdateCount => Scripts.Count(s => s.CanDownload && s.HasUpdate);
    public bool HasPendingUpdates => PendingUpdateCount > 0;
    public string CheckOrUpdateAllButtonText => HasPendingUpdates
        ? Loc.Format("Scripts_UpdateAllFmt", PendingUpdateCount)
        : Loc.Get("Scripts_CheckAllUpdates");

    public void NotifyPendingUpdatesChanged()
    {
        OnPropertyChanged(nameof(PendingUpdateCount));
        OnPropertyChanged(nameof(HasPendingUpdates));
        OnPropertyChanged(nameof(CheckOrUpdateAllButtonText));
    }

    [RelayCommand]
    private async Task CheckAllUpdatesAsync()
    {
        if (HasPendingUpdates)
        {
            if (InstallOrUpdateHandler is null) return;
            IsBusyAll = true;
            try
            {
                var toUpdate = Scripts.Where(s => s.CanDownload && s.HasUpdate && !s.IsRunning && !s.IsBusy).ToList();
                var installedGit = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var script in toUpdate)
                {
                    // The snapshot can contain two cards for one checkout. Skip only a
                    // version that was actually installed by an earlier card in this batch.
                    var source = script.UsesGit ? GitCheckoutService.SourceId(script.InstallDirectory) : null;
                    if (source is not null && installedGit.TryGetValue(source, out var installed) &&
                        script.RunState == ScriptRunState.Idle && script.IsInstalled &&
                        !script.HasGitRepair && PendingRepair(script) is null &&
                        script.InstalledVersion == installed && script.LatestRelease?.Version == installed) continue;
                    var result = await InstallOrUpdateHandler(script);
                    if (result.Cancelled)
                        break;
                    if (source is null) continue;
                    if (result.Succeeded && script.InstalledVersion is { Length: > 0 } version &&
                        GitCheckoutService.SourceId(script.InstallDirectory) == source) installedGit[source] = version;
                    else installedGit.Remove(source);
                }
            }
            finally
            {
                IsBusyAll = false;
                NotifyPendingUpdatesChanged();
            }
            return;
        }

        if (CheckUpdateHandler is null) return;
        IsBusyAll = true;
        try
        {
            foreach (var script in Scripts.Where(s => !s.IsCustom).ToList())
            {
                await CheckUpdateHandler(script);
            }
        }
        finally
        {
            IsBusyAll = false;
            NotifyPendingUpdatesChanged();
        }
    }

    [RelayCommand]
    private async Task InstallOrUpdateAsync(ScriptItemViewModel? item)
    {
        if (item is not null && InstallOrUpdateHandler is not null)
        {
            await InstallOrUpdateHandler(item);
        }
    }

    [RelayCommand]
    private async Task StartScriptAsync(ScriptItemViewModel? item)
    {
        if (item is not null && StartScriptHandler is not null)
        {
            await StartScriptHandler(item);
        }
    }

    /// <summary>Runs the selected task on this project’s targets, regardless of queue membership.</summary>
    [RelayCommand]
    private async Task RunTasksAsync(ScriptItemViewModel? item)
    {
        if (item is not null && RunTasksHandler is not null)
        {
            await RunTasksHandler(item);
        }
    }

    [RelayCommand]
    private async Task StopScriptAsync(ScriptItemViewModel? item)
    {
        if (item is not null && StopScriptHandler is not null)
        {
            await StopScriptHandler(item);
        }
    }

    /// <summary>Index of the first card that is not queued: queued cards always come first.</summary>
    private int QueuedCount(ScriptItemViewModel? except = null)
        => Scripts.Count(s => s.IsInQueue && !ReferenceEquals(s, except));

    /// <summary>Adds a new card at the end of its group (queued or not queued).</summary>
    private void AddToList(ScriptItemViewModel item)
    {
        if (item.IsInQueue) Scripts.Insert(QueuedCount(), item);
        else Scripts.Add(item);
    }

    /// <summary>
    /// Keeps queued cards in front after a card is switched into or out of the queue: it moves to the
    /// boundary, i.e. the end of the queued group or the top of the not-queued group. Saves the new order.
    /// </summary>
    private async Task PlaceByQueueAsync(ScriptItemViewModel item)
    {
        var from = Scripts.IndexOf(item);
        if (from < 0) return;
        RefreshGroupHeaders();
        var queuedBefore = Scripts.Take(from).Count(s => s.IsInQueue);
        var notQueuedBefore = from - queuedBefore;
        // Already in place: a queued card with only queued cards above it, or a not-queued card with no
        // queued card below it.
        var inPlace = item.IsInQueue
            ? notQueuedBefore == 0
            : !Scripts.Skip(from + 1).Any(s => s.IsInQueue);
        if (inPlace) return;

        Scripts.Move(from, QueuedCount(item));
        await SaveProjectOrderAsync();
    }

    /// <summary>Puts "In queue · n" above the first queued card and "Not in queue · n" above the first other card.</summary>
    private void RefreshGroupHeaders()
    {
        var queued = Scripts.Count(s => s.IsInQueue);
        var notQueued = Scripts.Count - queued;
        for (var i = 0; i < Scripts.Count; i++)
        {
            var item = Scripts[i];
            var first = i == 0 || Scripts[i - 1].IsInQueue != item.IsInQueue;
            item.GroupHeaderText = !first ? null
                : item.IsInQueue ? Loc.Format("Scripts_GroupQueued", queued)
                : Loc.Format("Scripts_GroupNotQueued", notQueued);
        }
    }

    /// <summary>The range of indexes a card can be dragged within when membership cannot change: its own group.</summary>
    public (int First, int Last) GetDragRange(ScriptItemViewModel item)
    {
        var queued = QueuedCount();
        return item.IsInQueue ? (0, queued - 1) : (queued, Scripts.Count - 1);
    }

    /// <summary>
    /// Whether this card can change queue membership via drag-and-drop.
    /// Matches the queue toggle switch's <see cref="ScriptItemViewModel.CanEditRunSettings"/> eligibility rule.
    /// </summary>
    public bool CanDragAcrossQueue(ScriptItemViewModel item) => item.CanEditRunSettings;

    /// <summary>Whether dragging this card can either change queue membership or reorder within its group.</summary>
    public bool CanStartDrag(ScriptItemViewModel item)
    {
        if (Scripts.IndexOf(item) < 0) return false;
        if (CanDragAcrossQueue(item)) return true;
        var (first, last) = GetDragRange(item);
        return last > first;
    }

    /// <summary>Moves a card while it is dragged; <see cref="SaveProjectOrderAsync"/> stores the order when dropped.</summary>
    public void MoveProject(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= Scripts.Count || to >= Scripts.Count) return;
        Scripts.Move(from, to);
    }

    /// <summary>
    /// Applies a completed card drag: reorders within a group or moves across the queue boundary.
    /// Enforces the same eligibility, membership state, notifications, and persistence as the queue toggle.
    /// </summary>
    public async Task<bool> CompleteProjectDragAsync(ScriptItemViewModel item, int targetIndex, bool targetInQueue)
    {
        var from = Scripts.IndexOf(item);
        if (from < 0) return false;

        var wasInQueue = item.IsInQueue;
        var membershipChanged = wasInQueue != targetInQueue;
        if (membershipChanged && !CanDragAcrossQueue(item)) return false;

        var queuedCount = QueuedCount();
        var (minIndex, maxIndex) = (wasInQueue, targetInQueue) switch
        {
            (true, true) => (0, queuedCount - 1),
            (false, false) => (queuedCount, Scripts.Count - 1),
            (false, true) => (0, queuedCount),
            (true, false) => (queuedCount - 1, Scripts.Count - 1)
        };
        if (targetIndex < minIndex || targetIndex > maxIndex) return false;
        if (!membershipChanged && targetIndex == from) return false;

        _applyingDragDrop = true;
        try
        {
            if (membershipChanged)
            {
                item.IsQueueEnabled = targetInQueue;
            }
            if (from != targetIndex)
            {
                Scripts.Move(from, targetIndex);
            }
        }
        finally
        {
            _applyingDragDrop = false;
        }

        UpdateQueueCount();
        RefreshGroupHeaders();
        if (membershipChanged)
        {
            QueueItemSelectionChanged?.Invoke(item);
            ApplyScriptState(item);
        }
        ApplyProjectOrder();
        await _stateStore.SaveAsync(_appState);
        return true;
    }

    private void ApplyProjectOrder()
    {
        var shown = Scripts.Select(s => s.Id).ToList();
        // Keep ids whose manifest is missing right now, so they come back if it returns.
        var hidden = _appState.AddedProjectIds.Where(id => !shown.Contains(id, StringComparer.OrdinalIgnoreCase));
        _appState.AddedProjectIds = shown.Concat(hidden).ToList();
    }

    /// <summary>Saves the card order, which is also the order the queue runs in.</summary>
    public async Task SaveProjectOrderAsync()
    {
        ApplyProjectOrder();
        await _stateStore.SaveAsync(_appState);
    }

    /// <summary>Remembers the report of the project's latest run (shown by its Run Report button).</summary>
    public async Task RecordReportAsync(ScriptItemViewModel item, string? reportPath)
    {
        if (string.IsNullOrWhiteSpace(reportPath)) return;
        item.LastReportPath = reportPath;
        GetOrCreateState(item.Id).LastReportPath = reportPath;
        await _stateStore.SaveAsync(_appState);
    }

    /// <summary>
    /// Updates idle project cards to reflect each project's latest run on the current logical day,
    /// resetting cards that have not run yet today back to their waiting/idle state.
    /// </summary>
    public void ApplyDailyRunStatus(
        IReadOnlyDictionary<string, RunHistoryItem> latestToday,
        IReadOnlyDictionary<string, RunHistoryItem> latestQueued)
    {
        foreach (var script in Scripts)
        {
            if (script.IsRunning || script.IsBusy)
                continue;

            // The status line includes manual launches. Only a queue run can complete a queue entry.
            script.QueueStatus = script.IsInQueue && latestQueued.TryGetValue(script.Id, out var queued)
                && queued.March7thAccountKey == script.March7thAccountKey
                && (queued.TaskName == script.QueueTaskName ||
                    (queued.TaskName is null && script.March7thTaskId is null or March7thTaskService.DefaultId))
                ? queued.Status switch
                {
                    RunHistoryItemStatus.Succeeded => QueueItemStatus.Succeeded,
                    RunHistoryItemStatus.Failed => QueueItemStatus.Failed,
                    RunHistoryItemStatus.Cancelled => QueueItemStatus.Cancelled,
                    _ => null
                }
                : null;

            if (latestToday.TryGetValue(script.Id, out var item))
            {
                var timeText = (item.EndedAt != default ? item.EndedAt : item.StartedAt).ToLocalTime().ToString("HH:mm");
                switch (item.Status)
                {
                    case RunHistoryItemStatus.Succeeded:
                        script.RunState = ScriptRunState.Idle;
                        script.StatusMessage = item.IssueCount > 0
                            ? Loc.Format("Scripts_DailyCompletedIssues", timeText, item.IssueCount)
                            : Loc.Format("Scripts_DailyCompleted", timeText);
                        break;
                    case RunHistoryItemStatus.Failed:
                        script.RunState = ScriptRunState.Error;
                        script.StatusMessage = string.IsNullOrWhiteSpace(item.ErrorMessage)
                            ? Loc.Format("Scripts_DailyFailedCode", timeText, item.ExitCode)
                            : Loc.Format("Scripts_DailyFailedMsg", timeText, item.ErrorMessage);
                        break;
                    case RunHistoryItemStatus.Cancelled:
                        script.RunState = ScriptRunState.Idle;
                        script.StatusMessage = Loc.Format("Scripts_DailyStopped", timeText);
                        break;
                }
            }
            else
            {
                if (script.RunState == ScriptRunState.Error)
                    script.RunState = ScriptRunState.Idle;
                script.StatusMessage = Loc.Get("Common_Ready");
            }
        }
    }

    [RelayCommand]
    private void OpenReport(ScriptItemViewModel? item)
    {
        if (item?.LastReportPath is not { } path || !File.Exists(path)) return;
        try
        {
            BrowserLauncher.OpenReport(path);
        }
        catch (Exception ex)
        {
            item.StatusMessage = Loc.Format("Scripts_OpenReportFailed", ex.Message);
        }
    }

    private void ApplyScriptState(ScriptItemViewModel item)
    {
        var state = GetOrCreateState(item.Id);
        state.InstalledVersion = item.InstalledVersion;
        state.InstalledAtUtc = DateTimeOffset.UtcNow;
        state.InstalledAssetName = item.LatestRelease?.AssetName;
        state.PreferredSessionMode = item.SelectedSessionMode;
        state.DesktopTargetEnabled = item.DesktopTargetEnabled;
        state.SelectedEmulatorInstanceKeys = item.SelectedEmulatorInstanceKeys.ToList();
        state.RunTask = item.RunTaskStateValue;
        state.March7thTaskLabel = item.March7thTaskLabel;
        state.March7thAccount = item.March7thAccount;
        state.QueueTask = item.QueueTaskStateValue;
        state.QueueResize = item.QueueResizeStateValue;
        state.QueueTimeoutMinutes = item.QueueTimeoutStateValue;
        state.DailyResetHour = item.DailyResetHour;
        state.AutoUpdateBeforeQueue = item.CanDownload && item.AutoUpdateBeforeQueue;
    }

    public async Task SaveScriptStateAsync(ScriptItemViewModel item)
    {
        ApplyScriptState(item);
        await _stateStore.SaveAsync(_appState);
    }
}

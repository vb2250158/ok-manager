using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.App.Services;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

/// <summary>The About page: the running version, app updates, and links to the project's website, community, source and sponsor page.</summary>
public partial class AboutViewModel : ViewModelBase
{
    public const string WebsiteUrl = "https://ok-script.com/ok-manager/";
    public const string CommunityUrl = "https://ok-script.com/community/?project=ok-manager";
    public const string GitHubUrl = "https://github.com/ok-oldking/ok-manager";
    public const string SponsorUrl = "https://afdian.com/a/ok-oldking";

    private readonly StateStoreService _stateStore;
    private readonly AppState _appState;
    private readonly AppUpdateService _updateService;
    private readonly LogHubService? _logHub;
    private bool _isSyncingState;

    public AboutViewModel(
        StateStoreService stateStore,
        AppState appState,
        AppUpdateService updateService,
        LogHubService? logHub = null)
    {
        _stateStore = stateStore;
        _appState = appState;
        _updateService = updateService;
        _logHub = logHub;
        _autoCheckAppUpdate = appState.AutoCheckAppUpdate;
    }

    public string VersionText => $"v{AppUpdateService.CurrentVersion}";

    /// <summary>Asks the user to confirm (title, message, confirm button). Set by the view.</summary>
    public Func<string, string, string, Task<bool>>? ConfirmHandler { get; set; }

    /// <summary>True while a project is installing or running, or the queue runs. Set by the main view model.</summary>
    public Func<bool>? IsWorkInProgress { get; set; }

    /// <summary>Raised when a newer version is found (also by the startup check).</summary>
    public event Action<AppUpdateInfo>? UpdateFound;

    [ObservableProperty]
    private bool _autoCheckAppUpdate;

    [ObservableProperty]
    private string _updateStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyPropertyChangedFor(nameof(UpdateTitle))]
    [NotifyPropertyChangedFor(nameof(UpdateNotes))]
    [NotifyCanExecuteChangedFor(nameof(InstallAppUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenReleasePageCommand))]
    private AppUpdateInfo? _availableUpdate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckAppUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallAppUpdateCommand))]
    private bool _isCheckingUpdate;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckAppUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallAppUpdateCommand))]
    private bool _isUpdating;

    [ObservableProperty]
    private double _updateProgress;

    public bool HasUpdate => AvailableUpdate is not null;

    public string UpdateTitle => AvailableUpdate is { } u
        ? Loc.Format("Settings_NewVersionFmt", u.TagName) + (u.PublishedAt is { } d ? $" ({d.ToLocalTime():yyyy-MM-dd})" : string.Empty)
        : string.Empty;

    /// <summary>The changelog sections of the new versions, as plain text.</summary>
    public string UpdateNotes => AvailableUpdate is { } u ? FormatNotes(u.Notes) : string.Empty;

    /// <summary>Syncs update preferences from <see cref="AppState"/> after async startup load.</summary>
    public void ApplyLoadedState()
    {
        _isSyncingState = true;
        try
        {
            AutoCheckAppUpdate = _appState.AutoCheckAppUpdate;
        }
        finally
        {
            _isSyncingState = false;
        }
    }

    /// <summary>Refreshes localized computed strings when the active language changes.</summary>
    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(UpdateTitle));
        OnPropertyChanged(nameof(UpdateNotes));
    }

    async partial void OnAutoCheckAppUpdateChanged(bool value)
    {
        if (_isSyncingState || _appState.AutoCheckAppUpdate == value) return;
        _appState.AutoCheckAppUpdate = value;
        await _stateStore.SaveAsync(_appState);
    }

    /// <summary>Startup check: silent on errors and when up to date.</summary>
    public async Task CheckOnStartupAsync()
    {
        if (!_appState.AutoCheckAppUpdate) return;
        await CheckAsync(silent: true);
    }

    private bool CanCheckAppUpdate() => !IsCheckingUpdate && !IsUpdating;

    [RelayCommand(CanExecute = nameof(CanCheckAppUpdate))]
    private Task CheckAppUpdateAsync() => CheckAsync(silent: false);

    private async Task CheckAsync(bool silent)
    {
        IsCheckingUpdate = true;
        if (!silent) UpdateStatus = Loc.Get("Settings_CheckingUpdate");
        try
        {
            var update = await _updateService.CheckForUpdateAsync();
            if (update is null)
            {
                AvailableUpdate = null;
                if (!silent) UpdateStatus = Loc.Get("Settings_UpToDate");
            }
            else
            {
                ApplyDiscoveredUpdate(update);
            }
        }
        catch (Exception ex)
        {
            if (!silent) UpdateStatus = Loc.Format("Settings_CheckUpdateFailed", ex.Message);
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    /// <summary>Surfaces an update found during a check (including CDK validation).</summary>
    public void ApplyDiscoveredUpdate(AppUpdateInfo update)
    {
        AvailableUpdate = update;
        var sourcePart = string.IsNullOrWhiteSpace(update.SourceLabel) ? string.Empty : $"{update.SourceLabel}, ";
        UpdateStatus = !update.CanApply
            ? Loc.Get("Settings_NoUpdatePackage")
            : update.DownloadSize > 0
                ? Loc.Format(update.SizeIsUpperBound ? "Settings_UpdateFoundUpToFmt" : "Settings_UpdateFoundFmt",
                    update.TagName, sourcePart, FormatSize(update.DownloadSize))
                : string.IsNullOrWhiteSpace(update.SourceLabel)
                    ? Loc.Format("Settings_UpdateFoundNoSizeFmt", update.TagName)
                    : Loc.Format("Settings_UpdateFoundSourceFmt", update.TagName, update.SourceLabel);
        UpdateFound?.Invoke(update);
    }

    private bool CanInstallAppUpdate() => AvailableUpdate?.CanApply == true && !IsCheckingUpdate && !IsUpdating;

    private static string FormatSize(long bytes)
        => bytes >= 1024 * 1024 ? $"{bytes / 1048576.0:F1} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    [RelayCommand(CanExecute = nameof(CanInstallAppUpdate))]
    private async Task InstallAppUpdateAsync()
    {
        if (AvailableUpdate is not { } update) return;

        var message = IsWorkInProgress?.Invoke() == true
            ? Loc.Format("Settings_ConfirmUpdateBusy", update.TagName)
            : Loc.Format("Settings_ConfirmUpdateIdle", update.TagName);
        if (ConfirmHandler is not null && !await ConfirmHandler(Loc.Get("Settings_ConfirmUpdateTitle"), message, Loc.Get("Settings_UpdateAndRestart")))
            return;

        IsUpdating = true;
        UpdateProgress = 0;
        try
        {
            var progress = new Progress<InstallProgressReport>(r =>
            {
                UpdateProgress = r.Percentage;
                UpdateStatus = r.TotalBytes > 0
                    ? $"{r.Stage} {FormatSize(r.BytesTransferred)} / {FormatSize(r.TotalBytes)}"
                    : r.Detail ?? r.Stage;
            });
            var payload = await _updateService.DownloadAsync(update, AppContext.BaseDirectory, progress);

            UpdateStatus = Loc.Get("Settings_ReplacingFiles");
            UpdateProgress = 96;
            await Task.Run(() => AppUpdateService.ApplyUpdate(payload, AppContext.BaseDirectory));

            UpdateProgress = 100;
            UpdateStatus = Loc.Get("Settings_UpdateRestarting");
            await Dispatcher.UIThread.InvokeAsync(AppRestart.RestartApp);
        }
        catch (Exception ex)
        {
            var safeMessage = MirrorChyanService.SanitizeLogMessage(ex.Message);
            _logHub?.LogError("system", $"更新 OK脚本管家 到 {update.TagName} 失败: {safeMessage}", "更新");
            UpdateStatus = Loc.Format("Settings_UpdateFailed", safeMessage);
            IsUpdating = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasUpdate))]
    private void OpenReleasePage()
    {
        var url = AvailableUpdate?.ReleaseUrl ?? $"https://github.com/{AppUpdateService.DefaultRepo}/releases/latest";
        OpenLink(url);
    }

    /// <summary>Changelog markdown to plain text: "## v1.2.3 (date)" headings and "- " bullets.</summary>
    public static string FormatNotes(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return Loc.Get("Settings_NoReleaseNotes");
        var lines = markdown.Replace("\r\n", "\n").Split('\n').Select(line =>
        {
            var t = line.TrimEnd();
            if (t.StartsWith("### ")) return t[4..];
            if (t.StartsWith("## ")) return t[3..];
            if (t.StartsWith("- ") || t.StartsWith("* ")) return "• " + t[2..];
            return t;
        });
        return string.Join("\n", lines).Replace("**", string.Empty).Replace("`", string.Empty).Trim();
    }

    [ObservableProperty]
    private string _linkError = string.Empty;

    [RelayCommand]
    private void OpenLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            BrowserLauncher.OpenUrl(url);
            LinkError = string.Empty;
        }
        catch (Exception)
        {
            LinkError = Loc.Format("About_LinkFailed", url);
        }
    }
}

using System.Diagnostics;
using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public sealed record ThemeOption(string Key, string Label)
{
    public override string ToString() => Label;
}

public sealed record LanguageOption(string Key, string Label)
{
    public override string ToString() => Label;
}

public sealed record GameGpuOption(string Mode, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Global settings page: language, theme, run reports, daily reset hour, and the MirrorChyan CDK shared by all projects.</summary>
public partial class SettingsViewModel : ViewModelBase
{
    private readonly StateStoreService _stateStore;
    private readonly AppState _appState;
    private readonly AppUpdateService _updateService;
    private bool _isRefreshingLocale;

    public SettingsViewModel(StateStoreService stateStore, AppState appState, AppUpdateService updateService)
    {
        _stateStore = stateStore;
        _appState = appState;
        _updateService = updateService;
        _extendReportRetention = appState.ExtendReportRetention;
        _runReportEnabled = appState.RunReportEnabled;

        _languages = BuildLanguageOptions();
        _themes = BuildThemeOptions();
        _reportIntervals = BuildReportIntervals();
        _stuckMinuteOptions = BuildStuckMinuteOptions();

        _selectedLanguage = FindLanguage(_languages, appState.LanguagePreference);
        _selectedTheme = FindTheme(_themes, appState.ThemePreference);
        _selectedReportInterval = Closest(_reportIntervals, appState.RunReportIntervalSeconds);
        _selectedStuckMinutes = Closest(_stuckMinuteOptions, appState.RunReportStuckMinutes);
        _selectedDailyResetHour = Closest(DailyResetHourOptions, DailyResetSchedule.NormalizeResetHour(appState.DailyResetHour));
        _gameGpuOptions = BuildGameGpuOptions();
        _selectedGameGpu = FindGameGpu(_gameGpuOptions, appState.GameGpuPreference);

        ApplyTheme(_selectedTheme.Key);
        Reload();
    }

    [ObservableProperty] private bool _proxyEnabled;
    [ObservableProperty] private string _proxyAddress = UpdateProxy.DefaultAddress;
    [ObservableProperty] private string _proxyStatus = string.Empty;

    partial void OnProxyEnabledChanged(bool value) => ProxyStatus = string.Empty;
    partial void OnProxyAddressChanged(string value) => ProxyStatus = string.Empty;

    [RelayCommand]
    private async Task SaveProxyAsync()
    {
        var address = UpdateProxy.Parse(ProxyAddress);
        if (ProxyEnabled && address is null)
        {
            ProxyStatus = Loc.Get("Settings_ProxyInvalid");
            return;
        }

        var oldEnabled = _appState.UpdateProxyEnabled;
        var oldAddress = _appState.UpdateProxyAddress;
        _appState.UpdateProxyEnabled = ProxyEnabled;
        _appState.UpdateProxyAddress = address?.GetLeftPart(UriPartial.Authority) ?? UpdateProxy.DefaultAddress;
        try
        {
            await _stateStore.SaveAsync(_appState);
            UpdateProxy.Shared.Configure(_appState.UpdateProxyEnabled ? address : null);
            ProxyAddress = _appState.UpdateProxyAddress;
            ProxyStatus = Loc.Get("Settings_ProxySaved");
        }
        catch (Exception ex)
        {
            _appState.UpdateProxyEnabled = oldEnabled;
            _appState.UpdateProxyAddress = oldAddress;
            ProxyStatus = ex.Message;
        }
    }

    private static IReadOnlyList<LanguageOption> BuildLanguageOptions() => new[]
    {
        new LanguageOption(AppLanguageHelper.SystemPreference, Loc.Get("Settings_LangSystem")),
        new LanguageOption(AppLanguageHelper.ZhHansCode, "简体中文"),
        new LanguageOption(AppLanguageHelper.ZhHantCode, "繁體中文"),
        new LanguageOption(AppLanguageHelper.EnCode, "English")
    };

    private static IReadOnlyList<ThemeOption> BuildThemeOptions() => new[]
    {
        new ThemeOption("Default", Loc.Get("Settings_ThemeSystem")),
        new ThemeOption("Dark", Loc.Get("Settings_ThemeDark")),
        new ThemeOption("Light", Loc.Get("Settings_ThemeLight"))
    };

    private static IReadOnlyList<NumberOption> BuildReportIntervals() => new[] { 3, 5, 10, 15, 30, 60 }
        .Select(s => new NumberOption(s, Loc.Format("Settings_EveryNSeconds", s))).ToArray();

    private static IReadOnlyList<NumberOption> BuildStuckMinuteOptions() => new[] { 2, 3, 5, 10, 15, 30 }
        .Select(m => new NumberOption(m, Loc.Format("Settings_NMinutes", m))).ToArray();

    private static LanguageOption FindLanguage(IReadOnlyList<LanguageOption> options, string? key)
    {
        var normalized = AppLanguageHelper.NormalizePreference(key);
        return options.FirstOrDefault(l => string.Equals(l.Key, normalized, StringComparison.OrdinalIgnoreCase)) ?? options[0];
    }

    private static ThemeOption FindTheme(IReadOnlyList<ThemeOption> options, string? key)
        => options.FirstOrDefault(t => string.Equals(t.Key, key, StringComparison.OrdinalIgnoreCase)) ?? options[0];

    [ObservableProperty]
    private IReadOnlyList<LanguageOption> _languages;

    [ObservableProperty]
    private LanguageOption _selectedLanguage;

    [ObservableProperty]
    private IReadOnlyList<ThemeOption> _themes;

    [ObservableProperty]
    private ThemeOption _selectedTheme;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCdkCommand))]
    private string _cdkInput = string.Empty;

    partial void OnCdkInputChanged(string value) => CdkError = string.Empty;

    [ObservableProperty]
    private string _cdkStatus = string.Empty;

    [ObservableProperty]
    private string _cdkError = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCdkCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearCdkCommand))]
    private bool _isValidatingCdk;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearCdkCommand))]
    private bool _hasCdk;

    /// <summary>Shows a modal error alert (title, message). Set by the view.</summary>
    public Func<string, string, Task>? AlertHandler { get; set; }

    /// <summary>Re-reads saved values (the CDK can also be entered while adding a project).</summary>
    public void Reload()
    {
        ProxyEnabled = _appState.UpdateProxyEnabled;
        ProxyAddress = _appState.UpdateProxyAddress;
        ProxyStatus = string.Empty;
        CdkInput = _appState.MirrorChyanCdk ?? string.Empty;
        HasCdk = !string.IsNullOrWhiteSpace(_appState.MirrorChyanCdk);
        CdkError = string.Empty;
        CdkStatus = HasCdk ? Loc.Get("Settings_CdkSet") : Loc.Get("Settings_CdkNotSet");
    }

    /// <summary>Refreshes localized dropdown labels and computed strings when the active language changes.</summary>
    public void RefreshLocalization()
    {
        _isRefreshingLocale = true;
        try
        {
            var langKey = _appState.LanguagePreference;
            var themeKey = _appState.ThemePreference;
            var intervalVal = _appState.RunReportIntervalSeconds;
            var stuckVal = _appState.RunReportStuckMinutes;

            Languages = BuildLanguageOptions();
            SelectedLanguage = FindLanguage(Languages, langKey);

            Themes = BuildThemeOptions();
            SelectedTheme = FindTheme(Themes, themeKey);

            ReportIntervals = BuildReportIntervals();
            SelectedReportInterval = Closest(ReportIntervals, intervalVal);

            StuckMinuteOptions = BuildStuckMinuteOptions();
            SelectedStuckMinutes = Closest(StuckMinuteOptions, stuckVal);

            GameGpuOptions = BuildGameGpuOptions();
            SelectedGameGpu = FindGameGpu(GameGpuOptions, _appState.GameGpuPreference);

            CdkStatus = HasCdk ? Loc.Get("Settings_CdkSet") : Loc.Get("Settings_CdkNotSet");
        }
        finally
        {
            _isRefreshingLocale = false;
        }
    }

    /// <summary>Syncs all settings from <see cref="AppState"/> after async startup load.</summary>
    public void ApplyLoadedState()
    {
        _isRefreshingLocale = true;
        try
        {
            ExtendReportRetention = _appState.ExtendReportRetention;
            RunReportEnabled = _appState.RunReportEnabled;
            SelectedDailyResetHour = Closest(DailyResetHourOptions, DailyResetSchedule.NormalizeResetHour(_appState.DailyResetHour));
            SelectedGameGpu = FindGameGpu(GameGpuOptions, _appState.GameGpuPreference);
            Loc.SetLanguage(_appState.LanguagePreference);
            ApplyTheme(_appState.ThemePreference);
        }
        finally
        {
            _isRefreshingLocale = false;
        }

        RefreshLocalization();
        Reload();
    }

    async partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        if (value is null || _isRefreshingLocale) return;
        var changed = !string.Equals(_appState.LanguagePreference, value.Key, StringComparison.OrdinalIgnoreCase);
        _appState.LanguagePreference = value.Key;
        Loc.SetLanguage(value.Key);
        if (changed)
        {
            await _stateStore.SaveAsync(_appState);
        }
    }

    async partial void OnSelectedThemeChanged(ThemeOption value)
    {
        if (value is null || _isRefreshingLocale) return;
        ApplyTheme(value.Key);
        if (_appState.ThemePreference == value.Key) return;
        _appState.ThemePreference = value.Key;
        await _stateStore.SaveAsync(_appState);
    }

    private bool CanSaveCdk() => !IsValidatingCdk && !string.IsNullOrWhiteSpace(CdkInput);

    [RelayCommand(CanExecute = nameof(CanSaveCdk))]
    private async Task SaveCdkAsync()
    {
        var cdk = CdkInput.Trim();
        if (string.IsNullOrWhiteSpace(cdk)) return;

        IsValidatingCdk = true;
        CdkError = string.Empty;
        CdkStatus = Loc.Get("Settings_CdkValidating");
        try
        {
            var update = await _updateService.ValidateMirrorChyanCdkAsync(cdk);
            _appState.MirrorChyanCdk = cdk;
            await _stateStore.SaveAsync(_appState);
            HasCdk = true;
            CdkStatus = Loc.Get("Settings_CdkSaved");
            if (update is not null)
            {
                UpdateDiscovered?.Invoke(update);
            }
        }
        catch (Exception ex)
        {
            CdkStatus = HasCdk ? Loc.Get("Settings_CdkSet") : Loc.Get("Settings_CdkNotSet");
            CdkError = ex.Message;
            if (AlertHandler is not null)
            {
                await AlertHandler(Loc.Get("Cdk_InvalidAlertTitle"), ex.Message);
            }
        }
        finally
        {
            IsValidatingCdk = false;
        }
    }

    private bool CanClearCdk() => HasCdk && !IsValidatingCdk;

    [RelayCommand(CanExecute = nameof(CanClearCdk))]
    private async Task ClearCdkAsync()
    {
        _appState.MirrorChyanCdk = null;
        await _stateStore.SaveAsync(_appState);
        CdkInput = string.Empty;
        CdkError = string.Empty;
        HasCdk = false;
        CdkStatus = Loc.Get("Settings_CdkCleared");
    }

    [RelayCommand]
    private void OpenMirrorChyanSite()
    {
        Process.Start(new ProcessStartInfo("https://mirrorchyan.com/?source=ok-manager_settings") { UseShellExecute = true });
    }

    /// <summary>Raised when CDK validation discovers a newer app version.</summary>
    public event Action<AppUpdateInfo>? UpdateDiscovered;

    // ---- 运行报告 ----

    public sealed record NumberOption(int Value, string Label)
    {
        public override string ToString() => Label;
    }

    [ObservableProperty]
    private IReadOnlyList<NumberOption> _reportIntervals;

    [ObservableProperty]
    private IReadOnlyList<NumberOption> _stuckMinuteOptions;

    public IReadOnlyList<NumberOption> DailyResetHourOptions { get; } = Enumerable.Range(0, 24)
        .Select(h => new NumberOption(h, $"{h:D2}:00")).ToArray();

    /// <summary>Raised when the user changes the daily refresh hour.</summary>
    public event Action<int>? DailyResetHourChanged;

    private static NumberOption Closest(IReadOnlyList<NumberOption> options, int value)
        => options.OrderBy(o => Math.Abs(o.Value - value)).First();

    [ObservableProperty]
    private bool _runReportEnabled;

    [ObservableProperty]
    private NumberOption _selectedReportInterval;

    [ObservableProperty]
    private NumberOption _selectedStuckMinutes;

    [ObservableProperty]
    private NumberOption _selectedDailyResetHour;

    [ObservableProperty] private bool _extendReportRetention;

    async partial void OnExtendReportRetentionChanged(bool value)
    {
        if (_isRefreshingLocale || _appState.ExtendReportRetention == value) return;
        _appState.ExtendReportRetention = value;
        await _stateStore.SaveAsync(_appState);
    }

    async partial void OnRunReportEnabledChanged(bool value)
    {
        if (_isRefreshingLocale || _appState.RunReportEnabled == value) return;
        _appState.RunReportEnabled = value;
        await _stateStore.SaveAsync(_appState);
    }

    async partial void OnSelectedReportIntervalChanged(NumberOption value)
    {
        if (value is null || _isRefreshingLocale || _appState.RunReportIntervalSeconds == value.Value) return;
        _appState.RunReportIntervalSeconds = value.Value;
        await _stateStore.SaveAsync(_appState);
    }

    async partial void OnSelectedStuckMinutesChanged(NumberOption value)
    {
        if (value is null || _isRefreshingLocale || _appState.RunReportStuckMinutes == value.Value) return;
        _appState.RunReportStuckMinutes = value.Value;
        await _stateStore.SaveAsync(_appState);
    }

    async partial void OnSelectedDailyResetHourChanged(NumberOption value)
    {
        if (value is null || _isRefreshingLocale || _appState.DailyResetHour == value.Value) return;
        _appState.DailyResetHour = value.Value;
        await _stateStore.SaveAsync(_appState);
        DailyResetHourChanged?.Invoke(value.Value);
    }

    // ── Game GPU ─────────────────────────────────────────────────────────────

    /// <summary>Raised after the user picks another game GPU; the new mode is already saved.</summary>
    public event Action<string>? GameGpuPreferenceChanged;

    [ObservableProperty]
    private IReadOnlyList<GameGpuOption> _gameGpuOptions;

    [ObservableProperty]
    private GameGpuOption _selectedGameGpu;

    /// <summary>Which game exes the setting was last written to, shown under the picker.</summary>
    [ObservableProperty]
    private string _gameGpuStatus = string.Empty;

    private static IReadOnlyList<GameGpuOption> BuildGameGpuOptions()
    {
        var options = new List<GameGpuOption>
        {
            new(GameGpuPreferenceService.ModeUnchanged, Loc.Get("Settings_GameGpuUnchanged")),
            new(GameGpuPreferenceService.ModeAuto, Loc.Get("Settings_GameGpuAuto")),
            new(GameGpuPreferenceService.ModeHighPerformance, Loc.Get("Settings_GameGpuHigh")),
            new(GameGpuPreferenceService.ModePowerSaving, Loc.Get("Settings_GameGpuPower")),
        };
        try
        {
            foreach (var gpu in ScriptManager.Win32.GpuAdapterList.Get())
                options.Add(new(GameGpuPreferenceService.AdapterPrefix + gpu.AdapterKey, gpu.Name));
        }
        catch
        {
            // No DXGI: the generic choices still work.
        }
        return options;
    }

    private static GameGpuOption FindGameGpu(IReadOnlyList<GameGpuOption> options, string? mode)
    {
        var found = options.FirstOrDefault(o => string.Equals(o.Mode, mode ?? string.Empty, StringComparison.OrdinalIgnoreCase));
        if (found is not null) return found;
        // A GPU that is not installed (any more): keep it selectable so the choice is not silently dropped.
        return mode is { Length: > 0 }
            ? new GameGpuOption(mode, mode.StartsWith(GameGpuPreferenceService.AdapterPrefix, StringComparison.Ordinal)
                ? mode[GameGpuPreferenceService.AdapterPrefix.Length..] : mode)
            : options[0];
    }

    /// <summary>Shows a confirmation (title, message, confirm button text); true to go ahead.</summary>
    public Func<string, string, string, Task<bool>>? ConfirmGameGpuHandler { get; set; }

    async partial void OnSelectedGameGpuChanged(GameGpuOption value)
    {
        if (value is null || _isRefreshingLocale || string.Equals(_appState.GameGpuPreference, value.Mode, StringComparison.Ordinal)) return;

        // Anything but "Don't change" rewrites Windows settings that also apply on the main desktop: ask first.
        if (GameGpuPreferenceService.IsActive(value.Mode) && ConfirmGameGpuHandler is not null
            && !await ConfirmGameGpuHandler(
                Loc.Get("Settings_GameGpuConfirmTitle"),
                Loc.Format("Settings_GameGpuConfirmMessage", value.Label),
                Loc.Get("Settings_GameGpuConfirmBtn")))
        {
            var previous = FindGameGpu(GameGpuOptions, _appState.GameGpuPreference);
            // After the combo box finishes its own selection change, or it keeps showing the refused choice.
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _isRefreshingLocale = true;
                try { SelectedGameGpu = previous; }
                finally { _isRefreshingLocale = false; }
            });
            return;
        }

        _appState.GameGpuPreference = value.Mode;
        GameGpuStatus = string.Empty;
        await _stateStore.SaveAsync(_appState);
        GameGpuPreferenceChanged?.Invoke(value.Mode);
    }

    public static void ApplyTheme(string preference)
    {
        if (Application.Current is null) return;
        Application.Current.RequestedThemeVariant = preference switch
        {
            "Dark" => ThemeVariant.Dark,
            "Light" => ThemeVariant.Light,
            _ => ThemeVariant.Default
        };
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public sealed record InstallResult(bool Succeeded, bool Cancelled, string? Error)
{
    public static readonly InstallResult Success = new(true, false, null);
    public static readonly InstallResult WasCancelled = new(false, true, null);
    public static InstallResult Failed(string error) => new(false, false, error);
    public static InstallResult Failed(string error, Exception cause, CancellationToken ct, bool repairing = false) =>
        Failed(error) with
        {
            Cancelled = ct.IsCancellationRequested && cause is OperationCanceledException or QueueInstallExitUnconfirmedException,
            SkipQueueRun = repairing || cause is GitCheckoutRecoveryException or QueueInstallStalledException
                or QueueInstallExitUnconfirmedException || cause.InnerException is GitCheckoutRecoveryException
        };

    public bool SkipQueueRun { get; init; }
}

/// <summary>State of the modal download/install window.</summary>
public partial class InstallDialogViewModel : ViewModelBase
{
    private readonly CancellationTokenSource _cts;

    private readonly TimeProvider _clock;
    private long? _started;
    private long _received, _total;
    private bool _githubRequest, _dismissed;

    public InstallDialogViewModel(ScriptManifest manifest, CancellationTokenSource cts, bool hasCdk,
        TimeProvider? clock = null)
    {
        ProjectName = manifest.GetLocalizedName();
        _cts = cts;
        _clock = clock ?? TimeProvider.System;
        _stage = Loc.Get("Install_FetchingVersion");
        HasMirror = manifest.GetDownloadSources().Any(s =>
            s.Type == DownloadSourceType.MirrorChyan && !string.IsNullOrWhiteSpace(s.ResourceId));
        MirrorLabel = Loc.Get(hasCdk ? "Install_OpenMirror" : "Install_BuyCdk");
        BaiduLink = HttpsLink(manifest.ShareLinks?.Baidu);
        QuarkLink = HttpsLink(manifest.ShareLinks?.Quark);
    }

    private static string? HttpsLink(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            ? uri.AbsoluteUri : null;

    public bool HasMirror { get; }
    public string MirrorLabel { get; }
    public string? BaiduLink { get; }
    public string? QuarkLink { get; }
    public bool HasBaidu => BaiduLink is not null;
    public bool HasQuark => QuarkLink is not null;
    public bool HasAlternatives => HasMirror || HasBaidu || HasQuark;

    [ObservableProperty]
    private bool _showAlternatives;

    [ObservableProperty]
    private string _linkError = string.Empty;

    public string ProjectName { get; }
    public string Title => Loc.Format("Install_TitleFmt", ProjectName);

    /// <summary>Raised when the window should close.</summary>
    public event Action? CloseRequested;

    [ObservableProperty]
    private string _stage;

    [ObservableProperty]
    private string _detail = string.Empty;

    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private bool _isIndeterminate = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    private bool _isRunning = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    private bool _isCancelling;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    public bool CanCancel => IsRunning && !IsCancelling;

    public void SetDownloadSource(DownloadSource source)
    {
        _githubRequest = HasAlternatives && source.Type == DownloadSourceType.GitHubRelease;
        _started = null;
        ShowAlternatives = false;
    }

    // The window ticks even when the connection stalls and stops reporting bytes.
    public void CheckDownloadSpeed()
    {
        if (_started is not { } start || !CanCancel || _dismissed || ShowAlternatives || _total <= _received)
            return;

        var elapsed = _clock.GetElapsedTime(start);
        if (elapsed.TotalSeconds >= 20 && (_total - _received) * elapsed.TotalSeconds > _received * 3600d)
            ShowAlternatives = true;
    }

    [RelayCommand]
    private void KeepDownloading()
    {
        _dismissed = true;
        ShowAlternatives = false;
    }

    [RelayCommand]
    private void OpenAlternative(string? link)
    {
        if (!ShowAlternatives || link is null) return;
        try
        {
            BrowserLauncher.OpenUrl(link);
        }
        catch (Exception)
        {
            LinkError = Loc.Format("About_LinkFailed", link);
            return;
        }
        if (IsRunning) Cancel();
        else Close();
    }

    public void Report(InstallProgressReport report)
    {
        if (!CanCancel) return;
        if (_githubRequest && report.IsDownloading)
        {
            _started ??= _clock.GetTimestamp();
            _received = report.BytesTransferred;
            _total = report.TotalBytes;
        }
        else
        {
            _githubRequest = false;
            _started = null;
            ShowAlternatives = false;
        }
        Stage = report.Stage;
        Detail = report.Detail ?? string.Empty;
        Percent = report.Percentage;
        IsIndeterminate = false;
    }

    public void SetStage(string stage)
    {
        Stage = stage;
        Detail = string.Empty;
        IsIndeterminate = true;
    }

    public void Fail(string message)
    {
        IsRunning = false;
        HasError = true;
        ShowAlternatives = _githubRequest && !IsCancelling;
        Stage = Loc.Get("Install_Failed");
        ErrorMessage = message;
    }

    public void RequestClose()
    {
        IsRunning = false;
        ShowAlternatives = false;
        CloseRequested?.Invoke();
    }

    [RelayCommand]
    public void Cancel()
    {
        if (!IsRunning || IsCancelling) return;
        IsCancelling = true;
        ShowAlternatives = false;
        Stage = Loc.Get("Install_Cancelling");
        Detail = string.Empty;
        IsIndeterminate = true;
        _cts.Cancel();
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}

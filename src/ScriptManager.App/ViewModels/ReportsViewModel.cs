using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public sealed partial class RunHistoryItemViewModel : ViewModelBase
{
    private readonly RunHistoryItem _item;

    private readonly bool _confirmedNonStart;

    public RunHistoryItemViewModel(RunHistoryItem item, bool confirmedNonStart = false)
    {
        _item = item;
        _confirmedNonStart = confirmedNonStart;
    }

    public string ScriptId => _item.ScriptId;
    public string ScriptName => string.IsNullOrWhiteSpace(_item.ScriptName) ? _item.ScriptId : _item.ScriptName;
    public string TargetName => _item.TargetName;
    public string? TaskName => _item.TaskName;
    public bool HasTaskName => !string.IsNullOrWhiteSpace(_item.TaskName);
    public string TimeRangeText => $"{_item.StartedAt.ToLocalTime():HH:mm:ss} – {_item.EndedAt.ToLocalTime():HH:mm:ss}";
    public string DurationText => FormatDuration(_item.EndedAt - _item.StartedAt);
    public string TimingText => $"{TimeRangeText} · {DurationText}";
    public int IssueCount => _item.IssueCount;
    public bool HasIssues => _item.IssueCount > 0;
    public string IssueBadgeText => _item.IssueCount > 0 ? Loc.Format("Reports_IssueFound", _item.IssueCount) : Loc.Get("Reports_NoIssues");
    public string? ErrorMessage => _item.ErrorMessage;
    public bool HasErrorMessage => !string.IsNullOrWhiteSpace(_item.ErrorMessage);
    public string? ReportPath => _item.ReportPath;
    public bool HasReport => !string.IsNullOrWhiteSpace(_item.ReportPath) && File.Exists(_item.ReportPath);

    public string AttemptText => RunHistoryEvidence.HasDispatchNotice(_item)
        ? Loc.Get(_confirmedNonStart ? "Reports_HelperNotStarted" : "Reports_StartUnconfirmed")
        : _item.RunCount is > 0 && _item.GameDay is { } day
        ? Loc.Format("Reports_GameDayAttempt", day.ToString("O"), _item.RunCount)
        : string.Empty;

    private RunClaimStatus ClaimStatus => RunHistoryEvidence.GetClaimStatus(_item);
    public bool IsClaimed => ClaimStatus == RunClaimStatus.Verified;
    public bool IsClaimUnverified => ClaimStatus is RunClaimStatus.Unverified or RunClaimStatus.AccountUnknown;
    public string ClaimText => Loc.Get(ClaimStatus switch
    {
        RunClaimStatus.Verified => "Reports_ClaimVerified",
        RunClaimStatus.Unverified => "Reports_ClaimUnverified",
        RunClaimStatus.AccountUnknown => "Reports_ClaimAccountUnknown",
        RunClaimStatus.OutsideDailyTask => "Reports_ClaimOutsideDailyTask",
        _ => "Reports_ClaimUnchecked"
    });

    public bool IsSucceeded => _item.Status == RunHistoryItemStatus.Succeeded;
    public bool IsFailed => _item.Status == RunHistoryItemStatus.Failed;
    public bool IsCancelled => _item.Status == RunHistoryItemStatus.Cancelled;

    public string StatusText => _item.Status switch
    {
        RunHistoryItemStatus.Succeeded => Loc.Get("Reports_ItemSucceeded"),
        RunHistoryItemStatus.Failed => Loc.Get("Reports_ItemFailed"),
        RunHistoryItemStatus.Cancelled => Loc.Get("Reports_ItemCancelled"),
        _ => Loc.Get("Common_Unknown")
    };

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        if (duration.TotalHours >= 1)
            return Loc.Format("Reports_DurationHms", (int)duration.TotalHours, duration.Minutes, duration.Seconds);
        if (duration.TotalMinutes >= 1)
            return Loc.Format("Reports_DurationMs", duration.Minutes, duration.Seconds);
        return Loc.Format("Reports_DurationS", Math.Max(0, (int)Math.Round(duration.TotalSeconds)));
    }
}

public sealed partial class RunHistoryEntryViewModel : ViewModelBase
{
    public RunHistoryEntry Entry { get; }

    public RunHistoryEntryViewModel(RunHistoryEntry entry, IReadOnlySet<RunHistoryItem>? nonStarts = null)
    {
        Entry = entry;
        Items = new ObservableCollection<RunHistoryItemViewModel>(
            entry.Items.Select(i => new RunHistoryItemViewModel(i, nonStarts?.Contains(i) == true)));
    }

    public ObservableCollection<RunHistoryItemViewModel> Items { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandButtonText))]
    private bool _isExpanded;

    public string ExpandButtonText => IsExpanded ? Loc.Get("Reports_Collapse") : Loc.Get("Reports_Expand");

    public string RunTypeText => Loc.Get(Entry.IsQueueRun ? "Reports_QueueRun" :
        RunHistoryEvidence.HasMultipleProjects(Entry) ? "Reports_MultiProjectRun" : "Reports_SingleRun");

    public string TitleText => Entry.IsQueueRun
        ? Loc.Format("Reports_QueueRunTitle", Entry.Items.Count)
        : Entry.Items.Count == 1
            ? Entry.Items[0].ScriptName
            : RunTypeText;

    public string AppsPreviewText => Entry.Items.Count == 0
        ? string.Empty
        : string.Join(" → ", Entry.Items.Select(i => i.ScriptName).Distinct());

    public bool ShowAppsPreview => Entry.IsQueueRun && Entry.Items.Count > 0;

    public string StartedAtText => Entry.StartedAt.ToLocalTime().ToString("HH:mm:ss");
    public string DurationText => RunHistoryItemViewModel.FormatDuration(Entry.EndedAt - Entry.StartedAt);
    public string SummaryText => Entry.Summary;

    public bool IsSucceeded => !Entry.IsIncomplete && Entry.Outcome == RunHistoryOutcome.Succeeded;
    public bool IsFailed => !Entry.IsIncomplete && Entry.Outcome is RunHistoryOutcome.Failed or RunHistoryOutcome.PartialFailed;
    public bool IsCancelled => !Entry.IsIncomplete && Entry.Outcome == RunHistoryOutcome.Cancelled;

    public string OutcomeBadgeText => Entry.IsIncomplete ? Loc.Get("Reports_Incomplete") : Entry.Outcome switch
    {
        RunHistoryOutcome.Succeeded => Loc.Get("Reports_OutcomeSucceeded"),
        RunHistoryOutcome.PartialFailed => Loc.Get("Reports_OutcomePartialFailed"),
        RunHistoryOutcome.Failed => Loc.Get("Reports_OutcomeFailed"),
        RunHistoryOutcome.Cancelled => Loc.Get("Reports_OutcomeCancelled"),
        _ => Loc.Get("Common_Unknown")
    };

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}

public sealed class ReportDayGroupViewModel : ViewModelBase
{
    public DateOnly LogicalDate { get; }
    public string HeaderText { get; }
    public string SummaryText { get; }
    public ObservableCollection<RunHistoryEntryViewModel> Runs { get; }

    public ReportDayGroupViewModel(
        DateOnly logicalDate,
        DateOnly currentLogicalDate,
        IReadOnlyList<RunHistoryEntryViewModel> runs)
    {
        LogicalDate = logicalDate;
        HeaderText = DailyResetSchedule.FormatDayHeader(logicalDate, currentLogicalDate);
        Runs = new ObservableCollection<RunHistoryEntryViewModel>(runs);

        var ok = runs.Count(r => r.IsSucceeded);
        var fail = runs.Count(r => r.IsFailed);
        var stop = runs.Count(r => r.IsCancelled);
        var parts = new List<string> { Loc.Format("Reports_DayRuns", runs.Count) };
        if (ok > 0) parts.Add(Loc.Format("Reports_DayOk", ok));
        if (fail > 0) parts.Add(Loc.Format("Reports_DayFail", fail));
        if (stop > 0) parts.Add(Loc.Format("Reports_DayStop", stop));
        SummaryText = string.Join(" · ", parts);
    }
}

public sealed partial class ReportsViewModel : ViewModelBase
{
    private readonly AppPaths _paths;
    private readonly RunHistoryStoreService _store;
    private readonly Func<int> _resetHourProvider;
    private readonly Action<string> _openReport;
    private int _refreshVersion;
    private List<RunHistoryEntry> _cachedEntries = new();

    public ReportsViewModel(AppPaths paths, RunHistoryStoreService store, Func<int> resetHourProvider,
        Action<string>? openReport = null)
    {
        _paths = paths;
        _store = store;
        _resetHourProvider = resetHourProvider;
        _openReport = openReport ?? BrowserLauncher.OpenReport;
        DayGroups.CollectionChanged += (_, _) => NotifySummaryChanged();
    }

    public ObservableCollection<ReportDayGroupViewModel> DayGroups { get; } = new();

    public int TotalRunCount => DayGroups.Sum(g => g.Runs.Count);
    public bool HasRuns => DayGroups.Count > 0;
    public bool HasNoRuns => DayGroups.Count == 0;

    public string HeaderSubtitle
    {
        get
        {
            var resetText = DailyResetSchedule.FormatResetHour(_resetHourProvider());
            return TotalRunCount == 0
                ? Loc.Format("Reports_SubtitleEmpty", resetText, _store.RetentionDays)
                : Loc.Format("Reports_SubtitleCount", TotalRunCount, resetText, _store.RetentionDays);
        }
    }

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    /// <summary>Raised on the UI thread whenever run history is loaded or updated.</summary>
    public event Action<IReadOnlyList<RunHistoryEntry>>? HistoryUpdated;

    public Func<string, string, string, Task<bool>>? ConfirmCleanup { get; set; }
    public Func<Task>? CleanupCompleted { get; set; }
    public Func<bool>? IsRunning { get; set; }
    public Func<Task>? PreserveDailyProgress { get; set; }

    [RelayCommand]
    private async Task CleanReportsAsync(string? parameter)
    {
        if (!Enum.TryParse<ReportRange>(parameter, out var range) || ConfirmCleanup is null) return;
        try
        {
            if (IsRunning?.Invoke() == true) { StatusMessage = Loc.Get("Reports_Busy"); return; }
            var label = Loc.Get("Reports_" + range);
            if (!await ConfirmCleanup(label, Loc.Format("Reports_Confirm", label), Loc.Get("Reports_Clean"))) return;
            using var cleanup = _store.TryBeginCleanup();
            if (cleanup is null || IsRunning?.Invoke() == true) { StatusMessage = Loc.Get("Reports_Busy"); return; }
            if (range == ReportRange.All && PreserveDailyProgress is not null) await PreserveDailyProgress();
            var now = DateTimeOffset.Now;
            var result = await Task.Run(() => _store.CleanAsync(range, now));
            if (CleanupCompleted is not null) await CleanupCompleted();
            if (await RefreshSnapshotAsync())
                StatusMessage = Loc.Format("Reports_CleanResult", result.Entries, result.Folders, result.Failed);
        }
        catch (Exception ex) { StatusMessage = Loc.Format("Reports_CleanError", ex.Message); }
    }

    public void RefreshLocalization() => Regroup();

    internal bool HasHistorySnapshot { get; private set; }

    [RelayCommand]
    public async Task RefreshAsync() => await RefreshSnapshotAsync();

    internal async Task<bool> RefreshSnapshotAsync()
    {
        var version = Interlocked.Increment(ref _refreshVersion);
        var entries = await _store.TryLoadAsync().ConfigureAwait(false);
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // An earlier refresh must not restore deleted runs or overwrite a newly saved run.
            if (version != Volatile.Read(ref _refreshVersion)) return false;
            HasHistorySnapshot = entries != null;
            if (entries == null)
            {
                StatusMessage = Loc.Get("Reports_ProgressUnavailable");
                return false; // Keep the last display and never publish a fabricated empty history.
            }
            _cachedEntries = entries.ToList();
            RebuildGroups();
            StatusMessage = string.Empty;
            HistoryUpdated?.Invoke(_cachedEntries);
            return true;
        });
    }

    public void PrependRun(RunHistoryEntry entry)
    {
        void Apply()
        {
            Interlocked.Increment(ref _refreshVersion);
            _cachedEntries.RemoveAll(e => string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            _cachedEntries.Insert(0, entry);
            RebuildGroups();
            HistoryUpdated?.Invoke(_cachedEntries);
        }

        if (Dispatcher.UIThread.CheckAccess())
            Apply();
        else
            Dispatcher.UIThread.Post(Apply);
    }

    /// <summary>Re-groups cached runs (e.g. when the daily reset hour changes or the day rolls over).</summary>
    public void Regroup()
    {
        void Apply()
        {
            RebuildGroups();
            HistoryUpdated?.Invoke(_cachedEntries);
        }

        if (Dispatcher.UIThread.CheckAccess())
            Apply();
        else
            Dispatcher.UIThread.Post(Apply);
    }

    private void RebuildGroups()
    {
        var resetHour = _resetHourProvider();
        var today = DailyResetSchedule.GetLogicalDate(DateTimeOffset.Now, resetHour);
        var expandedIds = DayGroups
            .SelectMany(g => g.Runs)
            .Where(r => r.IsExpanded)
            .Select(r => r.Entry.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        DayGroups.Clear();

        var nonStarts = RunHistoryEvidence.ConfirmedNonStarts(_cachedEntries.SelectMany(e => e.Items), DateTimeOffset.Now);
        var grouped = _cachedEntries
            .OrderByDescending(e => e.StartedAt)
            .GroupBy(e => DailyResetSchedule.GetLogicalDate(e.StartedAt, resetHour))
            .OrderByDescending(g => g.Key);

        foreach (var group in grouped)
        {
            var runVms = group
                .Select(e => new RunHistoryEntryViewModel(e, nonStarts)
                {
                    IsExpanded = expandedIds.Contains(e.Id)
                })
                .ToList();
            DayGroups.Add(new ReportDayGroupViewModel(group.Key, today, runVms));
        }

        NotifySummaryChanged();
    }

    private void NotifySummaryChanged()
    {
        OnPropertyChanged(nameof(TotalRunCount));
        OnPropertyChanged(nameof(HasRuns));
        OnPropertyChanged(nameof(HasNoRuns));
        OnPropertyChanged(nameof(HeaderSubtitle));
    }

    [RelayCommand]
    private async Task OpenAccountProgressAsync()
    {
        try
        {
            OpenReport(await _store.GetAccountProgressPathAsync(), "Reports_ProgressUnavailable");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            StatusMessage = Loc.Get("Reports_ProgressUnavailable");
        }
    }

    [RelayCommand]
    private void OpenItemReport(RunHistoryItemViewModel? item) =>
        OpenReport(item?.ReportPath, "Reports_FileNotFound");

    private void OpenReport(string? path, string unavailable)
    {
        if (path is null || !File.Exists(path))
        {
            StatusMessage = Loc.Get(unavailable);
            return;
        }
        try
        {
            _openReport(path);
            StatusMessage = string.Empty;
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Reports_OpenFailed", ex.Message);
        }
    }

    [RelayCommand]
    private void OpenReportsFolder()
    {
        var dir = RunMonitor.ReportsRoot(_paths);
        Directory.CreateDirectory(dir);
        try
        {
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusMessage = Loc.Format("Reports_OpenFolderFailed", ex.Message);
        }
    }
}

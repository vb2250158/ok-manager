using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public sealed record March7thAccountOption(string? Value, string Label)
{
    public override string ToString() => Label;
}

public partial class ScriptItemViewModel
{
    private March7thAccountStatus? _accountStatus;
    private Task? _accountRefresh;
    private bool _accountsQueried;
    private string? _savedAccount;
    private March7thAccountOption? _selectedMarch7thAccount;

    [ObservableProperty]
    private IReadOnlyList<March7thAccountOption> _march7thAccountOptions = [];

    internal bool UsesMarch7thAdb(string? planTarget) => IsMarch7th && EmulatorKeysFor(planTarget).Count > 0;
    public bool ShowMarch7thAccounts => IsMarch7th && IsInstalled && !UsesMarch7thAdb(null);
    public string? March7thAccount => IsMarch7th ? _savedAccount : null;
    public bool NeedsMarch7thAccounts => March7thAccount is not (null or March7thQueueArguments.Current);

    // Completion must follow the selected account without copying its UID into exported history.
    public string? March7thAccountKey => March7thAccountKeyFor(null);
    internal string? March7thAccountKeyFor(string? planTarget) => UsesMarch7thAdb(planTarget) ? null
        : March7thQueueArguments.IsUid(March7thAccount)
        ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(March7thAccount!)))[..16]
        : March7thAccount;

    public March7thAccountOption? SelectedMarch7thAccount
    {
        get => _selectedMarch7thAccount;
        set
        {
            if (value is null || IsRefreshingQueueOptions || value == _selectedMarch7thAccount) return;
            _savedAccount = value.Value;
            if (IsInQueue && !IsRunning) QueueStatus = null;
            SetProperty(ref _selectedMarch7thAccount, value);
            NotifyAccountValidation();
        }
    }

    public string? March7thAccountError => March7thErrorFor(March7thTaskId, null);

    internal string? March7thErrorFor(string? taskId, string? planTarget)
    {
        if (UsesMarch7thAdb(planTarget))
            return EmulatorKeysFor(planTarget).Count == 1 ? null : Loc.Get("March7th_OneDevice");
        if (!NeedsMarch7thAccounts) return null;
        if (!March7thQueueArguments.SupportsAccount(taskId!, March7thAccount!))
            return Loc.Get("Scripts_AccountTaskUnsupported");
        if (!_accountsQueried) return null;
        if (_accountStatus is null) return Loc.Get("Scripts_AccountLoadFailed");
        if (!_accountStatus.Enabled || !_accountStatus.Effective) return Loc.Get("Scripts_AccountSetup");
        if (March7thAccount == March7thQueueArguments.All)
            return _accountStatus.Accounts.Any(a => a.Rotate) ? null : Loc.Get("Scripts_AccountNoRotation");
        return _accountStatus.Accounts.Any(a => a.Uid == March7thAccount) ? null : Loc.Get("Scripts_AccountMissing");
    }

    public string March7thAccountTip => March7thAccountError ??
        (_accountsQueried && _accountStatus is null ? Loc.Get("Scripts_AccountLoadFailed") : Loc.Get("Scripts_AccountTip"));

    public Task RefreshMarch7thAccountsAsync()
    {
        // An explicit desktop plan can still need accounts while the card points to MuMu.
        if (!IsMarch7th || !IsInstalled) return Task.CompletedTask;
        if (_accountRefresh is { IsCompleted: false }) return _accountRefresh;
        return _accountRefresh = LoadAccountsAsync();
    }

    private async Task LoadAccountsAsync()
    {
        var directory = InstallDirectory;
        var status = await March7thTaskService.LoadAccountsAsync(directory);
        SetMarch7thAccounts(directory == InstallDirectory ? status : null);
    }

    public void SetMarch7thAccounts(March7thAccountStatus? status)
    {
        _accountStatus = status;
        _accountsQueried = true;
        IsRefreshingQueueOptions = true;
        try { RebuildMarch7thAccounts(); }
        finally { IsRefreshingQueueOptions = false; }
    }

    private void RebuildMarch7thAccounts()
    {
        // Never execute an installed CLI on startup. Restore the selection until the user opens the list.
        var options = new List<March7thAccountOption>
        {
            new(null, Loc.Get("Scripts_AccountAuto")),
            new(March7thQueueArguments.Current, Loc.Get("Scripts_AccountCurrent")),
            new(March7thQueueArguments.All, Loc.Get("Scripts_AccountAll"))
        };
        foreach (var account in _accountStatus?.Accounts ?? [])
        {
            var uid = MaskUid(account.Uid);
            options.Add(new(account.Uid, account.Name.Length == 0 ? uid : $"{account.Name} · {uid}"));
        }
        var selected = options.Find(o => o.Value == _savedAccount);
        if (selected is null)
        {
            selected = new(_savedAccount, MaskUid(_savedAccount!));
            options.Add(selected);
        }
        March7thAccountOptions = options;
        _selectedMarch7thAccount = selected;
        OnPropertyChanged(nameof(SelectedMarch7thAccount));
        NotifyAccountValidation();
    }

    private static string MaskUid(string value) => value.Length > 4 ? $"•••{value[^4..]}" : "•••";

    private void NotifyAccountValidation()
    {
        OnPropertyChanged(nameof(March7thAccountTip));
        OnPropertyChanged(nameof(HasValidTask));
        OnPropertyChanged(nameof(RunTasksTooltip));
    }
}

using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

public partial class MainViewModel
{
    private GitRepair? PendingRepair(ScriptItemViewModel item) => ScriptsVm.PendingRepair(item);

    private bool RepairBusy(GitRepair repair) => ScriptsVm.Scripts.Any(s =>
        s.UsesGit && (s.IsRunning || s.IsBusy) && GitCheckoutService.SourceId(s.Manifest.InstallDirectory) == repair.Source);

    private async Task RememberRepairAsync(ScriptItemViewModel item, GitRepair repair)
    {
        if (!item.UsesGit ||
            repair.Source != GitCheckoutService.SourceId(item.Manifest.InstallDirectory)) return;
        AppState.RememberGitRepair(repair);
        ScriptsVm.RefreshGitRepairs();
        try
        {
            // Cancellation of an installer does not cancel preserving the observed failure.
            await StateStore.SaveAsync(AppState);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logHub.LogWarning(item.Id, Loc.Get("Git_RepairNotSaved"), "Git");
        }
    }

    private async Task SaveInstalledStateAsync(ScriptItemViewModel item, GitRepair? repaired, string? checkoutId)
    {
        // A card owns its options, but the checked-out version is shared. Save that one
        // field in the same checkpoint as the installation, without re-saving peer settings.
        var version = item.InstalledVersion;
        bool PendingHint(ScriptItemViewModel peer) => repaired is not null && peer.HasGitRepair &&
            peer.StatusMessage == Loc.Get("Git_RepairPending");
        var peers = new List<(ScriptItemViewModel Card, InstalledScriptState State, string? Previous)>();
        if (checkoutId is not null && !string.IsNullOrWhiteSpace(version))
        {
            foreach (var card in ScriptsVm.Scripts)
            {
                if (card == item || !card.UsesGit ||
                    !AppState.Scripts.TryGetValue(card.Id, out var state) ||
                    state.SourceType != DownloadSourceType.GitCheckout || string.IsNullOrWhiteSpace(state.LocalDirectory) ||
                    (card.InstalledVersion == version && state.InstalledVersion == version && !PendingHint(card)) ||
                    GitCheckoutService.SourceId(card.InstallDirectory) != checkoutId ||
                    GitCheckoutService.SourceId(state.LocalDirectory) != checkoutId) continue;
                peers.Add((card, state, state.InstalledVersion));
            }
        }
        var cleared = repaired is not null && AppState.ForgetGitRepair(repaired);
        try
        {
            foreach (var (_, state, _) in peers) state.InstalledVersion = version;
            await ScriptsVm.SaveScriptStateAsync(item);
        }
        catch
        {
            foreach (var (_, state, previous) in peers)
                if (state.InstalledVersion == version) state.InstalledVersion = previous;
            if (cleared && repaired is not null && AppState.PendingGitRepairs?.ContainsKey(repaired.Source) != true)
                AppState.RememberGitRepair(repaired);
            throw;
        }
        foreach (var (card, state, _) in peers)
        {
            if (version is null || state.InstalledVersion != version || !ScriptsVm.Scripts.Contains(card) ||
                GitCheckoutService.SourceId(card.InstallDirectory) != checkoutId) continue;
            var before = card.InstalledVersion;
            var check = card.LatestRelease;
            if (before != version && check is not null && check.Version == before) card.LatestRelease = null;
            card.InstalledVersion = version;
            // Preserve run results and unrelated messages. Only replace a version hint
            // from a completed install or a check for this same revision.
            if (!card.IsRunning && !card.IsBusy &&
                ((cleared && PendingHint(card) && PendingRepair(card) is null) ||
                 card.StatusMessage == Loc.Format("Main_InstalledVersion", before) ||
                 card.StatusMessage == Loc.Format("Main_UpToDateVersion", before) ||
                 (check?.Version == version && card.StatusMessage == Loc.Format("Main_NewVersionDetail", check.TagName, check.AssetName))))
                card.StatusMessage = Loc.Format("Main_InstalledVersion", version);
        }
        if (repaired is null) return;
        // The add dialog finishes installation before the new card joins the list.
        item.HasGitRepair = PendingRepair(item) is not null;
        ScriptsVm.RefreshGitRepairs();
    }
}

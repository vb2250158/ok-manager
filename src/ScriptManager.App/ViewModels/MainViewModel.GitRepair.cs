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

    private async Task SaveRepairedAsync(ScriptItemViewModel item, GitRepair? repaired)
    {
        if (repaired is null)
        {
            await ScriptsVm.SaveScriptStateAsync(item);
            return;
        }
        var cleared = AppState.ForgetGitRepair(repaired);
        try { await ScriptsVm.SaveScriptStateAsync(item); }
        catch
        {
            if (cleared && AppState.PendingGitRepairs?.ContainsKey(repaired.Source) != true)
                AppState.RememberGitRepair(repaired);
            throw;
        }
        // The add dialog finishes installation before the new card joins the list.
        item.HasGitRepair = PendingRepair(item) is not null;
        ScriptsVm.RefreshGitRepairs();
    }
}

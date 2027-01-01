using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.ViewModels;

/// <summary>One queue, including any plan slots added while it runs. Other checkouts can still run.</summary>
public sealed class QueueGitFailures(Func<ScriptItemViewModel, bool>? hasPendingRepair = null)
{
    private readonly Dictionary<string, string> _errors = new(StringComparer.OrdinalIgnoreCase);

    public static string? CheckoutFor(ScriptItemViewModel item) =>
        item.UsesGit ? GitCheckoutService.DirectoryKey(item.Manifest.InstallDirectory) : null;

    public bool IsBlocked(string checkout) => _errors.ContainsKey(checkout);

    public void Block(string checkout, string error) => _errors[checkout] = error;

    // Capture the physical directory before starting the update, even if it later becomes inaccessible.
    public bool Record(ScriptItemViewModel item, InstallResult result) => Record(CheckoutFor(item), result);

    public bool Record(string? checkout, InstallResult result)
    {
        if (checkout is null || !result.SkipQueueRun) return false;
        Block(checkout, Loc.Format("Main_InstallFailedFmt", result.Error ?? ""));
        return true;
    }

    public string? ErrorFor(ScriptItemViewModel item, bool explicitRun = false)
    {
        if (!item.UsesGit) return null;
        var key = CheckoutFor(item);
        if (key is null) return Loc.Get("Git_CheckoutChanged");
        if (_errors.TryGetValue(key, out var error)) return error;
        return !explicitRun && hasPendingRepair?.Invoke(item) == true ? Loc.Get("Git_RepairPending") : null;
    }

    public QueueEnvironment EnvironmentsFor(ScriptItemViewModel item) =>
        ErrorFor(item) is null && item.CanStart && item.HasValidTask
            ? ParallelQueue.RequiredEnvironments(item.ResolveExecutionTargets())
            : QueueEnvironment.None;
}

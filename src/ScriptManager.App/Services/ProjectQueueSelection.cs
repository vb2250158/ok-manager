using ScriptManager.App.ViewModels;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.Services;

/// <summary>One manual, sequential flow. Never changes queue membership or a saved plan.</summary>
public sealed class ProjectQueueSelection
{
    private sealed record Selection(ScriptItemViewModel Card, string Task, string Directory, string? Account);
    private readonly Dictionary<string, Selection> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly IEnumerable<ScriptItemViewModel> _cards;
    private readonly AppPaths _paths;
    private readonly AppState _state;

    public static bool TracksQueueProgress(bool single, ProjectQueueSelection? selection) =>
        !single && selection is null;

    public PlanFlow Flow { get; }

    public ProjectQueueSelection(QueueRunOptions request, IEnumerable<ScriptItemViewModel> cards,
        AppState state, AppPaths paths)
    {
        _cards = cards;
        _paths = paths;
        _state = state;
        var ids = request.ProjectIds?.Split(',') ?? throw new ArgumentException(nameof(request));
        var lookup = cards.ToLookup(card => card.Id, StringComparer.OrdinalIgnoreCase);
        var steps = new List<IReadOnlyList<PlannedProject>>();
        foreach (var id in ids)
        {
            if (lookup[id].Count() != 1)
                throw new InvalidOperationException(Loc.Format("Main_ProjectListMissing", id));
            var card = lookup[id].Single();
            var task = card.RunTaskStateValue;
            _selected.Add(id, new(card, task, card.InstallDirectory, AccountFor(card)));
            steps.Add([new(card.Id, task)]); // Empty is a configured default workflow. Null would follow edits.
        }
        Flow = new(Loc.Format("Main_ProjectList", steps.Count), steps);
    }

    private string? AccountFor(ScriptItemViewModel card)
    {
        var saved = _state.Scripts.GetValueOrDefault(card.Id);
        if (!card.IsMainDesktopSelected || card.SelectedEmulatorInstanceKeys.Count != 0 ||
            !card.HasValidTask || (saved?.QueueTask ?? saved?.RunTask) != card.RunTaskStateValue)
            return null;
        return DailyClaimVerifier.ResolveDailyDesktopAccount(_paths, card.Id, card.RunTaskStateValue,
            card.March7thAccountKey);
    }

    // Guard both before updating and at dispatch, after any asynchronous checks or live edits.
    public void Validate(ScriptItemViewModel card)
    {
        if (!_selected.TryGetValue(card.Id, out var selected) || !ReferenceEquals(card, selected.Card) ||
            !_cards.Contains(card) ||
            selected.Account is null || card.RunTaskStateValue != selected.Task ||
            card.InstallDirectory != selected.Directory || AccountFor(card) != selected.Account)
            throw new InvalidOperationException(Loc.Format("Main_ProjectListInvalid", card.Name));
    }
}

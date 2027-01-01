using ScriptManager.App.ViewModels;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.App.Services;

/// <summary>One manual, sequential flow. Never changes queue membership or a saved plan.</summary>
public sealed class ProjectQueueSelection
{
    private sealed record Selection(ScriptItemViewModel Card, string Task, string Directory, string? Account,
        ProjectGameDay? Day);
    private readonly Dictionary<string, Selection> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _unavailable = new(StringComparer.OrdinalIgnoreCase);
    private readonly IEnumerable<ScriptItemViewModel> _cards;
    private readonly AppPaths _paths;
    private readonly AppState _state;

    public static bool TracksQueueProgress(bool single, ProjectQueueSelection? selection) =>
        !single && selection is null;

    public PlanFlow Flow { get; }
    public IEnumerable<ScriptItemViewModel> Cards => _selected.Values.Select(s => s.Card);

    // Called inside the dispatcher's per-project failure boundary, before reserving a checkout.
    public ScriptItemViewModel RequireCard(string id) =>
        _unavailable.TryGetValue(id, out var reason)
            ? throw new InvalidOperationException(reason)
            : _selected[id].Card;

    public ProjectQueueSelection(QueueRunOptions request, IEnumerable<ScriptItemViewModel> cards,
        AppState state, AppPaths paths, TimeProvider? clock = null)
    {
        _cards = cards;
        _paths = paths;
        _state = state;
        var ids = request.ProjectIds?.Split(',') ?? throw new ArgumentException(nameof(request));
        var lookup = cards.ToLookup(card => card.Id, StringComparer.OrdinalIgnoreCase);
        var steps = new List<IReadOnlyList<PlannedProject>>();
        foreach (var id in ids)
        {
            // A removed project invalidates the request. Missing manifests can leave an added
            // project without a card. Keep its step for reporting, never substitute a later card.
            if (!state.AddedProjectIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException(Loc.Format("Main_ProjectListMissing", id));
            if (lookup[id].Count() != 1)
            {
                var key = lookup.Contains(id) ? "Main_ProjectCardDuplicate" : "Main_ProjectCardMissing";
                _unavailable.Add(id, Loc.Format(key, id));
                steps.Add([new(id, null)]);
                continue;
            }
            var card = lookup[id].Single();
            var task = card.RunTaskStateValue;
            var day = request.GameDay is { } date
                ? new ProjectGameDay(date, ResetHour(id), clock ?? TimeProvider.System) : null;
            _selected.Add(id, new(card, task, card.InstallDirectory, AccountFor(card), day));
            steps.Add([new(card.Id, task)]); // Empty is a configured default workflow. Null would follow edits.
        }
        Flow = new(Loc.Format("Main_ProjectList", steps.Count), steps);
    }

    private int ResetHour(string id) => DailyClaimVerifier.ResolveResetHour(_paths, id, _state.DailyResetHour);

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
    public ProjectGameDay? Validate(ScriptItemViewModel card)
    {
        if (!_selected.TryGetValue(card.Id, out var selected) || !ReferenceEquals(card, selected.Card) ||
            !_state.AddedProjectIds.Contains(card.Id, StringComparer.OrdinalIgnoreCase) ||
            !_cards.Contains(card) || _cards.Count(s => s.Id.Equals(card.Id, StringComparison.OrdinalIgnoreCase)) != 1 ||
            selected.Account is null || card.RunTaskStateValue != selected.Task ||
            card.InstallDirectory != selected.Directory || AccountFor(card) != selected.Account)
            throw new InvalidOperationException(Loc.Format("Main_ProjectListInvalid", card.Name));
        selected.Day?.Check(ResetHour(card.Id));
        return selected.Day;
    }
}

using ScriptManager.App.ViewModels;
using ScriptManager.App.Views;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class ProjectCardDragDropTests : IDisposable
{
    private readonly AppPaths _paths = new(Directory.CreateTempSubdirectory("ok-manager-drag-tests-").FullName);

    public void Dispose() => Directory.Delete(_paths.BaseDirectory, recursive: true);

    private ScriptManifest CreateManifest(string id, string name)
    {
        var manifest = new ScriptManifest
        {
            Id = id,
            Name = name,
            Executable = $"{id}.exe",
            SupportsChildSession = true
        };
        Directory.CreateDirectory(_paths.ResolveInstallDirectory(manifest));
        File.WriteAllText(_paths.ResolveExecutablePath(manifest), "");
        return manifest;
    }

    private (ScriptsViewModel List, AppState State) CreateList(params (string Id, bool Queued)[] specs)
    {
        var state = new AppState();
        var manifests = new List<ScriptManifest>();
        foreach (var (id, queued) in specs)
        {
            manifests.Add(CreateManifest(id, id.ToUpperInvariant()));
            state.AddedProjectIds.Add(id);
            state.Scripts[id] = new InstalledScriptState
            {
                QueueTask = queued ? "" : null,
                RunTask = ""
            };
        }

        var list = new ScriptsViewModel(
            _paths,
            new ManifestService(_paths),
            new StateStoreService(_paths),
            state,
            new QueueViewModel(new PowerCountdownViewModel()));
        list.ApplyManifests(new(manifests, []));
        return (list, state);
    }

    private static (double[] Tops, double[] Heights) UniformLayout(int count, double cardHeight = 80)
    {
        var tops = new double[count];
        var heights = new double[count];
        for (var i = 0; i < count; i++)
        {
            tops[i] = i * cardHeight;
            heights[i] = cardHeight;
        }
        return (tops, heights);
    }

    private static async Task<bool> SimulateDragDropAsync(
        ScriptsViewModel list,
        ScriptItemViewModel item,
        double pressY,
        double dropX,
        double dropY,
        bool cancel = false,
        double cardHeight = 80,
        double listWidth = 800)
    {
        if (!list.CanStartDrag(item)) return false;

        var from = list.Scripts.IndexOf(item);
        var queuedCount = list.Scripts.Count(s => s.IsInQueue);
        var (tops, heights) = UniformLayout(list.Scripts.Count, cardHeight);
        var canCross = list.CanDragAcrossQueue(item);

        double? emptyQueueTop = canCross && queuedCount == 0 ? -64 : null;
        double? emptyQueueBottom = canCross && queuedCount == 0 ? -8 : null;
        double? emptyUnqueuedTop = canCross && queuedCount == list.Scripts.Count ? tops[^1] + heights[^1] + 4 : null;
        double? emptyUnqueuedBottom = emptyUnqueuedTop.HasValue ? emptyUnqueuedTop.Value + 56 : null;

        var planner = new ProjectCardDragPlanner(
            from: from,
            queuedCount: queuedCount,
            wasInQueue: item.IsInQueue,
            canCrossGroup: canCross,
            pressY: pressY,
            listWidth: listWidth,
            tops: tops,
            heights: heights,
            emptyQueueZoneTop: emptyQueueTop,
            emptyQueueZoneBottom: emptyQueueBottom,
            emptyUnqueuedZoneTop: emptyUnqueuedTop,
            emptyUnqueuedZoneBottom: emptyUnqueuedBottom);

        planner.Update(dropX, dropY);
        if (cancel)
        {
            planner.Cancel();
        }

        if (!planner.HasEffectiveChange) return false;
        return await list.CompleteProjectDragAsync(item, planner.TargetIndex, planner.TargetInQueue);
    }

    [Fact]
    public async Task DragUnqueuedCardIntoQueueInsertsAtIndicatedPositionAndPersists()
    {
        var (list, _) = CreateList(("q1", true), ("q2", true), ("u1", false), ("u2", false));
        var events = new List<string>();
        list.QueueItemSelectionChanged += item => events.Add($"{item.Id}:{item.IsInQueue}");

        // Drag u2 (index 3, top=240) up to between q1 (0..80) and q2 (80..160): target top ~ 90 (< middle of q2 = 120, >= middle of q1 = 40)
        var u2 = list.Scripts[3];
        var changed = await SimulateDragDropAsync(list, u2, pressY: 280, dropX: 200, dropY: 130);

        Assert.True(changed);
        Assert.True(u2.IsInQueue);
        Assert.True(u2.IsQueueEnabled);
        Assert.Equal(["q1", "u2", "q2", "u1"], list.Scripts.Select(s => s.Id));
        Assert.Equal(["q1", "u2", "q2"], list.QueuedScripts.Select(s => s.Id));
        Assert.Equal(3, list.Queue.QueuedCount);
        Assert.True(list.Queue.CanStartQueue);
        Assert.False(list.ShowEmptyQueueDropZone);
        Assert.Equal(["u2:True"], events);

        // Verify execution queue order matches displayed queued cards.
        var executionOrder = QueueExecutionOrder.SelectRemaining(
            list.Scripts, s => s.IsInQueue, _ => false, false);
        Assert.Equal(["q1", "u2", "q2"], executionOrder.Select(s => s.Id));

        // Verify persistence and reload.
        var saved = new StateStoreService(_paths).Load();
        Assert.Equal(["q1", "u2", "q2", "u1"], saved.AddedProjectIds);
        Assert.NotNull(saved.Scripts["u2"].QueueTask);
        Assert.Null(saved.Scripts["u1"].QueueTask);
    }

    [Fact]
    public async Task DragUnqueuedCardIntoQueueTopAndEndPositions()
    {
        var (list, _) = CreateList(("q1", true), ("q2", true), ("u1", false), ("u2", false));

        // Drag u1 (index 2, top=160) up slightly past boundary (top=160-30=130 < 160-20, >= middle of q2=120) -> end of queue (index 2)
        var u1 = list.Scripts[2];
        Assert.True(await SimulateDragDropAsync(list, u1, pressY: 200, dropX: 200, dropY: 170));
        Assert.True(u1.IsInQueue);
        Assert.Equal(["q1", "q2", "u1", "u2"], list.Scripts.Select(s => s.Id));
        Assert.Equal(["q1", "q2", "u1"], list.QueuedScripts.Select(s => s.Id));

        // Drag u2 (index 3, top=240) all the way to the top of the queue (top=0 < middle of q1=40) -> index 0
        var u2 = list.Scripts[3];
        Assert.True(await SimulateDragDropAsync(list, u2, pressY: 280, dropX: 200, dropY: 20));
        Assert.True(u2.IsInQueue);
        Assert.Equal(["u2", "q1", "q2", "u1"], list.Scripts.Select(s => s.Id));
        Assert.Equal(["u2", "q1", "q2", "u1"], list.QueuedScripts.Select(s => s.Id));
        Assert.Equal(4, list.Queue.QueuedCount);
    }

    [Fact]
    public async Task DragUnqueuedCardIntoEmptyQueueAddsAtTop()
    {
        var (list, _) = CreateList(("u1", false), ("u2", false));
        Assert.Equal(0, list.Queue.QueuedCount);
        Assert.False(list.Queue.CanStartQueue);
        Assert.True(list.ShowEmptyQueueDropZone);

        // Drag u2 (index 1, top=80) into the empty queue drop zone (pointerY = -30)
        var u2 = list.Scripts[1];
        var changed = await SimulateDragDropAsync(list, u2, pressY: 120, dropX: 200, dropY: -30);

        Assert.True(changed);
        Assert.True(u2.IsInQueue);
        Assert.Equal(["u2", "u1"], list.Scripts.Select(s => s.Id));
        Assert.Equal(["u2"], list.QueuedScripts.Select(s => s.Id));
        Assert.Equal(1, list.Queue.QueuedCount);
        Assert.True(list.Queue.CanStartQueue);
        Assert.False(list.ShowEmptyQueueDropZone);
        Assert.True(list.Scripts[0].ShowGroupHeader);
        Assert.True(list.Scripts[1].ShowGroupHeader);

        var saved = new StateStoreService(_paths).Load();
        Assert.Equal(["u2", "u1"], saved.AddedProjectIds);
        Assert.NotNull(saved.Scripts["u2"].QueueTask);
        Assert.Null(saved.Scripts["u1"].QueueTask);
    }

    [Fact]
    public async Task DragSingleUnqueuedCardIntoEmptyQueueAndBackOut()
    {
        var (list, _) = CreateList(("only", false));
        var only = Assert.Single(list.Scripts);
        Assert.True(list.CanStartDrag(only));
        Assert.True(list.ShowEmptyQueueDropZone);

        // Drag into empty queue
        Assert.True(await SimulateDragDropAsync(list, only, pressY: 40, dropX: 200, dropY: -24));
        Assert.True(only.IsInQueue);
        Assert.Equal(1, list.Queue.QueuedCount);
        Assert.False(list.ShowEmptyQueueDropZone);

        // Drag back out into empty unqueued drop zone (removing the last and only item)
        Assert.True(await SimulateDragDropAsync(list, only, pressY: 40, dropX: 200, dropY: 110));
        Assert.False(only.IsInQueue);
        Assert.Equal(0, list.Queue.QueuedCount);
        Assert.False(list.Queue.CanStartQueue);
        Assert.True(list.ShowEmptyQueueDropZone);
        Assert.Single(list.Scripts);

        var saved = new StateStoreService(_paths).Load();
        Assert.Equal(["only"], saved.AddedProjectIds);
        Assert.Null(saved.Scripts["only"].QueueTask);
    }

    [Fact]
    public async Task DragQueuedCardBackToUnqueuedAreaRemovesFromQueueAtIndicatedPosition()
    {
        var (list, _) = CreateList(("q1", true), ("q2", true), ("u1", false), ("u2", false));
        var events = new List<string>();
        list.QueueItemSelectionChanged += item => events.Add($"{item.Id}:{item.IsInQueue}");

        // Drag q1 (index 0, top=0) down past u1 (160..240, middle=200) but before u2 (240..320, middle=280)
        // delta = +200 -> top=200, bottom=280 -> crosses u1 middle (200), not u2 middle (280) -> index 2
        var q1 = list.Scripts[0];
        var changed = await SimulateDragDropAsync(list, q1, pressY: 40, dropX: 200, dropY: 220);

        Assert.True(changed);
        Assert.False(q1.IsInQueue);
        Assert.False(q1.IsQueueEnabled);
        Assert.Equal(["q2", "u1", "q1", "u2"], list.Scripts.Select(s => s.Id));
        Assert.Equal(["q2"], list.QueuedScripts.Select(s => s.Id));
        Assert.Equal(1, list.Queue.QueuedCount);
        Assert.Equal(["q1:False"], events);

        var saved = new StateStoreService(_paths).Load();
        Assert.Equal(["q2", "u1", "q1", "u2"], saved.AddedProjectIds);
        Assert.Null(saved.Scripts["q1"].QueueTask);
        Assert.NotNull(saved.Scripts["q2"].QueueTask);
    }

    [Fact]
    public async Task RemovingLastQueuedItemWhenUnqueuedItemsExistEmptiesQueue()
    {
        var (list, _) = CreateList(("q1", true), ("u1", false), ("u2", false));
        var q1 = list.Scripts[0];

        // Drag q1 (0..80) just past boundary (top=80) into top of unqueued area: delta=+30 -> bottom=110 (> 80+20, <= middle(u1)=120)
        var changed = await SimulateDragDropAsync(list, q1, pressY: 40, dropX: 200, dropY: 70);

        Assert.True(changed);
        Assert.False(q1.IsInQueue);
        Assert.Equal(["q1", "u1", "u2"], list.Scripts.Select(s => s.Id));
        Assert.Empty(list.QueuedScripts);
        Assert.Equal(0, list.Queue.QueuedCount);
        Assert.False(list.Queue.CanStartQueue);
        Assert.True(list.ShowEmptyQueueDropZone);
        Assert.True(list.Scripts[0].ShowGroupHeader);
        Assert.False(list.Scripts[1].ShowGroupHeader);
    }

    [Fact]
    public async Task WithinQueueAndWithinUnqueuedReorderingPreserved()
    {
        var (list, _) = CreateList(("q1", true), ("q2", true), ("q3", true), ("u1", false), ("u2", false));

        // Reorder within queue: drag q1 (index 0) down past q2 (middle=120) -> index 1
        var q1 = list.Scripts[0];
        Assert.True(await SimulateDragDropAsync(list, q1, pressY: 40, dropX: 200, dropY: 110));
        Assert.True(q1.IsInQueue);
        Assert.Equal(["q2", "q1", "q3", "u1", "u2"], list.Scripts.Select(s => s.Id));
        Assert.Equal(["q2", "q1", "q3"], list.QueuedScripts.Select(s => s.Id));

        // Reorder within unqueued: drag u2 (index 4, top=320) up past u1 (240..320, middle=280) without crossing boundary (240)
        var u2 = list.Scripts[4];
        Assert.True(await SimulateDragDropAsync(list, u2, pressY: 360, dropX: 200, dropY: 290));
        Assert.False(u2.IsInQueue);
        Assert.Equal(["q2", "q1", "q3", "u2", "u1"], list.Scripts.Select(s => s.Id));
        Assert.Equal(["q2", "q1", "q3"], list.QueuedScripts.Select(s => s.Id));
    }

    [Fact]
    public async Task CancelledDragAndInvalidDropsLeaveMembershipAndOrderUnchanged()
    {
        var (list, _) = CreateList(("q1", true), ("u1", false), ("u2", false));
        var events = 0;
        list.QueueItemSelectionChanged += _ => events++;

        // Cancelled drag (e.g. Escape / right-click / pointer capture lost)
        var u2 = list.Scripts[2];
        Assert.False(await SimulateDragDropAsync(list, u2, pressY: 200, dropX: 200, dropY: 20, cancel: true));
        Assert.False(u2.IsInQueue);
        Assert.Equal(["q1", "u1", "u2"], list.Scripts.Select(s => s.Id));
        Assert.Equal(1, list.Queue.QueuedCount);
        Assert.Equal(0, events);

        // Invalid horizontal drop (far outside list bounds)
        Assert.False(await SimulateDragDropAsync(list, u2, pressY: 200, dropX: -200, dropY: 20));
        Assert.False(u2.IsInQueue);
        Assert.Equal(["q1", "u1", "u2"], list.Scripts.Select(s => s.Id));
        Assert.Equal(1, list.Queue.QueuedCount);
        Assert.Equal(0, events);

        // Invalid out-of-range target index directly to ViewModel
        Assert.False(await list.CompleteProjectDragAsync(u2, targetIndex: 2, targetInQueue: true));
        Assert.False(await list.CompleteProjectDragAsync(list.Scripts[0], targetIndex: -1, targetInQueue: false));
        Assert.Equal(["q1", "u1", "u2"], list.Scripts.Select(s => s.Id));
        Assert.Equal(["q1"], list.QueuedScripts.Select(s => s.Id));
        Assert.Equal(0, events);
    }

    [Fact]
    public async Task IneligibleCardCannotChangeQueueMembershipViaDragDrop()
    {
        var (list, _) = CreateList(("q1", true), ("q2", true), ("u1", false));
        var q1 = list.Scripts[0];
        q1.RunState = ScriptRunState.Running;
        Assert.False(q1.CanEditRunSettings);
        Assert.False(list.CanDragAcrossQueue(q1));

        // Dragging a running queued card down into unqueued area clamps to queue and does not remove it
        await SimulateDragDropAsync(list, q1, pressY: 40, dropX: 200, dropY: 220);
        Assert.True(q1.IsInQueue);
        Assert.Equal(2, list.Queue.QueuedCount);

        // Direct cross-group call is also rejected
        Assert.False(await list.CompleteProjectDragAsync(q1, targetIndex: 1, targetInQueue: false));
        Assert.True(q1.IsInQueue);

        // Busy unqueued card cannot be dragged into queue
        var u1 = list.Scripts[2];
        u1.RunState = ScriptRunState.Installing;
        Assert.False(u1.CanEditRunSettings);
        Assert.False(list.CanStartDrag(u1)); // only 1 unqueued card and cannot cross
        Assert.False(await list.CompleteProjectDragAsync(u1, targetIndex: 0, targetInQueue: true));
        Assert.False(u1.IsInQueue);
    }

    [Fact]
    public async Task RepeatedBidirectionalDragsProduceNoDuplicates()
    {
        var (list, _) = CreateList(("a", true), ("b", false), ("c", false));
        var b = list.Scripts[1];
        var a = list.Scripts[0];

        // b -> queue top -> unqueued end -> queue end
        Assert.True(await SimulateDragDropAsync(list, b, pressY: 120, dropX: 200, dropY: 10));
        Assert.True(await SimulateDragDropAsync(list, b, pressY: 40, dropX: 200, dropY: 230));
        Assert.True(await SimulateDragDropAsync(list, b, pressY: 200, dropX: 200, dropY: 100));
        // a -> unqueued
        Assert.True(await SimulateDragDropAsync(list, a, pressY: 40, dropX: 200, dropY: 230));

        var ids = list.Scripts.Select(s => s.Id).ToList();
        Assert.Equal(3, ids.Count);
        Assert.Equal(3, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var saved = new StateStoreService(_paths).Load();
        Assert.Equal(ids, saved.AddedProjectIds);
        Assert.Equal(list.QueuedScripts.Select(s => s.Id),
            saved.AddedProjectIds.Where(id => saved.Scripts[id].QueueTask is not null));
    }
}

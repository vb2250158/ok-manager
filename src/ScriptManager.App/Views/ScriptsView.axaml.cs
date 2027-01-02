using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ScriptManager.App.ViewModels;
using ScriptManager.Core.Localization;

namespace ScriptManager.App.Views;

public partial class ScriptsView : UserControl
{
    /// <summary>Pointer travel before a press on a card becomes a drag, so clicks still work.</summary>
    private const double DragThreshold = 6;

    /// <summary>Distance from the list's visible top/bottom edge that scrolls while dragging.</summary>
    private const double AutoScrollEdge = 40;

    /// <summary>How long other cards take to slide aside, and the dropped card to settle.</summary>
    private static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(180);

    /// <summary>Opacity of the cards in the other group when cross-group dragging is disabled.</summary>
    private const double OtherGroupOpacity = 0.45;

    private ScriptItemViewModel? _pressedItem;
    private Point _pressPoint;
    private bool _dragging;
    private bool _settling;
    private DragSession? _session;
    private TopLevel? _dragKeyTopLevel;
    private IPointer? _capturedPointer;

    /// <summary>
    /// Card layout captured when a drag starts. The list itself is not changed while dragging: the dragged
    /// card follows the pointer and the others slide aside with transforms; membership and order change on drop.
    /// </summary>
    private sealed class DragSession
    {
        public required ProjectCardDragPlanner Planner { get; init; }
        public required Control[] Containers { get; init; }
    }

    public ScriptsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ScriptsViewModel vm)
            {
                vm.PickFolderHandler = PickFolderAsync;
                vm.PickFileHandler = PickFileAsync;
                vm.ConfirmHandler = ConfirmAsync;
                vm.ChooseRemovalHandler = (title, message) =>
                    TopLevel.GetTopLevel(this) is Window owner
                        ? ConfirmWindow.ShowRemovalAsync(owner, title, message)
                        : Task.FromResult(RemovalChoice.Cancel);
                vm.AlertHandler = AlertAsync;
            }
        };

        // Reflow the same controls when the project pane is narrow, keeping selections and focus intact.
        ProjectList.SizeChanged += (_, e) =>
        {
            // The default 1160 DIP window leaves about 865 DIP for this list after the sidebar.
            ProjectList.Classes.Set("compact", e.NewSize.Width < 776);
            ProjectList.Classes.Set("wide", e.NewSize.Width >= 930);
        };

        // Buttons and combo boxes handle their own presses, so only presses on the card itself start a drag.
        ProjectList.AddHandler(PointerPressedEvent, OnCardPressed, RoutingStrategies.Bubble);
        ProjectList.AddHandler(PointerMovedEvent, OnCardMoved, RoutingStrategies.Bubble);
        ProjectList.AddHandler(PointerReleasedEvent, OnCardReleased, RoutingStrategies.Bubble);
        ProjectList.AddHandler(PointerCaptureLostEvent, (_, _) => CancelDrag(), RoutingStrategies.Bubble);
    }

    private ScriptsViewModel? Vm => DataContext as ScriptsViewModel;

    private async void OnTaskPickerOpened(object? sender, EventArgs e)
    {
        if (sender is ComboBox { DataContext: ScriptItemViewModel item })
            await item.RefreshMarch7thTasksAsync();
    }

    private async void OnAccountPickerOpened(object? sender, EventArgs e)
    {
        if (sender is ComboBox { DataContext: ScriptItemViewModel item })
            await item.RefreshMarch7thAccountsAsync();
    }

    private void OnMembershipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleSwitch { DataContext: ScriptItemViewModel item }) return;

        // Regrouping can replace the item container. Follow the same project after layout.
        Dispatcher.UIThread.Post(() =>
        {
            var index = Vm?.Scripts.IndexOf(item) ?? -1;
            if (index < 0) return;
            var toggle = ProjectList.ContainerFromIndex(index)?.GetVisualDescendants().OfType<ToggleSwitch>().FirstOrDefault();
            toggle?.Focus();
            toggle?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    // ---- drag to reorder or move between queue and unqueued ----

    private void OnCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_dragging && e.GetCurrentPoint(ProjectList).Properties.IsRightButtonPressed)
        {
            CancelDrag();
            e.Handled = true;
            return;
        }

        if (_settling || !e.GetCurrentPoint(ProjectList).Properties.IsLeftButtonPressed) return;
        if (e.Source is not Visual source || IsInsideInteractiveControl(source)) return;

        _pressedItem = source.GetSelfAndVisualAncestors()
            .OfType<Control>()
            .Select(c => c.DataContext)
            .OfType<ScriptItemViewModel>()
            .FirstOrDefault();
        _pressPoint = e.GetPosition(ProjectList);
    }

    private static bool IsInsideInteractiveControl(Visual source)
        => source.GetSelfAndVisualAncestors().Any(v => v is Button or ComboBox or ToggleButton or TextBox or ScrollBar);

    private void OnCardMoved(object? sender, PointerEventArgs e)
    {
        var item = _pressedItem;
        var vm = Vm;
        if (item is null || vm is null) return;

        var point = e.GetCurrentPoint(ProjectList);
        if (_dragging && point.Properties.IsRightButtonPressed)
        {
            CancelDrag();
            e.Handled = true;
            return;
        }

        var position = point.Position;
        if (!_dragging)
        {
            var delta = position - _pressPoint;
            if (Math.Abs(delta.X) < DragThreshold && Math.Abs(delta.Y) < DragThreshold) return;
            if (BeginDrag(vm, item) is not { } session)
            {
                _pressedItem = null;
                return;
            }

            _session = session;
            _dragging = true;
            item.IsDragging = true;
            Cursor = new Cursor(StandardCursorType.SizeAll);
            _capturedPointer = e.Pointer;
            e.Pointer.Capture(ProjectList);
            AttachEscapeHandler();
        }

        UpdateDrag(position);
        AutoScroll(e);
        e.Handled = true;
    }

    private DragSession? BeginDrag(ScriptsViewModel vm, ScriptItemViewModel item)
    {
        var from = vm.Scripts.IndexOf(item);
        var count = vm.Scripts.Count;
        if (from < 0 || !vm.CanStartDrag(item)) return null;

        var queuedCount = vm.Scripts.Count(s => s.IsInQueue);
        var wasInQueue = item.IsInQueue;
        var canCrossGroup = vm.CanDragAcrossQueue(item);
        var (first, last) = vm.GetDragRange(item);

        var containers = new Control[count];
        var tops = new double[count];
        var heights = new double[count];
        for (var i = 0; i < count; i++)
        {
            if (ProjectList.ContainerFromIndex(i) is not { } container ||
                container.TranslatePoint(new Point(0, 0), ProjectList) is not { } topLeft)
                return null;

            containers[i] = container;
            tops[i] = topLeft.Y;
            heights[i] = container.Bounds.Height;

            // Start from an explicit zero offset so the first slide has something to animate from.
            // Other cards slide with an eased transition; the dragged card follows the pointer directly.
            SetOffset(container, 0);
            if (i != from) container.Transitions = SlideTransitions();
            // Only dim the other group when cross-group dragging is disallowed (e.g. running/busy card).
            if (!canCrossGroup && (i < first || i > last)) container.Opacity = OtherGroupOpacity;
        }

        double? emptyQueueTop = null;
        double? emptyQueueBottom = null;
        if (canCrossGroup && queuedCount == 0 && EmptyQueueDropZone.IsVisible)
        {
            var zoneHeight = Math.Max(56, EmptyQueueDropZone.Bounds.Height);
            if (EmptyQueueDropZone.TranslatePoint(new Point(0, 0), ProjectList) is { } zoneTopLeft)
            {
                emptyQueueTop = zoneTopLeft.Y;
                emptyQueueBottom = zoneTopLeft.Y + zoneHeight;
            }
            else
            {
                emptyQueueTop = -(zoneHeight + 8);
                emptyQueueBottom = -8;
            }
        }

        double? emptyUnqueuedTop = null;
        double? emptyUnqueuedBottom = null;
        if (canCrossGroup && queuedCount == count)
        {
            EmptyUnqueuedDropZone.IsVisible = true;
            var zoneHeight = Math.Max(56, EmptyUnqueuedDropZone.Bounds.Height);
            emptyUnqueuedTop = tops[count - 1] + heights[count - 1] + 4;
            emptyUnqueuedBottom = emptyUnqueuedTop.Value + zoneHeight;
        }

        containers[from].ZIndex = 1;
        var planner = new ProjectCardDragPlanner(
            from: from,
            queuedCount: queuedCount,
            wasInQueue: wasInQueue,
            canCrossGroup: canCrossGroup,
            pressY: _pressPoint.Y,
            listWidth: ProjectList.Bounds.Width,
            tops: tops,
            heights: heights,
            emptyQueueZoneTop: emptyQueueTop,
            emptyQueueZoneBottom: emptyQueueBottom,
            emptyUnqueuedZoneTop: emptyUnqueuedTop,
            emptyUnqueuedZoneBottom: emptyUnqueuedBottom);

        return new DragSession
        {
            Planner = planner,
            Containers = containers
        };
    }

    /// <summary>Moves the dragged card with the pointer and slides the cards it has passed out of the way.</summary>
    private void UpdateDrag(Point pointer)
    {
        if (_session is not { } s) return;

        var planner = s.Planner;
        planner.Update(pointer.X, pointer.Y);
        SetOffset(s.Containers[planner.From], planner.DragOffset);

        for (var i = 0; i < s.Containers.Length; i++)
        {
            if (i == planner.From) continue;
            SetOffset(s.Containers[i], planner.GetOtherCardOffset(i));
        }

        EmptyQueueDropZone.Classes.Set("active", planner.IsOverEmptyQueueZone);
        EmptyUnqueuedDropZone.Classes.Set("active", planner.IsOverEmptyUnqueuedZone);
    }

    /// <summary>
    /// Offsets a card vertically. Uses the container's own RenderTransform so a transition on the container
    /// (which is in the visual tree and gets the animation clock) can animate it.
    /// </summary>
    private static void SetOffset(Control container, double y)
    {
        var builder = TransformOperations.CreateBuilder(1);
        builder.AppendTranslate(0, y);
        container.RenderTransform = builder.Build();
    }

    private static Transitions SlideTransitions() => new()
    {
        new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = SlideDuration, Easing = new CubicEaseOut() }
    };

    private void AutoScroll(PointerEventArgs e)
    {
        if (ProjectList.FindAncestorOfType<ScrollViewer>() is not { } scroller) return;
        var y = e.GetPosition(scroller).Y;
        var step = y < AutoScrollEdge ? -20 : y > scroller.Bounds.Height - AutoScrollEdge ? 20 : 0;
        if (step == 0) return;

        var max = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
        scroller.Offset = scroller.Offset.WithY(Math.Clamp(scroller.Offset.Y + step, 0, max));
    }

    private void OnCardReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left)
        {
            if (_dragging) CancelDrag();
            return;
        }

        var wasDragging = _dragging;
        FinishDrag(commit: true);
        if (wasDragging)
        {
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    private void OnDragKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _dragging)
        {
            CancelDrag();
            e.Handled = true;
        }
    }

    private void AttachEscapeHandler()
    {
        DetachEscapeHandler();
        _dragKeyTopLevel = TopLevel.GetTopLevel(this);
        _dragKeyTopLevel?.AddHandler(KeyDownEvent, OnDragKeyDown, RoutingStrategies.Tunnel);
    }

    private void DetachEscapeHandler()
    {
        if (_dragKeyTopLevel is null) return;
        _dragKeyTopLevel.RemoveHandler(KeyDownEvent, OnDragKeyDown);
        _dragKeyTopLevel = null;
    }

    private void ResetDropZoneVisuals()
    {
        EmptyQueueDropZone.Classes.Set("active", false);
        EmptyUnqueuedDropZone.Classes.Set("active", false);
        EmptyUnqueuedDropZone.IsVisible = false;
    }

    private void CancelDrag()
    {
        var pointer = _capturedPointer;
        FinishDrag(commit: false);
        pointer?.Capture(null);
    }

    /// <summary>
    /// Ends a drag: the card glides into its slot (or back to its start on cancel/invalid drop),
    /// then membership/order is committed and transforms are cleared in the same frame so nothing jumps.
    /// </summary>
    private void FinishDrag(bool commit)
    {
        var item = _pressedItem;
        var session = _session;
        var wasDragging = _dragging;
        _pressedItem = null;
        _session = null;
        _dragging = false;
        _capturedPointer = null;
        DetachEscapeHandler();
        if (!wasDragging || item is null || session is null) return;

        Cursor = null;
        _settling = true;

        var planner = session.Planner;
        if (!commit)
        {
            planner.Cancel();
            for (var i = 0; i < session.Containers.Length; i++)
            {
                if (i != planner.From) SetOffset(session.Containers[i], 0);
            }
        }

        var shouldApply = commit && planner.HasEffectiveChange;
        var targetIndex = planner.TargetIndex;
        var targetInQueue = planner.TargetInQueue;
        var slotOffset = shouldApply ? planner.GetSettleOffset() : 0;

        var dragged = session.Containers[planner.From];
        dragged.Transitions = SlideTransitions();
        SetOffset(dragged, slotOffset);

        DispatcherTimer.RunOnce(() =>
        {
            foreach (var container in session.Containers)
            {
                container.Transitions = null;
                container.RenderTransform = null;
                container.ZIndex = 0;
                container.ClearValue(OpacityProperty);
            }
            ResetDropZoneVisuals();
            item.IsDragging = false;
            _settling = false;

            if (shouldApply && Vm is { } vm)
            {
                _ = vm.CompleteProjectDragAsync(item, targetIndex, targetInQueue);
            }
        }, SlideDuration + TimeSpan.FromMilliseconds(20));
    }

    // ---- dialogs ----

    private async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return false;
        return await new ConfirmWindow(title, message, confirmText).ShowDialog<bool>(owner);
    }

    private async Task AlertAsync(string title, string message)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        await new ConfirmWindow(title, message, Loc.Get("Common_Ok"), showCancel: false).ShowDialog<bool>(owner);
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickFileAsync(string title, IReadOnlyList<string> patterns)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(string.Join(" ", patterns)) { Patterns = patterns.ToList() }
            }
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}

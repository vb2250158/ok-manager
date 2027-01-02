namespace ScriptManager.App.Views;

/// <summary>
/// Pure geometry and target-slot planner for dragging project cards within or across the
/// queued / unqueued boundary. Used by <see cref="ScriptsView"/> and covered by automated tests.
/// </summary>
public sealed class ProjectCardDragPlanner
{
    /// <summary>Vertical margin (DIP) a dragged card must cross past the group boundary to switch groups.</summary>
    public const double GroupCrossMargin = 20;

    /// <summary>Horizontal distance (DIP) outside the list bounds beyond which a drop is treated as invalid.</summary>
    public const double InvalidHorizontalMargin = 120;

    public ProjectCardDragPlanner(
        int from,
        int queuedCount,
        bool wasInQueue,
        bool canCrossGroup,
        double pressY,
        double listWidth,
        double[] tops,
        double[] heights,
        double? emptyQueueZoneTop = null,
        double? emptyQueueZoneBottom = null,
        double? emptyUnqueuedZoneTop = null,
        double? emptyUnqueuedZoneBottom = null)
    {
        From = from;
        QueuedCount = queuedCount;
        WasInQueue = wasInQueue;
        CanCrossGroup = canCrossGroup;
        PressY = pressY;
        ListWidth = listWidth;
        Tops = tops;
        Heights = heights;
        EmptyQueueZoneTop = emptyQueueZoneTop;
        EmptyQueueZoneBottom = emptyQueueZoneBottom;
        EmptyUnqueuedZoneTop = emptyUnqueuedZoneTop;
        EmptyUnqueuedZoneBottom = emptyUnqueuedZoneBottom;

        TargetIndex = from;
        TargetInQueue = wasInQueue;
    }

    public int From { get; }
    public int QueuedCount { get; }
    public bool WasInQueue { get; }
    public bool CanCrossGroup { get; }
    public double PressY { get; }
    public double ListWidth { get; }
    public double[] Tops { get; }
    public double[] Heights { get; }
    public double? EmptyQueueZoneTop { get; }
    public double? EmptyQueueZoneBottom { get; }
    public double? EmptyUnqueuedZoneTop { get; }
    public double? EmptyUnqueuedZoneBottom { get; }

    public int Count => Tops.Length;
    public int TargetIndex { get; private set; }
    public bool TargetInQueue { get; private set; }
    public bool IsValidDrop { get; private set; } = true;
    public double DragOffset { get; private set; }

    public bool IsOverEmptyQueueZone => IsValidDrop && QueuedCount == 0 && TargetInQueue;
    public bool IsOverEmptyUnqueuedZone => IsValidDrop && QueuedCount == Count && !TargetInQueue;
    public bool IsCrossingGroup => IsValidDrop && TargetInQueue != WasInQueue;
    public bool HasEffectiveChange => IsValidDrop && (TargetIndex != From || TargetInQueue != WasInQueue);

    public void Update(double pointerX, double pointerY)
    {
        var (first, last) = WasInQueue ? (0, QueuedCount - 1) : (QueuedCount, Count - 1);
        double minY, maxBottom;
        if (!CanCrossGroup)
        {
            minY = Tops[first];
            maxBottom = Tops[last] + Heights[last];
        }
        else
        {
            minY = QueuedCount == 0 && EmptyQueueZoneTop.HasValue
                ? EmptyQueueZoneTop.Value
                : Tops[0];
            maxBottom = QueuedCount == Count && EmptyUnqueuedZoneBottom.HasValue
                ? EmptyUnqueuedZoneBottom.Value
                : Tops[Count - 1] + Heights[Count - 1];
        }

        var minOffset = minY - Tops[From];
        var maxOffset = Math.Max(minOffset, maxBottom - Tops[From] - Heights[From]);
        DragOffset = Math.Clamp(pointerY - PressY, minOffset, maxOffset);

        var horizontalValid = ListWidth <= 0
            || (pointerX >= -InvalidHorizontalMargin && pointerX <= ListWidth + InvalidHorizontalMargin);
        if (!horizontalValid)
        {
            IsValidDrop = false;
            TargetIndex = From;
            TargetInQueue = WasInQueue;
            return;
        }

        IsValidDrop = true;
        var top = Tops[From] + DragOffset;
        var bottom = top + Heights[From];

        if (!CanCrossGroup)
        {
            TargetInQueue = WasInQueue;
            TargetIndex = ComputeWithinRangeTarget(first, last, top, bottom);
            return;
        }

        if (QueuedCount == 0)
        {
            var zoneBottom = EmptyQueueZoneBottom ?? Tops[0];
            if (pointerY < zoneBottom || top < zoneBottom - GroupCrossMargin)
            {
                TargetInQueue = true;
                TargetIndex = 0;
            }
            else
            {
                TargetInQueue = false;
                TargetIndex = ComputeWithinRangeTarget(0, Count - 1, top, bottom);
            }
            return;
        }

        if (QueuedCount == Count)
        {
            var zoneTop = EmptyUnqueuedZoneTop ?? (Tops[Count - 1] + Heights[Count - 1]);
            if (pointerY > zoneTop || bottom > zoneTop + GroupCrossMargin)
            {
                TargetInQueue = false;
                TargetIndex = Count - 1;
            }
            else
            {
                TargetInQueue = true;
                TargetIndex = ComputeWithinRangeTarget(0, Count - 1, top, bottom);
            }
            return;
        }

        var boundaryY = Tops[QueuedCount];
        if (WasInQueue)
        {
            if (bottom > boundaryY + GroupCrossMargin)
            {
                TargetInQueue = false;
                var target = QueuedCount - 1;
                for (var i = QueuedCount; i < Count; i++)
                {
                    var otherMiddle = Tops[i] + Heights[i] / 2;
                    if (bottom > otherMiddle) target = i;
                }
                TargetIndex = target;
            }
            else
            {
                TargetInQueue = true;
                TargetIndex = ComputeWithinRangeTarget(0, QueuedCount - 1, top, bottom);
            }
        }
        else
        {
            if (top < boundaryY - GroupCrossMargin)
            {
                TargetInQueue = true;
                var target = QueuedCount;
                for (var i = 0; i < QueuedCount; i++)
                {
                    var otherMiddle = Tops[i] + Heights[i] / 2;
                    if (top < otherMiddle)
                    {
                        target = i;
                        break;
                    }
                }
                TargetIndex = target;
            }
            else
            {
                TargetInQueue = false;
                TargetIndex = ComputeWithinRangeTarget(QueuedCount, Count - 1, top, bottom);
            }
        }
    }

    public void Cancel()
    {
        IsValidDrop = false;
        TargetIndex = From;
        TargetInQueue = WasInQueue;
        DragOffset = 0;
    }

    public double GetOtherCardOffset(int index)
    {
        if (!IsValidDrop || index == From) return 0;
        return TargetIndex < From && index >= TargetIndex && index < From ? Heights[From]
            : TargetIndex > From && index > From && index <= TargetIndex ? -Heights[From]
            : 0;
    }

    public double GetSettleOffset()
    {
        if (!HasEffectiveChange) return 0;
        if (IsOverEmptyQueueZone && EmptyQueueZoneTop.HasValue)
            return EmptyQueueZoneTop.Value - Tops[From];
        if (IsOverEmptyUnqueuedZone && EmptyUnqueuedZoneTop.HasValue)
            return EmptyUnqueuedZoneTop.Value - Tops[From];

        return TargetIndex > From
            ? Enumerable.Range(From + 1, TargetIndex - From).Sum(i => Heights[i])
            : -Enumerable.Range(TargetIndex, From - TargetIndex).Sum(i => Heights[i]);
    }

    private int ComputeWithinRangeTarget(int rangeFirst, int rangeLast, double top, double bottom)
    {
        var target = From;
        for (var i = rangeFirst; i <= rangeLast; i++)
        {
            if (i == From) continue;
            var otherMiddle = Tops[i] + Heights[i] / 2;
            if (i < From && top < otherMiddle && target == From) target = i;
            if (i > From && bottom > otherMiddle) target = i;
        }
        return target;
    }
}

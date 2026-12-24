using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>One invocation of a project, including all its selected targets.</summary>
public sealed class QueueAttempt(DateTimeOffset startedAt, int targetCount)
{
    private readonly Guid _id = Guid.NewGuid();

    public RunHistoryItem Record(ExecutionTarget target, RunHistoryItem item)
    {
        item.AttemptId = _id;
        item.AttemptStartedAt = startedAt;
        item.ExpectedTargetCount = targetCount;
        item.TargetKey = KeyFor(target);
        return item;
    }

    public static string KeyFor(ExecutionTarget target) =>
        target.Kind == ExecutionTargetKind.Emulator
            ? $"emulator:{target.EmulatorInstance!.InstanceKey}"
            : $"desktop:{target.SessionMode}";

    // Group only within a queue entry. Without an ID we cannot infer retry boundaries,
    // so keep the legacy rule that every recorded target of that project must succeed.
    public static IEnumerable<RunHistoryItem> Results(IEnumerable<RunHistoryItem> items)
    {
        foreach (var project in items.GroupBy(i => i.ScriptId, StringComparer.OrdinalIgnoreCase))
        foreach (var attempt in project.GroupBy(i => i.AttemptId))
        {
            var first = attempt.First();
            var last = attempt.MaxBy(i => i.EndedAt)!;
            var failure = attempt.FirstOrDefault(i => i.Status == RunHistoryItemStatus.Failed);
            var status = failure is not null
                ? RunHistoryItemStatus.Failed
                : attempt.All(i => i.Status == RunHistoryItemStatus.Succeeded) && IsComplete(attempt, first)
                    ? RunHistoryItemStatus.Succeeded
                    : RunHistoryItemStatus.Cancelled;

            yield return new RunHistoryItem
            {
                ScriptId = first.ScriptId,
                TaskName = last.TaskName,
                March7thAccountKey = last.March7thAccountKey,
                // A launcher update can straddle a reset. Only attribute a multi-target success to
                // the new day if every target has a receipt starting on or after that reset.
                StartedAt = attempt.All(item => item.AssistantStartedAt is { } started &&
                                                 started >= item.StartedAt && started <= item.EndedAt)
                    ? attempt.Min(item => item.AssistantStartedAt!.Value)
                    : first.AttemptStartedAt ?? first.StartedAt,
                EndedAt = last.EndedAt,
                IssueCount = attempt.Sum(i => i.IssueCount),
                ExitCode = (failure ?? last).ExitCode,
                ErrorMessage = (failure ?? last).ErrorMessage,
                Status = status
            };
        }
    }

    private static bool IsComplete(IEnumerable<RunHistoryItem> items, RunHistoryItem first)
    {
        if (first.AttemptId is null)
            return items.All(i => i.AttemptStartedAt is null && i.ExpectedTargetCount is null && i.TargetKey is null);

        if (first.AttemptId == Guid.Empty || first.AttemptStartedAt is null || first.AttemptStartedAt.Value == default ||
            first.ExpectedTargetCount is not > 0) return false;

        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (item.AttemptStartedAt != first.AttemptStartedAt ||
                item.ExpectedTargetCount != first.ExpectedTargetCount ||
                string.IsNullOrWhiteSpace(item.TargetKey) || !targets.Add(item.TargetKey))
                return false;
        }
        return targets.Count == first.ExpectedTargetCount;
    }
}

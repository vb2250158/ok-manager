using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>Dispatches whole projects, keeping each project's targets and timeout together.</summary>
public static class ParallelQueue
{
    /// <summary>One failure boundary for manual serial, parallel and single-project runs.</summary>
    public static async Task RunManualProjectAsync(PlannedProject project, ISet<string> visited,
        Func<Task> run, Action<PlannedProject, Exception> projectFailed, CancellationToken ct)
    {
        // Claim synchronously, including when a preflight fails before the first await.
        if (ct.IsCancellationRequested || !visited.Add(project.Id)) return;
        try { await run(); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The outer cancellation pass records unstarted projects exactly once.
            visited.Remove(project.Id);
        }
        catch (Exception error) { projectFailed(project, error); }
    }

    public static QueueEnvironment RequiredEnvironments(IEnumerable<ExecutionTarget> targets)
    {
        var result = QueueEnvironment.None;
        foreach (var target in targets)
            result |= target.Kind == ExecutionTargetKind.Emulator ? QueueEnvironment.Emulator
                : target.SessionMode == ExecutionSessionMode.ChildSession ? QueueEnvironment.ChildSession
                : QueueEnvironment.MainDesktop;
        return result;
    }

    public static bool Includes(QueueEnvironment selected, QueueEnvironment required) =>
        required != QueueEnvironment.None && (selected & required) == required;

    /// <summary>
    /// The caller supplies the live queue in card order and claims each project synchronously on start.
    /// Keep continuations on the caller's context so queue edits, dispatch and completion stay serialized.
    /// Once all eligible work is drained the caller runs the remaining projects sequentially.
    /// </summary>
    public static async Task RunAsync<T>(
        QueueEnvironment selected,
        Func<IReadOnlyList<T>> pending,
        Func<T, QueueEnvironment> environments,
        Func<T, Task> run,
        Func<bool> childConnected,
        Func<T, Task<bool>> connectChild,
        CancellationToken ct)
    {
        if (!SchedulingSettings.IsValidSelection(selected)) return;

        var active = new List<(QueueEnvironment Environments, Task Run)>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                for (var i = active.Count - 1; i >= 0; i--)
                {
                    if (!active[i].Run.IsCompleted) continue;
                    var finished = active[i].Run;
                    active.RemoveAt(i);
                    await finished;
                }

                var busy = QueueEnvironment.None;
                foreach (var entry in active) busy |= entry.Environments;
                var waiting = pending().Select(item => (Item: item, Required: environments(item)))
                    .Where(entry => Includes(selected, entry.Required)).ToList();

                // Logging into Windows while MuMu is starting can close it. This also covers a child
                // project added mid-run: let an active emulator finish before a fresh logon.
                var blocked = busy;
                const QueueEnvironment both = QueueEnvironment.ChildSession | QueueEnvironment.Emulator;
                if ((selected & both) == both && !childConnected())
                {
                    if ((busy & both) != 0)
                        blocked |= both;
                    else if (waiting.Any(w => w.Required.HasFlag(QueueEnvironment.Emulator)))
                    {
                        var child = waiting.FindIndex(w => w.Required.HasFlag(QueueEnvironment.ChildSession));
                        if (child >= 0)
                        {
                            if (!await connectChild(waiting[child].Item)) break;
                            continue; // The queue may have changed during logon.
                        }
                    }
                }

                var dispatched = false;
                foreach (var (item, required) in waiting)
                {
                    if ((blocked & required) == 0)
                    {
                        active.Add((required, run(item)));
                        dispatched = true;
                        break;
                    }
                    // Keep later projects behind a waiting project on every environment it needs.
                    blocked |= required;
                }
                if (dispatched) continue;
                if (active.Count == 0) break;
                await Task.WhenAny(active.Select(entry => entry.Run));
            }
        }
        finally
        {
            // Stop, an unexpected fault or failed login must never race queue finalization.
            await Task.WhenAll(active.Select(entry => entry.Run));
        }
    }
}

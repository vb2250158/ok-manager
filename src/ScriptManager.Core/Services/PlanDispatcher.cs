using System.Collections.Concurrent;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed record PlannedProject(string Id, string? Option);

public sealed record PlanFlow(string Name, IReadOnlyList<IReadOnlyList<PlannedProject>> Steps, bool SkipCompleted = false)
{
    public IEnumerable<PlannedProject> Projects => Steps.SelectMany(step => step);
}

/// <summary>Runs on the queue dispatcher. Each flow waits only for its own preceding step.</summary>
public sealed class PlanDispatcher(Func<string, bool>? completedToday = null,
    Action<PlannedProject, Exception>? projectFailed = null, Action? stepFinished = null)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);
    private int _notifying;

    public Task RunAsync(IEnumerable<PlanFlow> flows, Func<PlannedProject, IEnumerable<string>> emulatorKeys,
        Func<PlannedProject, Task> execute, CancellationToken token,
        Func<PlannedProject, ExecutionSessionMode?>? desktopSession = null)
    {
        async Task RunProject(PlannedProject project, bool skipCompleted)
        {
            var held = new List<SemaphoreSlim>();
            try
            {
                // Reserve in a stable order even for projects targeting multiple devices.
                var resources = emulatorKeys(project).Select(key => "emulator:" + key).Append("project:" + project.Id);
                // Official launcher UI and foreground input are shared within a Windows session.
                if (OfficialLauncher.Supports(project.Id) && desktopSession?.Invoke(project) is { } session)
                    resources = resources.Append("input:" + session);
                foreach (var key in resources.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
                {
                    var gate = _locks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
                    await gate.WaitAsync(token);
                    held.Add(gate);
                }
                // Another slot can succeed while this one waits for its project or device.
                if (token.IsCancellationRequested || (skipCompleted && completedToday?.Invoke(project.Id) == true)) return;
                await execute(project);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            // A failed project must be accounted for before its next step can proceed.
            // Callers without a failure sink still receive the exception.
            catch (Exception ex) when (projectFailed is not null) { projectFailed(project, ex); }
            finally
            {
                foreach (var gate in held) gate.Release();
            }
        }

        async Task RunFlow(PlanFlow flow)
        {
            foreach (var step in flow.Steps)
            {
                if (token.IsCancellationRequested) break;
                await Task.WhenAll(step.Select(p => RunProject(p, flow.SkipCompleted)));
                // A newly due flow can take the released input before the next row. An appended
                // flow may finish synchronously inside the callback, so never recurse into it.
                if (stepFinished != null && !token.IsCancellationRequested && Interlocked.Exchange(ref _notifying, 1) == 0)
                {
                    try { stepFinished(); }
                    finally { Volatile.Write(ref _notifying, 0); }
                }
            }
        }

        return Task.WhenAll(flows.Select(RunFlow));
    }
}

/// <summary>Keep the first disconnect failure for this queue. Allow one cleanup retry.</summary>
public sealed class QueueChildSessionRelease(Func<Task> disconnect)
{
    public Exception? Error { get; private set; }

    public async Task<bool> DisconnectAsync(bool idle, bool final = false)
    {
        var disconnected = false;
        if (idle && (Error is null || final))
        {
            try
            {
                await disconnect();
                disconnected = true;
            }
            catch (Exception ex) { Error ??= ex; }
        }

        // A successful retry releases the session but cannot complete an interrupted queue.
        if (final && Error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(Error);
        return disconnected;
    }
}

/// <summary>Defer polling only while a timed queue releases its devices and cancellation token.</summary>
public sealed class ScheduledHandoff
{
    public bool IsClosing { get; private set; }

    // Close the polling gap before the outer queue continuation runs.
    public void BeginClosing() => IsClosing = true;

    public async Task<bool> FinishAsync(DateTime? slot, Func<Task> closeDevices, Func<Task<bool>> release,
        Action<bool> checkMinute)
    {
        if (slot.HasValue) BeginClosing();
        var closed = false;
        bool stopped;
        try
        {
            await closeDevices();
            closed = true;
        }
        finally
        {
            try { stopped = await release(); }
            finally { if (slot.HasValue) IsClosing = false; }
            // A stop or disconnect error may consume the current minute as busy, never start it.
            // Let the original exception propagate so the old queue cannot power off or exit.
            if (slot.HasValue) checkMinute(stopped || !closed);
        }
        return stopped;
    }
}

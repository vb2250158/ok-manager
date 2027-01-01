using System.Collections.Concurrent;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public readonly record struct GitQueueAccess(string Directory, bool MayUpdate);

/// <param name="Option">Task key, or null for the task on the project card.</param>
/// <param name="Target">A plan target key, or null to use the project card target.</param>
public sealed record PlannedProject(string Id, string? Option, string? Target = null);

public sealed record PlanFlow(string Name, IReadOnlyList<IReadOnlyList<PlannedProject>> Steps, bool SkipCompleted = false)
{
    // Null for a manually started plan. A catch-up must retain its original minute on every receipt.
    public DateTime? ScheduledSlot { get; init; }
    public IEnumerable<PlannedProject> Projects => Steps.SelectMany(step => step);
}

/// <summary>Runs on the queue dispatcher. Each flow waits only for its own preceding step.</summary>
public sealed class PlanDispatcher(Func<string, bool>? completedToday = null,
    Action<PlannedProject, Exception>? projectFailed = null, Action? stepFinished = null)
{
    /// <summary>Notifies the queue of a plan entry that needs no run, even if a later step is stopped.</summary>
    public Action<PlannedProject>? SkippedAsCompleted { get; init; }

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Readers> _readers = new(StringComparer.OrdinalIgnoreCase);
    private int _notifying;

    // A queued updater closes the gate to new readers, but never interrupts active ones.
    private sealed class Readers
    {
        private readonly object _sync = new();
        private int _count;
        private TaskCompletionSource? _idle;

        public Task Idle { get { lock (_sync) return _idle?.Task ?? Task.CompletedTask; } }

        public void Enter()
        {
            lock (_sync)
                if (_count++ == 0) _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Leave()
        {
            lock (_sync)
                if (--_count == 0) _idle!.TrySetResult();
        }
    }

    private async Task<Action> ReserveCheckoutAsync(string key, bool mayUpdate, CancellationToken token)
    {
        var gate = _locks.GetOrAdd("checkout:" + key, static _ => new SemaphoreSlim(1, 1));
        var readers = _readers.GetOrAdd(key, static _ => new Readers());
        await gate.WaitAsync(token);
        try
        {
            if (mayUpdate)
            {
                await readers.Idle.WaitAsync(token);
                return () => gate.Release();
            }
            readers.Enter();
        }
        catch
        {
            gate.Release();
            throw;
        }
        gate.Release();
        return readers.Leave;
    }

    public Task RunAsync(IEnumerable<PlanFlow> flows, Func<PlannedProject, IEnumerable<string>> emulatorKeys,
        Func<PlannedProject, Task> execute, CancellationToken token,
        Func<PlannedProject, ExecutionSessionMode?>? desktopSession = null,
        Func<PlannedProject, GitQueueAccess?>? checkout = null)
    {
        async Task RunProject(PlannedProject project, bool skipCompleted)
        {
            var held = new List<SemaphoreSlim>();
            Action? releaseCheckout = null;
            try
            {
                // Wait for the checkout before claiming a device that other installations can still use.
                var source = checkout?.Invoke(project);
                string? directory = null;
                if (source is { } access)
                {
                    directory = GitCheckoutService.DirectoryKey(access.Directory)
                        ?? throw new InvalidOperationException(Loc.Get("Git_CheckoutChanged"));
                    releaseCheckout = await ReserveCheckoutAsync(directory, access.MayUpdate, token);
                }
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
                if (token.IsCancellationRequested) return;
                if (skipCompleted && completedToday?.Invoke(project.Id) == true)
                {
                    SkippedAsCompleted?.Invoke(project);
                    return;
                }
                // A card may be edited, or its junction retargeted, while waiting for a device.
                var current = checkout?.Invoke(project);
                if (source != current || (current is { } active && !StringComparer.OrdinalIgnoreCase.Equals(
                    directory, GitCheckoutService.DirectoryKey(active.Directory))))
                    throw new InvalidOperationException(Loc.Get("Git_CheckoutChanged"));
                await execute(project);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            // A failed project must be accounted for before its next step can proceed.
            // Callers without a failure sink still receive the exception.
            catch (Exception ex) when (projectFailed is not null) { projectFailed(project, ex); }
            finally
            {
                foreach (var gate in held) gate.Release();
                releaseCheckout?.Invoke();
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

namespace ScriptManager.Core.Services;

/// <summary>On the UI dispatcher, defer polling after an automatic queue stops accepting
/// overlapping plans. Never retain a batch: the next check decides whether a time that passed
/// meanwhile is still due.</summary>
public sealed class ScheduledQueueHandoff(Func<bool, Task> evaluate)
{
    public bool IsClosing { get; private set; }
    public bool IsEvaluating { get; private set; }

    public void BeginClosing() => IsClosing = true;

    public Task PollAsync() => IsClosing ? Task.CompletedTask : Evaluate(false);

    public Task FinishAsync(bool stopped)
    {
        if (!IsClosing) return Task.CompletedTask;
        IsClosing = false;
        return Evaluate(stopped);
    }

    /// <summary>Keep the minute available until both the devices and the queue are released.
    /// Manual queues must never initiate a scheduled run from their cleanup.</summary>
    public async Task<bool> FinishAsync(DateTime? slot, Func<Task> closeDevices, Func<Task<bool>> release)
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
            catch
            {
                if (slot.HasValue) IsClosing = false;
                throw;
            }
            // A stop or disconnect failure consumes the minute as busy. Do not await the
            // history write or overwrite the previous queue's disconnect exception.
            if (slot.HasValue) _ = FinishAsync(stopped || !closed);
        }
        return stopped;
    }

    private Task Evaluate(bool stopped)
    {
        if (IsEvaluating) return Task.CompletedTask;
        IsEvaluating = true;
        // MarkFired and dispatch happen before the first await. A pending state save must not
        // block the next minute or discard the stop signal during a handoff.
        try { return evaluate(stopped); }
        finally { IsEvaluating = false; }
    }
}

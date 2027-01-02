using System.Globalization;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Services;

namespace ScriptManager.Core.Models;

/// <summary>One explicitly dated project on the main desktop. Never wait for a future game day.</summary>
public sealed class ProjectGameDay(DateOnly day, int resetHour, TimeProvider clock)
{
    private volatile bool _valid = DailyResetSchedule.GetLogicalDate(clock.GetUtcNow(), resetHour) == day;

    internal DateOnly Date => day;
    internal int ResetHour => resetHour;

    // Only descendants of this preparation (including the UIA worker) inherit its date.
    // Keep the check at the action boundary, after slow provider and image calls.
    private static readonly AsyncLocal<ProjectGameDay?> Pending = new();
    internal static ProjectGameDay? Preparing => Pending.Value;
    internal bool IsCurrent
    {
        get
        {
            // A subsequent clock correction must not revive an already expired request.
            if (_valid && DailyResetSchedule.GetLogicalDate(clock.GetUtcNow(), resetHour) != day) _valid = false;
            return _valid;
        }
    }

    private InvalidOperationException Mismatch() => new(Loc.Format("Main_ProjectGameDay",
        day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), DailyResetSchedule.FormatResetHour(resetHour)));

    public void Check(int? currentResetHour = null)
    {
        if (currentResetHour is { } hour && hour != resetHour) _valid = false;
        if (!IsCurrent) throw Mismatch();
    }

    // Bound the official launcher wait only. The running helper, its receipt and the rest of
    // the queue keep their original lifetimes. Also check wall time after asynchronous work.
    internal async Task<T> PrepareAsync<T>(Func<CancellationToken, Task<T>> prepare, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        Check();
        var reset = day.AddDays(1).ToDateTime(new TimeOnly(resetHour, 0), DateTimeKind.Local);
        var remaining = new DateTimeOffset(reset) - clock.GetUtcNow();
        if (remaining <= TimeSpan.Zero) throw Mismatch();
        using var expiry = new CancellationTokenSource(remaining, clock);
        using var pending = CancellationTokenSource.CreateLinkedTokenSource(stop, expiry.Token);
        // Cancel a stalled provider or separate startup probe on a forward clock correction.
        // Exact action checks still apply between samples. No timer survives the handoff.
        await using var wall = clock.CreateTimer(_ =>
        {
            if (!IsCurrent) expiry.Cancel();
        }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        var parent = Pending.Value;
        Pending.Value = this;
        try
        {
            var result = await prepare(pending.Token).ConfigureAwait(false);
            pending.Token.ThrowIfCancellationRequested();
            Check();
            return result;
        }
        catch (OperationCanceledException) when (expiry.IsCancellationRequested && !stop.IsCancellationRequested)
        {
            _valid = false;
            throw Mismatch();
        }
        finally { Pending.Value = parent; }
    }
}

using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class GitQueueAccessTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("okm-checkout-");
    private readonly List<string> _failed = [];
    private readonly List<string> _starts = [];
    private readonly PlanDispatcher _dispatcher;

    public GitQueueAccessTests()
    {
        _dispatcher = new PlanDispatcher(projectFailed: (p, _) => _failed.Add(p.Id));
        _root.CreateSubdirectory("one/.git");
        _root.CreateSubdirectory("two/.git");
    }

    private string One => Path.Combine(_root.FullName, "one");
    private string Two => Path.Combine(_root.FullName, "two");

    private Task Run(string id, string path, bool write, Task? release = null,
        CancellationToken token = default, string? device = null, Func<bool>? mayUpdate = null)
        => _dispatcher.RunAsync([new PlanFlow(id, [[new PlannedProject(id, null)]])],
            _ => device is null ? [] : [device], async p =>
            {
                _starts.Add(p.Id);
                if (release is not null) await release;
            }, token, checkout: _ => new(path, mayUpdate?.Invoke() ?? write));

    [Fact]
    public async Task UpdateDrainsAllReadersWithoutReservingIndependentDevices()
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var update = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Run("a", One, false, first.Task);
        var b = Run("b", One.ToUpperInvariant() + Path.DirectorySeparatorChar, false, second.Task);
        var c = Run("c", Path.Combine(One, "."), true, update.Task, device: "shared");
        var d = Run("d", One, false);
        await Run("e", Two, true, device: "shared").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["a", "b", "e"], _starts);
        first.SetResult();
        await a;
        Assert.False(c.IsCompleted);
        second.SetResult();
        await b;
        update.SetResult();
        await Task.WhenAll(c, d).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["a", "b", "e", "c", "d"], _starts);
        Assert.Empty(_failed);
    }

    [Fact]
    public async Task CancelWaitingWriterAndReaderThenFailWriter_DoesNotLeakGate()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = Run("reader", One, false, done.Task);
        using var cts = new CancellationTokenSource();
        var cancelled = Run("cancel", One, true, token: cts.Token);
        cts.Cancel();
        await cancelled.WaitAsync(TimeSpan.FromSeconds(5));
        await Run("extra", One, false).WaitAsync(TimeSpan.FromSeconds(5));
        done.SetResult();
        await held;

        var fail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = Run("writer", One, true, fail.Task);
        using var stop = new CancellationTokenSource();
        var waiting = Run("blocked", One, false, token: stop.Token);
        var retry = Run("retry", One, true);
        stop.Cancel();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(retry.IsCompleted);
        fail.SetException(new IOException());
        await Task.WhenAll(active, retry).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["reader", "extra", "writer", "retry"], _starts);
        Assert.Equal(["writer"], _failed);
    }

    [Fact]
    public async Task ChangedReadReservationCannotBecomeAnUnprotectedUpdate()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = Run("busy", Two, true, done.Task, device: "same");
        var enableUpdate = false;
        var waiting = Run("edit", One, false, device: "same", mayUpdate: () => enableUpdate);
        enableUpdate = true;
        done.SetResult();
        await Task.WhenAll(active, waiting).WaitAsync(TimeSpan.FromSeconds(5));
        await Run("retry", One, true).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["edit"], _failed);
        Assert.Equal(["busy", "retry"], _starts);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\0")]
    [InlineData("relative")]
    [InlineData("missing")]
    public async Task InvalidCheckoutOnlyFailsItsOwnProject(string bad)
    {
        if (bad == "missing") bad = Path.Combine(_root.FullName, bad);
        await Run("invalid", bad, true);
        await Run("other", Two, false);
        Assert.Equal(["invalid"], _failed);
        Assert.Equal(["other"], _starts);
    }

    public void Dispose() => _root.Delete(recursive: true);
}

using ScriptManager.Core.Services;
using ScriptManager.Win32;
using System.IO.Pipes;

namespace ScriptManager.Tests;

public sealed class QueueRunOptionsTests
{
    [Theory]
    [InlineData("--run-queue", null, false)]
    [InlineData("--run-queue --skip-if-ran 2", 2, false)]
    [InlineData("--skip-if-done --RUN-QUEUE", null, true)]
    [InlineData("--run-queue --skip-if-done --skip-if-ran 7", 7, true)]
    public void PrimaryAndSecondaryReadTheSameOneShotOptions(string command, int? limit, bool done)
    {
        Assert.True(QueueRunOptions.TryParse(command.Split(' '), out var request));
        Assert.Equal(new QueueRunOptions(limit, done), request);
        var wire = SingleInstanceGuard.ActivationCommand(request);
        Assert.NotEqual(SingleInstanceGuard.ActivateCommand, wire);
        Assert.Equal(request, SingleInstanceGuard.ReadQueueRequest(wire));
        Assert.Equal(!request!.Filtered, wire == SingleInstanceGuard.ActivateAndRunQueueCommand);
        Assert.True(QueueRunOptions.TryParse(["--autostart"], out var normalLaunch));
        Assert.Null(normalLaunch);
        Assert.Equal(SingleInstanceGuard.ActivateCommand, SingleInstanceGuard.ActivationCommand(normalLaunch));
        Assert.Null(SingleInstanceGuard.ReadQueueRequest(SingleInstanceGuard.ActivationCommand(normalLaunch)));
    }

    [Theory]
    [InlineData("--skip-if-done")]
    [InlineData("--run-queue --skip-if-ran")]
    [InlineData("--run-queue --skip-if-ran 0")]
    [InlineData("--run-queue --skip-if-ran -1")]
    [InlineData("--run-queue --skip-if-ran 2147483648")]
    [InlineData("--run-queue --skip-if-done --skip-if-done")]
    [InlineData("--run-queue --skip-if-ran 1 --skip-if-ran 2")]
    [InlineData("--run-queue --skip-if-ran=1")]
    [InlineData("--run-queue --skip-if-dne")]
    public void MalformedFilterCannotStartTheWholeQueue(string args)
    {
        Assert.False(QueueRunOptions.TryParse(args.Split(' '), out var request));
        Assert.Null(request);
        Assert.Null(SingleInstanceGuard.ReadQueueRequest("RUN_FILTERED_QUEUE " + args));
        Assert.Null(SingleInstanceGuard.ReadQueueRequest("RUN_FILTERED_QUEUE --run-queue"));
    }

    [Fact]
    public void FilteredRequestReachesTheExistingManagerIntact()
    {
        var name = "ok-manager-skip-" + Guid.NewGuid().ToString("N");
        using var primary = SingleInstanceGuard.TryAcquire(mutexName: name, pipeName: name);
        using var delivered = new ManualResetEventSlim();
        QueueRunOptions? received = null;
        primary!.StartListening(command =>
        {
            received = SingleInstanceGuard.ReadQueueRequest(command);
            delivered.Set();
        });
        var request = new QueueRunOptions(2, true);
        Assert.True(SingleInstanceGuard.NotifyExistingInstance(
            SingleInstanceGuard.ActivationCommand(request), pipeName: name));
        Assert.True(delivered.Wait(TimeSpan.FromSeconds(3)));
        Assert.Equal(request, received);
    }

    [Fact]
    public async Task LegacyAcknowledgementDoesNotAcceptAFilteredRun()
    {
        var name = "ok-manager-legacy-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var command = SingleInstanceGuard.ActivationCommand(new(SkipIfDone: true));
        var notified = Task.Run(() => SingleInstanceGuard.NotifyExistingInstance(command, pipeName: name));
        await server.WaitForConnectionAsync(limit.Token);
        using var reader = new StreamReader(server);
        var received = await reader.ReadLineAsync(limit.Token);
        Assert.Equal(command, received);
        Assert.NotEqual(SingleInstanceGuard.ActivateAndRunQueueCommand, received);
        await server.WriteAsync(new byte[] { 0x06 }, limit.Token);
        Assert.False(await notified);
    }
}

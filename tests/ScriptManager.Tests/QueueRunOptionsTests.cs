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

    [Theory]
    [InlineData("--run-projects")]
    [InlineData("--run-projects ")]
    [InlineData("--run-projects okww,")]
    [InlineData("--run-projects ,okww")]
    [InlineData("--run-projects OKWW,okww")]
    [InlineData("--run-projects okww,,ok-nte")]
    [InlineData("--run-projects okww,unknown")]
    [InlineData("--run-projects nkas")]
    [InlineData("--run-projects okww --run-projects ok-nte")]
    [InlineData("--run-projects okww --run-queue")]
    [InlineData("--run-queue --run-projects ok-nte")]
    [InlineData("--run-projects=okww")]
    [InlineData("--run-project okww")]
    [InlineData("--run-projects okww --skip-if-ran 0")]
    public void InvalidSelectionNeverBecomesAQueueRun(string args)
    {
        Assert.False(QueueRunOptions.TryParse(args.Split(' '), out var request));
        Assert.Null(request);
        Assert.Null(SingleInstanceGuard.ReadQueueRequest("RUN_PROJECTS_V1 " + args));
    }

    [Theory]
    [InlineData("--run-projects ok-nte,okww", null, false)]
    [InlineData("--skip-if-done --RUN-PROJECTS OK-NTE,okww", null, true)]
    [InlineData("--run-projects ok-nte,okww --skip-if-ran 2 --skip-if-done", 2, true)]
    public void OneShotListSurvivesDeliveryWithoutTheLegacyQueueVerb(string args, int? count, bool done)
    {
        Assert.True(QueueRunOptions.TryParse(args.Split(' '), out var request));
        Assert.Equal("ok-nte,okww", request!.ProjectIds);
        Assert.Equal(count, request.SkipIfRan);
        Assert.Equal(done, request.SkipIfDone);
        var command = SingleInstanceGuard.ActivationCommand(request);
        Assert.DoesNotContain("--run-queue", command);
        Assert.Null(SingleInstanceGuard.ReadQueueRequest("RUN_FILTERED_QUEUE " + args));
        Assert.Null(SingleInstanceGuard.ReadQueueRequest("RUN_PROJECTS_V1 --run-queue --skip-if-done"));

        var name = "ok-manager-projects-" + Guid.NewGuid().ToString("N");
        using var primary = SingleInstanceGuard.TryAcquire(mutexName: name, pipeName: name);
        using var delivered = new ManualResetEventSlim();
        QueueRunOptions? received = null;
        primary!.StartListening(line =>
        {
            received = SingleInstanceGuard.ReadQueueRequest(line);
            delivered.Set();
        });
        Assert.True(SingleInstanceGuard.NotifyExistingInstance(command, pipeName: name));
        Assert.True(delivered.Wait(TimeSpan.FromSeconds(3)));
        Assert.Equal(request, received);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    public async Task OlderManagersCannotAcknowledgeAProjectSelection(byte oldAck)
    {
        Assert.True(QueueRunOptions.TryParse(["--run-projects", "okww"], out var request));
        var name = "ok-manager-old-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var command = SingleInstanceGuard.ActivationCommand(request);
        var notified = Task.Run(() => SingleInstanceGuard.NotifyExistingInstance(command, pipeName: name));
        await server.WaitForConnectionAsync(limit.Token);
        using var reader = new StreamReader(server);
        Assert.Equal(command, await reader.ReadLineAsync(limit.Token));
        await server.WriteAsync(new[] { oldAck }, limit.Token);
        Assert.False(await notified);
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

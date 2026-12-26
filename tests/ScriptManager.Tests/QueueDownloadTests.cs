using System.IO.Compression;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;

namespace ScriptManager.Tests;

public sealed class QueueDownloadTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ok-queue-download-");
    public void Dispose() => _root.Delete(true);

    private sealed class Clock : TimeProvider
    {
        private Alarm? _current;
        private sealed class Alarm(TimerCallback callback, object? state, TimeSpan due) : ITimer
        {
            private bool _active = true;
            public void Advance(TimeSpan elapsed)
            {
                if (_active && (due -= elapsed) <= TimeSpan.Zero)
                {
                    _active = false;
                    callback(state);
                }
            }
            public bool Change(TimeSpan time, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => _active = false;
            public ValueTask DisposeAsync() { Dispose(); return default; }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => _current = new(callback, state, dueTime);
        public void Advance(int seconds) => _current?.Advance(TimeSpan.FromSeconds(seconds));
    }

    private sealed class Body(Func<Memory<byte>, CancellationToken, ValueTask<int>> read) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            => read(buffer, ct);
    }

    private sealed class Handler(Func<Stream> stream, Action<CancellationToken>? beforeHeaders = null) : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            beforeHeaders?.Invoke(ct);
            return Task.FromResult(new HttpResponseMessage
            {
                Content = request.RequestUri!.Host == "download.invalid"
                    ? new StreamContent(stream())
                    : new StringContent("""{"code":0,"data":{"version_name":"v2","url":"https://download.invalid/zip","update_type":"incremental"}}""")
            });
        }
    }

    private static readonly ReleaseInfo Package = new()
    {
        AssetName = "demo.zip", AssetDownloadUrl = "https://download.invalid/zip"
    };
    private static readonly ScriptManifest Project = new()
    {
        Id = "demo", Executable = "demo.txt", Source = new() { InstallerType = InstallerType.Archive }
    };

    private sealed class PendingHeaders : HttpMessageHandler
    {
        public readonly TaskCompletionSource<CancellationToken> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<HttpResponseMessage> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Started.SetResult(ct);
            return Reply.Task;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task QueueDrainsHeaderWaitAndDisposesLateResponse(bool lateResponse, bool stop)
    {
        var clock = new Clock();
        using var cancel = new CancellationTokenSource();
        var handler = new PendingHeaders();
        var paths = new AppPaths(_root.FullName);
        using var logs = new LogHubService(paths);
        using var http = new HttpClient(handler);
        using var owner = new InstallerService(paths, logs, http);
        using var queue = owner.ForQueueDownloads(clock);
        var task = queue.InstallAsync(Project, Package, cancellationToken: cancel.Token);
        var request = await handler.Started.Task;
        clock.Advance(119);
        Assert.False(request.IsCancellationRequested);
        clock.Advance(1);
        Assert.True(request.IsCancellationRequested);
        if (stop) cancel.Cancel();
        Assert.False(task.IsCompleted);
        using var body = new MemoryStream([1]);
        if (lateResponse) handler.Reply.SetResult(new() { Content = new StreamContent(body) });
        else handler.Reply.SetCanceled(request);
        if (stop) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        else await Assert.ThrowsAsync<QueueDownloadStalledException>(() => task);
        if (lateResponse) Assert.False(body.CanRead);
        Assert.Empty(_root.GetFiles("demo.zip*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueueWaitsForReadToUnwindAndNeverOverwritesThePreviousFile(bool stop)
    {
        var clock = new Clock();
        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var handler = new Handler(() => new Body(async (buffer, token) =>
        {
            if (++reads == 1) return 1;
            started.SetResult(token);
            await finish.Task;
            return 0; // A late EOF must not publish the partial download.
        }));
        var paths = new AppPaths(_root.FullName);
        using var logs = new LogHubService(paths);
        using var http = new HttpClient(handler);
        using var owner = new InstallerService(paths, logs, http);
        using var queue = owner.ForQueueDownloads(clock);
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(paths.DownloadsDirectory, "demo")).FullName, Package.AssetName);
        File.WriteAllText(file, "previous");
        var task = queue.InstallAsync(Project, Package, cancellationToken: cancel.Token);
        var read = await started.Task;
        clock.Advance(119);
        Assert.False(read.IsCancellationRequested);
        clock.Advance(1);
        Assert.True(read.IsCancellationRequested);
        if (stop) cancel.Cancel();
        Assert.False(task.IsCompleted);
        finish.SetResult();
        if (stop) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        else await Assert.ThrowsAsync<QueueDownloadStalledException>(() => task);
        Assert.Equal("previous", File.ReadAllText(file));
        Assert.False(File.Exists(file + ".part"));
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task EachChunkGetsAFreshWindowAndTheManualClientRemainsIndependent()
    {
        var clock = new Clock();
        var manual = false;
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(archive.CreateEntry(Project.Executable).Open()))
            writer.Write("test");
        zip.Position = 0;
        var handler = new Handler(() => new Body((buffer, token) =>
        {
            clock.Advance(manual ? 180 : 119);
            token.ThrowIfCancellationRequested();
            return new(zip.Read(buffer.Span[..16]));
        }), beforeHeaders: token =>
        {
            clock.Advance(manual ? 180 : 119);
            token.ThrowIfCancellationRequested();
        });
        var paths = new AppPaths(_root.FullName);
        using var logs = new LogHubService(paths);
        using var http = new HttpClient(handler);
        using var owner = new InstallerService(paths, logs, http);
        using (var queue = owner.ForQueueDownloads(clock))
            await queue.InstallAsync(Project, Package);
        var installed = paths.ResolveExecutablePath(Project);
        Assert.Equal("test", File.ReadAllText(installed));
        File.Delete(installed);
        manual = true;
        zip.Position = 0;
        await owner.InstallAsync(Project, Package);
        Assert.Equal("test", File.ReadAllText(installed));
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task StalledMirrorDeltaDoesNotRequestAFullPackageOrStartTheUpdater()
    {
        var clock = new Clock();
        var handler = new Handler(() => new Body((buffer, token) =>
        {
            clock.Advance(120);
            token.ThrowIfCancellationRequested();
            return new(0);
        }));
        var paths = new AppPaths(_root.FullName);
        using var logs = new LogHubService(paths);
        using var http = new HttpClient(handler);
        using var mirror = new MirrorChyanService(() => "test", http);
        using var installer = new InstallerService(paths, logs, http);
        using var queue = installer.ForQueueDownloads(clock);
        var app = new PyAppifyApp(_root.FullName, "demo", _root.FullName);
        File.WriteAllText(app.PackagePath, """{"version":"v1"}""");
        var release = new ReleaseInfo
        {
            TagName = "v2", ResolvedSource = new() { Type = DownloadSourceType.MirrorChyan, ResourceId = "demo" }
        };
        var service = new PyAppifyUpdateService(logs, http);
        await Assert.ThrowsAsync<QueueDownloadStalledException>(() =>
            service.UpdateReleaseAsync(new() { Id = "demo" }, app, release, mirror, queue, null, default));
        Assert.Equal(2, handler.Requests); // One metadata response and one body.
        Assert.Equal("v1", app.ReadInstalledVersion());
        Assert.Empty(_root.GetFiles("*.part", SearchOption.AllDirectories));
        Assert.False(Directory.Exists(Path.Combine(app.AppDir, ".update")));
    }
}

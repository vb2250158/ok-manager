using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

/// <summary>
/// Hosts a local Named Pipe server in the main desktop app that accepts a connection
/// from the lightweight ScriptManager.Agent running inside the Windows Child Session.
/// </summary>
public sealed class ChildSessionPipeHost : IDisposable
{
    private readonly LogHubService _logs;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    internal sealed class PendingRun
    {
        private readonly TaskCompletionSource<ScriptRunResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ScriptRunResult> Task => _result.Task;
        public bool Started { get; set; }
        public DateTimeOffset? StartedAt { get; set; }
        public Action<DateTimeOffset>? AssistantStarted { get; init; }
        private int _stopping;

        public async Task LimitStopAsync(string id, TimeSpan grace)
        {
            if (Interlocked.Exchange(ref _stopping, 1) != 0) return;
            try { await Task.WaitAsync(grace).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                // Keep only this ID registered until its exit or disconnect, so a late reply cannot finish a retry.
                Complete(new ScriptRunResult(id, -1, true, "子会话尚未确认停止，保留该项并继续队列。"));
            }
        }
        public void Complete(ScriptRunResult result) => _result.TrySetResult(result with
            { PreflightFailed = !Started, AssistantStartedAt = StartedAt });
    }

    private readonly ConcurrentDictionary<string, PendingRun> _pendingRuns = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource<bool> _officialLauncherSupport = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pendingClose = new();
    private readonly ConcurrentDictionary<string, RunCapture> _captures = new(StringComparer.OrdinalIgnoreCase);

    private NamedPipeServerStream? _server;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private CancellationTokenSource? _sessionCts;
    private Task? _readLoopTask;
    private TaskCompletionSource<bool>? _connectedTcs;
    private bool _disposed;

    public string PipeName { get; private set; } = string.Empty;
    public bool IsAgentConnected => _server is { IsConnected: true };
    public int? AgentPid { get; private set; }
    public uint? AgentSessionId { get; private set; }

    public event Action<bool>? AgentConnectionChanged;

    /// <summary>The agent reported the session's frame rate (raised on the pipe's read loop).</summary>
    public event Action<double>? SessionFpsReported;

    /// <summary>The agent reported the GPU that drives the session's display (raised on the pipe's read loop).</summary>
    public event Action<string>? SessionGpuReported;

    /// <summary>The agent reported the GPU of the session's foreground app, or null for none (on the read loop).</summary>
    public event Action<string?>? GameGpuReported;

    /// <summary>The agent reported whether the session shows a mouse cursor (on the read loop).</summary>
    public event Action<bool>? SessionCursorReported;

    /// <summary>Supplies known game window specs (from catalog &amp; custom scripts) to sync to the agent on connect.</summary>
    public Func<IReadOnlyList<GameWindowSpec>>? GameWindowsProvider { get; set; }

    public ChildSessionPipeHost(LogHubService logs)
    {
        _logs = logs;
    }

    public void StartListening(string pipeName)
    {
        StopListening();

        PipeName = pipeName;
        _officialLauncherSupport = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _sessionCts = new CancellationTokenSource();
        _connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var security = new PipeSecurity();
        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is not null)
        {
            security.AddAccessRule(new PipeAccessRule(
                currentUser,
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
        }

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        _server = NamedPipeServerStreamAcl.Create(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 65536,
            outBufferSize: 65536,
            security);

        _readLoopTask = Task.Run(() => AcceptAndReadLoopAsync(_server, _sessionCts.Token));
        _logs.LogInfo("child-session", $"命名管道服务端已开始监听: \\\\.\\pipe\\{pipeName}", "子会话管道");
    }

    public async Task<bool> WaitForAgentAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (IsAgentConnected) return true;
        if (_connectedTcs is null) return false;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            var completed = await _connectedTcs.Task.WaitAsync(cts.Token).ConfigureAwait(false);
            return completed;
        }
        catch (OperationCanceledException)
        {
            return IsAgentConnected;
        }
    }

    public async Task<ScriptRunResult> RunScriptAsync(
        ScriptManifest manifest,
        string executablePath,
        string arguments,
        string workingDirectory,
        CancellationToken cancellationToken = default,
        RunCapture? capture = null,
        IReadOnlyDictionary<string, string>? environmentVariables = null,
        OfficialLauncherProfile? officialLauncher = null)
    {
        if (!IsAgentConnected)
        {
            return new ScriptRunResult(manifest.Id, -1, false, "Child Session runner agent is not connected.") { PreflightFailed = true };
        }

        var tcs = new PendingRun { AssistantStarted = manifest.AssistantStarted };
        if (!_pendingRuns.TryAdd(manifest.Id, tcs))
        {
            return new ScriptRunResult(manifest.Id, -1, false, $"Script '{manifest.Id}' is already running in Child Session.") { PreflightFailed = true };
        }

        try
        {
            // Older agents ignore unknown payload fields. Do not send a launch they might run without its preflight.
            if (officialLauncher != null &&
                !await _officialLauncherSupport.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("子会话代理不支持官方启动器，请更新代理并重新连接。");
            if (capture is not null)
            {
                // The agent captures inside the child session and saves the files where the host can read them.
                _captures[manifest.Id] = capture;
                var scriptId = manifest.Id;
                capture.CaptureNow = () => _ = SendAsync(new AgentMessage { Type = AgentMessageType.CaptureNow, ScriptId = scriptId }, CancellationToken.None)
                    .ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            }

            await SendAsync(new AgentMessage
            {
                Type = AgentMessageType.StartScript,
                ScriptId = manifest.Id,
                Executable = executablePath,
                Arguments = arguments,
                OfficialLauncher = officialLauncher,
                WorkingDirectory = workingDirectory,
                EnvironmentVariables = environmentVariables is { Count: > 0 }
                    ? new Dictionary<string, string>(environmentVariables, StringComparer.OrdinalIgnoreCase)
                    : null,
                OutputEncoding = officialLauncher == null ? manifest.OutputEncoding : "utf-8",
                RequiresAdmin = manifest.RequiresAdmin,
                CaptureDirectory = capture?.FramesDirectory,
                CaptureIntervalMs = capture is null ? 0 : (int)capture.Interval.TotalMilliseconds,
                // Also needed without capture: the agent does not wait for the game's processes.
                GameProcess = capture?.GameWindow?.Process ?? manifest.GameWindow?.Process,
                GameTitle = capture?.GameWindow?.Title ?? manifest.GameWindow?.Title,
                GameFitToScreen = manifest.GameWindow?.FitToScreen ?? capture?.GameWindow?.FitToScreen
            }, cancellationToken).ConfigureAwait(false);

            using var reg = cancellationToken.Register(() =>
            {
                _ = StopScriptAsync(manifest.Id, CancellationToken.None);
            });

            return await tcs.Task.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _pendingRuns.TryRemove(manifest.Id, out _);
            return new ScriptRunResult(manifest.Id, -1, cancellationToken.IsCancellationRequested, ex.Message)
                { PreflightFailed = !tcs.Started, AssistantStartedAt = tcs.StartedAt };
        }
        finally
        {
            if (capture is not null && _captures.TryRemove(manifest.Id, out var removed))
                removed.CaptureNow = null;
        }
    }

    public bool IsScriptRunning(string scriptId) => _pendingRuns.ContainsKey(scriptId);
    public bool HasRunningScripts => !_pendingRuns.IsEmpty;

    private async Task<string> CloseClaimedClientAsync(string id, string ticket, CancellationToken token)
    {
        var response = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pendingClose.TryAdd(ticket, response)) return "已发送关窗请求。";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await SendAsync(new AgentMessage
            {
                Type = AgentMessageType.CloseClaimedClient, ScriptId = id, RequestId = ticket,
                CloseBefore = DateTimeOffset.UtcNow.AddSeconds(1)
            }, timeout.Token).ConfigureAwait(false);
            return await response.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        finally { _pendingClose.TryRemove(ticket, out _); }
    }

    public async Task StopScriptAsync(string scriptId, CancellationToken cancellationToken = default)
    {
        if (_pendingRuns.TryGetValue(scriptId, out var pending))
            _ = pending.LimitStopAsync(scriptId, TimeSpan.FromSeconds(6));
        if (!IsAgentConnected) return;
        await SendAsync(new AgentMessage
        {
            Type = AgentMessageType.StopScript,
            ScriptId = scriptId
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAllScriptsAsync(CancellationToken cancellationToken = default)
    {
        foreach (var (id, pending) in _pendingRuns)
            _ = pending.LimitStopAsync(id, TimeSpan.FromSeconds(6));
        if (!IsAgentConnected) return;
        await SendAsync(new AgentMessage { Type = AgentMessageType.StopAll }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ShutdownAgentAsync(CancellationToken cancellationToken = default)
    {
        if (IsAgentConnected)
        {
            try
            {
                await SendAsync(new AgentMessage { Type = AgentMessageType.Shutdown }, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Ignore if pipe already closing.
            }
        }

        StopListening();
    }

    public async Task SendPingAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAgentConnected) return;
        await SendAsync(new AgentMessage { Type = AgentMessageType.Ping }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SyncGameWindowsAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAgentConnected || GameWindowsProvider is null) return;
        IReadOnlyList<GameWindowSpec> specs;
        try
        {
            specs = GameWindowsProvider();
        }
        catch
        {
            return;
        }

        await SendAsync(new AgentMessage
        {
            Type = AgentMessageType.SyncGameWindows,
            GameWindows = specs.Where(s => s is { IsEmpty: false }).ToList()
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asks the agent to press <paramref name="shortcut"/> (see <see cref="ChildSessionShortcuts"/>); false when no agent is connected.</summary>
    public async Task<bool> SendShortcutAsync(string shortcut, CancellationToken cancellationToken = default)
    {
        if (!IsAgentConnected) return false;
        await SendAsync(new AgentMessage { Type = AgentMessageType.SendShortcut, Shortcut = shortcut }, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Starts (non-null <paramref name="streamName"/>) or stops the direct view stream; false when no agent is connected.</summary>
    public async Task<bool> SetDirectViewStreamAsync(string? streamName, CancellationToken cancellationToken = default)
    {
        if (!IsAgentConnected) return false;
        await SendAsync(new AgentMessage
        {
            Type = streamName is null ? AgentMessageType.StopStream : AgentMessageType.StartStream,
            StreamName = streamName
        }, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Starts or stops the agent's frame rate reports; false when no agent is connected.</summary>
    public async Task<bool> SetFpsReportAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (!IsAgentConnected) return false;
        await SendAsync(new AgentMessage { Type = AgentMessageType.SetFpsReport, Enabled = enabled }, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private long _pendingMouseX;
    private long _pendingMouseY;
    private int _mouseSendRunning;

    /// <summary>
    /// Queues a relative mouse move for the agent (game mouse mode). Never blocks: moves queued while one is being
    /// written are added up and sent as one, so a slow pipe cannot build a backlog. Dropped when no agent is connected.
    /// </summary>
    public void QueueMouseMove(int deltaX, int deltaY)
    {
        if (!IsAgentConnected || (deltaX == 0 && deltaY == 0)) return;
        Interlocked.Add(ref _pendingMouseX, deltaX);
        Interlocked.Add(ref _pendingMouseY, deltaY);
        if (Interlocked.Exchange(ref _mouseSendRunning, 1) == 0)
            _ = Task.Run(SendQueuedMouseMovesAsync);
    }

    private async Task SendQueuedMouseMovesAsync()
    {
        try
        {
            while (true)
            {
                var x = Interlocked.Exchange(ref _pendingMouseX, 0);
                var y = Interlocked.Exchange(ref _pendingMouseY, 0);
                if (x == 0 && y == 0)
                {
                    Volatile.Write(ref _mouseSendRunning, 0);
                    // A move queued between the read and the reset would otherwise wait for the next one.
                    if ((Interlocked.Read(ref _pendingMouseX) == 0 && Interlocked.Read(ref _pendingMouseY) == 0)
                        || Interlocked.Exchange(ref _mouseSendRunning, 1) != 0)
                        return;
                    continue;
                }

                if (!IsAgentConnected) break;
                await SendAsync(new AgentMessage
                {
                    Type = AgentMessageType.MouseMove,
                    MouseDeltaX = (int)Math.Clamp(x, int.MinValue, int.MaxValue),
                    MouseDeltaY = (int)Math.Clamp(y, int.MinValue, int.MaxValue)
                }, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
            // The pipe closed; the moves are dropped.
        }

        Interlocked.Exchange(ref _pendingMouseX, 0);
        Interlocked.Exchange(ref _pendingMouseY, 0);
        Volatile.Write(ref _mouseSendRunning, 0);
    }

    private async Task SendAsync(AgentMessage message, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_writer is null || !IsAgentConnected)
                throw new InvalidOperationException("Child Session agent pipe is not connected.");

            await _writer.WriteLineAsync(message.SerializeLine().AsMemory(), cancellationToken).ConfigureAwait(false);
            await _writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task AcceptAndReadLoopAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        try
        {
            await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            _reader = new StreamReader(server, new UTF8Encoding(false), leaveOpen: true);
            _writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = false };

            _logs.LogInfo("child-session", "子会话运行代理已通过命名管道建立连接。", "子会话管道");
            _connectedTcs?.TrySetResult(true);
            AgentConnectionChanged?.Invoke(true);

            await SendPingAsync(ct).ConfigureAwait(false);
            await SyncGameWindowsAsync(ct).ConfigureAwait(false);

            while (!ct.IsCancellationRequested && server.IsConnected)
            {
                var line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                var msg = AgentMessage.DeserializeLine(line);
                if (msg is null)
                    continue;

                HandleIncomingMessage(msg);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }
        catch (Exception ex)
        {
            _logs.LogWarning("child-session", $"Child pipe disconnected: {ex.Message}", "ChildPipe");
        }
        finally
        {
            _connectedTcs?.TrySetResult(false);
            _officialLauncherSupport.TrySetResult(false);
            AgentPid = null;
            AgentSessionId = null;

            foreach (var kv in _pendingRuns)
            {
                if (_pendingRuns.TryRemove(kv.Key, out var tcs))
                {
                    tcs.Complete(new ScriptRunResult(kv.Key, -1, WasCancelled: true, ErrorMessage: "Child Session agent disconnected."));
                }
            }

            AgentConnectionChanged?.Invoke(false);
        }
    }

    private void HandleIncomingMessage(AgentMessage msg)
    {
        switch (msg.Type)
        {
            case AgentMessageType.Pong:
                _officialLauncherSupport.TrySetResult(msg.SupportsOfficialLauncher == true);
                var isFirstPong = AgentPid is null;
                AgentPid = msg.AgentPid;
                AgentSessionId = msg.SessionId;
                if (isFirstPong)
                {
                    _logs.LogInfo("child-session", $"代理就绪（PID={msg.AgentPid}, 会话={msg.SessionId}, 管理员={(msg.IsElevated ? "是" : "否")}, 账户={msg.AccountName ?? "未知"}）。", "子会话代理");
                    if (msg.IsServiceAccount)
                        _logs.LogWarning("child-session", $"子会话代理正以服务账户 {msg.AccountName} 运行，而不是当前用户；脚本可能使用错误的用户配置，请断开并重新连接子会话。", "子会话代理");
                    else if (!msg.IsElevated)
                        _logs.LogWarning("child-session", "子会话代理没有管理员权限，需要管理员权限的脚本将无法启动。", "子会话代理");
                }
                break;

            case AgentMessageType.SessionGpu:
                if (!string.IsNullOrWhiteSpace(msg.GpuName))
                    SessionGpuReported?.Invoke(msg.GpuName);
                break;

            case AgentMessageType.SessionCursor:
                SessionCursorReported?.Invoke(msg.Enabled ?? true);
                break;

            case AgentMessageType.GameGpu:
                GameGpuReported?.Invoke(string.IsNullOrWhiteSpace(msg.GpuName) ? null : msg.GpuName);
                break;

            case AgentMessageType.SessionFps:
                if (msg.FrameRate is { } fps)
                    SessionFpsReported?.Invoke(fps);
                break;

            case AgentMessageType.Log:
                _logs.Log(
                    msg.ScriptId ?? "child-session",
                    msg.LogLevel,
                    msg.LogSource ?? "ChildAgent",
                    msg.Message ?? string.Empty);
                break;

            case AgentMessageType.ScriptStarted:
                if (msg.ScriptId is not null && _pendingRuns.TryGetValue(msg.ScriptId, out var pending))
                {
                    pending.Started = true;
                    pending.StartedAt = msg.AssistantStartedAt;
                    if (msg.AssistantStartedAt is { } at) pending.AssistantStarted?.Invoke(at);
                }
                if (msg.ScriptId is not null && _captures.TryGetValue(msg.ScriptId, out var started))
                    started.OnStarted?.Invoke();
                _logs.LogInfo(msg.ScriptId ?? "child-session", msg.Message ?? "Started in Child Session.", "ChildAgent");
                break;

            case AgentMessageType.ScriptExited:
                if (!string.IsNullOrWhiteSpace(msg.ScriptId) &&
                    _pendingRuns.TryRemove(msg.ScriptId, out var tcs))
                {
                    tcs.Complete(new ScriptRunResult(msg.ScriptId, msg.ExitCode, msg.WasCancelled, msg.Message)
                    {
                        ClientIdle = msg.ClientIdle == true,
                        IdleAfterFailure = msg.IdleAfterFailure == true,
                        RequestClose = msg.RequestId is { } ticket
                            ? token => CloseClaimedClientAsync(msg.ScriptId, ticket, token) : null
                    });
                }
                break;

            case AgentMessageType.ClientCloseResult:
                if (msg.RequestId != null && _pendingClose.TryGetValue(msg.RequestId, out var response))
                    response.TrySetResult(msg.Message ?? "未确认游戏窗口关闭。");
                break;

            case AgentMessageType.Frame:
                if (!string.IsNullOrWhiteSpace(msg.ScriptId) &&
                    _captures.TryGetValue(msg.ScriptId, out var capture) &&
                    !string.IsNullOrWhiteSpace(msg.FrameFile) && !string.IsNullOrWhiteSpace(msg.FrameKind))
                {
                    capture.OnFrame?.Invoke(new RunFrame(
                        msg.FrameSequence,
                        msg.FrameTime ?? DateTimeOffset.Now,
                        msg.FrameKind,
                        msg.FrameFile,
                        msg.FrameWidth,
                        msg.FrameHeight,
                        msg.FrameChange,
                        msg.FrameTitle));
                }
                break;

            case AgentMessageType.Error:
                _logs.LogError(msg.ScriptId ?? "child-session", msg.Message ?? "Unknown agent error.", "ChildAgent");
                if (!string.IsNullOrWhiteSpace(msg.ScriptId) &&
                    _pendingRuns.TryRemove(msg.ScriptId, out var errTcs))
                {
                    errTcs.Complete(new ScriptRunResult(msg.ScriptId, -1, false, msg.Message));
                }
                break;
        }
    }

    public void StopListening()
    {
        _officialLauncherSupport.TrySetResult(false);
        try { _sessionCts?.Cancel(); } catch { }
        try { _writer?.Dispose(); } catch { }
        try { _reader?.Dispose(); } catch { }
        try { _server?.Dispose(); } catch { }
        try { _sessionCts?.Dispose(); } catch { }

        _writer = null;
        _reader = null;
        _server = null;
        _sessionCts = null;
        AgentPid = null;
        AgentSessionId = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopListening();
        _writeLock.Dispose();
    }
}

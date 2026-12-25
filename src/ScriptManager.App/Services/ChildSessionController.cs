using System.Diagnostics;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.App.Services;

public sealed class ChildSessionController : IChildSessionController, IDisposable
{
    /// <summary>How long the agent may take to connect back over the named pipe after its launch was queued.</summary>
    private static readonly TimeSpan AgentConnectTimeout = TimeSpan.FromSeconds(60);

    private readonly AppPaths _paths;
    private readonly LogHubService _logs;
    private readonly ChildSessionEnvironmentService _envService;
    private readonly RdpChildSessionHost _rdpHost;
    private readonly ChildSessionPipeHost _pipeHost;
    private readonly Func<(int Width, int Height, bool MatchPrimary)> _resolutionProvider;
    private readonly Func<IReadOnlyCollection<string>> _blockedTasksProvider;
    private readonly OwnedChildSessionTracker _ownedSessionTracker;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private StartupAppsLogonGuard? _startupGuard;
    private MuMuRemoteServicePause? _mumuPause;
    private int? _termServicePidAtConnect;
    private CancellationTokenSource? _reconnectCts;

    private bool _disposed;

    public ChildSessionConnectionState ConnectionState => _rdpHost.State;
    public bool IsAgentConnected => _pipeHost.IsAgentConnected;

    /// <summary>
    /// Asks the user to allow passwordless sign-in when a run's connection is refused because the account
    /// has no password; true when the policy was lifted and connecting should be retried.
    /// </summary>
    public Func<Task<bool>>? BlankPasswordConsentHandler { get; set; }

    /// <summary>Checks whether to risk closing a running emulator at a fresh Windows logon.</summary>
    public Func<Task<bool>>? UuLogonConsentHandler { get; set; }
    public bool IsAutomaticQueue { get; set; }

    public event Action<ChildSessionConnectionState, string>? StateChanged;
    public event Action<bool>? PreviewVisibilityChanged;
    public event Action<bool>? AgentConnectionChanged;

    public ChildSessionController(
        AppPaths paths,
        LogHubService logs,
        ChildSessionEnvironmentService envService,
        RdpChildSessionHost rdpHost,
        ChildSessionPipeHost pipeHost,
        Func<(int Width, int Height, bool MatchPrimary)> resolutionProvider,
        Func<IReadOnlyCollection<string>> blockedTasksProvider)
    {
        _paths = paths;
        _logs = logs;
        _envService = envService;
        _rdpHost = rdpHost;
        _pipeHost = pipeHost;
        _resolutionProvider = resolutionProvider;
        _blockedTasksProvider = blockedTasksProvider;
        _ownedSessionTracker = new OwnedChildSessionTracker(Path.Combine(_paths.BaseDirectory, "owned-child-sessions.json"));

        // A previous run may have crashed while startup apps were suppressed or while a child session was open.
        if (!StartupAppsLogonGuard.RestorePending())
            _logs.LogWarning("child-session", "部分开机启动项或计划任务未能恢复，将在下次启动时重试。", "子会话");
        MuMuRemoteServicePause.RestorePending(msg => _logs.LogInfo("child-session", msg, "子会话"));

        _rdpHost.StateChanged += (state, msg) =>
        {
            _logs.LogInfo("child-session", msg, "子会话RDP");
            StateChanged?.Invoke(state, msg);
            OnRdpStateChanged(state);
        };

        _rdpHost.PreviewVisibilityChanged += visible => PreviewVisibilityChanged?.Invoke(visible);
        _rdpHost.ShortcutRequested += shortcut => _ = SendShortcutAsync(shortcut);
        _rdpHost.GameMouseMoved += (dx, dy) => _pipeHost.QueueMouseMove(dx, dy);
        _rdpHost.DirectViewStreamChanged += name => _ = SetDirectViewStreamAsync(name);
        _rdpHost.FpsDisplayChanged += enabled => _ = SetFpsReportAsync(enabled);
        _pipeHost.SessionFpsReported += fps => _rdpHost.ShowSessionFps(fps);
        _pipeHost.SessionGpuReported += name => _rdpHost.ShowSessionGpu(name);
        _pipeHost.GameGpuReported += name => _rdpHost.ShowGameGpu(name);
        _pipeHost.SessionCursorReported += visible => _rdpHost.SetSessionCursorVisible(visible);
        _rdpHost.SetGameMouseAgentReady(_pipeHost.IsAgentConnected);
        _pipeHost.AgentConnectionChanged += connected =>
        {
            _rdpHost.SetGameMouseAgentReady(connected);
            AgentConnectionChanged?.Invoke(connected);
        };
    }

    /// <summary>Presses a preview title-bar shortcut inside the Child Session through the agent. Never throws.</summary>
    private async Task SendShortcutAsync(string shortcut)
    {
        try
        {
            if (!await _pipeHost.SendShortcutAsync(shortcut).ConfigureAwait(false))
                _logs.LogWarning("child-session", "子会话代理未连接，无法发送快捷键。", "子会话");
        }
        catch (Exception ex)
        {
            _logs.LogWarning("child-session", $"发送子会话快捷键失败：{ex.Message}", "子会话");
        }
    }

    /// <summary>Starts or stops the agent's frame rate reports for the preview's FPS display. Never throws.</summary>
    private async Task SetFpsReportAsync(bool enabled)
    {
        try
        {
            if (!await _pipeHost.SetFpsReportAsync(enabled).ConfigureAwait(false) && enabled)
                _logs.LogWarning("child-session", "子会话代理未连接，无法显示帧率。", "子会话");
        }
        catch (Exception ex)
        {
            _logs.LogWarning("child-session", $"切换帧率显示失败：{ex.Message}", "子会话");
        }
    }

    /// <summary>Starts or stops the agent's direct view stream. Never throws.</summary>
    private async Task SetDirectViewStreamAsync(string? streamName)
    {
        try
        {
            if (!await _pipeHost.SetDirectViewStreamAsync(streamName).ConfigureAwait(false))
                _logs.LogWarning("child-session", "子会话代理未连接，无法切换直连画面。", "子会话");
        }
        catch (Exception ex)
        {
            _logs.LogWarning("child-session", $"切换直连画面失败：{ex.Message}", "子会话");
        }
    }

    public ChildSessionEnvironmentStatus CheckEnvironment()
        => _envService.CheckEnvironment(_pipeHost.IsAgentConnected);

    public async Task<(bool Success, string Message)> RepairEnvironmentAsync(CancellationToken cancellationToken = default)
    {
        var systemSupport = ChildSessionEnvironmentService.CheckSystemSupport();
        if (!systemSupport.IsSupported)
        {
            var unsupportedMsg = Loc.Format("Child_UnsupportedAlertMessage", systemSupport.OsDisplayName);
            _logs.LogWarning("child-session", unsupportedMsg, "环境修复");
            return (false, unsupportedMsg);
        }

        var currentExe = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName
            ?? throw new InvalidOperationException("无法获取当前程序路径。");

        _logs.LogInfo("child-session", "开始修复 Windows 子会话环境...", "环境修复");
        var result = await _envService.RepairWithElevationAsync(currentExe, cancellationToken).ConfigureAwait(false);
        if (result.Success)
            _logs.LogInfo("child-session", result.Message, "环境修复");
        else
            _logs.LogError("child-session", result.Message, "环境修复");

        return result;
    }

    /// <summary>
    /// Notes the Remote Desktop service's process when the session connects. When the connection then drops
    /// because that service crashed (Windows restarts it after about a minute), the Child Session and the agent
    /// are still alive: reconnect to them once the service is back.
    /// </summary>
    private void OnRdpStateChanged(ChildSessionConnectionState state)
    {
        if (state == ChildSessionConnectionState.Connected)
        {
            _termServicePidAtConnect = ChildSessionEnvironmentService.GetTermServiceProcessId();
            return;
        }

        if (state != ChildSessionConnectionState.Disconnected || _rdpHost.LastDisconnectReason is null || _disposed)
            return;

        var pidAtConnect = _termServicePidAtConnect;
        _termServicePidAtConnect = null;
        if (pidAtConnect is not > 0)
            return;

        var cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _reconnectCts, cts)?.Cancel();
        var showPreview = _rdpHost.WasPreviewVisibleAtDisconnect;
        _ = Task.Run(async () =>
        {
            // The disconnect can arrive before Windows has noticed the service process died, so look for a few seconds.
            for (var i = 0; i < 20; i++)
            {
                if (ChildSessionEnvironmentService.IsTermServiceRestart(pidAtConnect, ChildSessionEnvironmentService.GetTermServiceProcessId())
                    || HasProcessExited(pidAtConnect.Value))
                {
                    await ReconnectAfterServiceRestartAsync(pidAtConnect.Value, showPreview, cts.Token).ConfigureAwait(false);
                    return;
                }
                try { await Task.Delay(250, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        });
    }

    private static bool HasProcessExited(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true; // no such process
        }
        catch
        {
            return false;
        }
    }

    private async Task ReconnectAfterServiceRestartAsync(int crashedPid, bool showPreview, CancellationToken ct)
    {
        var waiting = Loc.Get("Child_RdpServiceRestartWaiting");
        _logs.LogWarning("child-session", waiting, "子会话");
        StateChanged?.Invoke(ChildSessionConnectionState.Disconnected, waiting);

        try
        {
            // Windows restarts the service 60 s after a crash by default, but not after every kind of failure:
            // start it ourselves once it has been stopped for a few seconds.
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(3);
            var startAfter = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
            var startAttempted = false;
            while (ChildSessionEnvironmentService.GetTermServiceProcessId() is not { } pid || pid == 0 || pid == crashedPid)
            {
                if (DateTimeOffset.UtcNow > deadline)
                    throw new TimeoutException(Loc.Get("Child_RdpServiceRestartTimeout"));
                if (!startAttempted && DateTimeOffset.UtcNow > startAfter && ChildSessionEnvironmentService.GetTermServiceProcessId() == 0)
                {
                    startAttempted = true;
                    try
                    {
                        using var service = new System.ServiceProcess.ServiceController("TermService");
                        if (service.Status == System.ServiceProcess.ServiceControllerStatus.Stopped)
                        {
                            service.Start();
                            _logs.LogInfo("child-session", "远程桌面服务已停止，已尝试重新启动该服务。", "子会话");
                        }
                    }
                    catch (Exception ex)
                    {
                        _logs.LogWarning("child-session", $"启动远程桌面服务失败：{ex.Message}", "子会话");
                    }
                }
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }

            Exception? lastError = null;
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                // Give the restarted service a moment to open its listener.
                await Task.Delay(TimeSpan.FromSeconds(attempt == 1 ? 3 : 10), ct).ConfigureAwait(false);
                try
                {
                    await ReconnectAsync(showPreview, ct).ConfigureAwait(false);
                    var done = Loc.Get("Child_RdpServiceReconnected");
                    _logs.LogInfo("child-session", done, "子会话");
                    StateChanged?.Invoke(_rdpHost.State, done);
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    lastError = ex;
                    _logs.LogWarning("child-session", $"重新连接子会话失败（第 {attempt} 次）：{ex.Message}", "子会话");
                }
            }
            throw lastError!;
        }
        catch (OperationCanceledException)
        {
            // The user connected or disconnected in the meantime.
        }
        catch (Exception ex)
        {
            var failed = Loc.Format("Child_RdpServiceReconnectFailed", ex.Message);
            _logs.LogWarning("child-session", failed, "子会话");
            StateChanged?.Invoke(_rdpHost.State, failed);
        }
    }

    /// <summary>Reconnects the view to the surviving session; a full connect when the agent is gone too.</summary>
    private async Task ReconnectAsync(bool showPreview, CancellationToken ct)
    {
        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_rdpHost.State == ChildSessionConnectionState.Connected)
                return;

            if (!_pipeHost.IsAgentConnected || ChildSessionEnvironmentService.TryGetChildSessionId() is null)
            {
                await ConnectInternalAsync(showPreview, ct).ConfigureAwait(false);
                return;
            }

            // The agent still runs in the session, and so do its scripts: only the Remote Desktop view is reconnected.
            var (width, height, matchPrimary) = _resolutionProvider();
            var credential = await _rdpHost.EnsureLoopbackCredentialAsync(ct).ConfigureAwait(false);
            await _rdpHost.ConnectAsync(width, height, matchPrimary, showPreview, ct, credential).ConfigureAwait(false);
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
            while (_rdpHost.State != ChildSessionConnectionState.Connected)
            {
                if (_rdpHost.State is ChildSessionConnectionState.Disconnected or ChildSessionConnectionState.Error)
                    throw new InvalidOperationException(DescribeConnectFailure());
                if (DateTimeOffset.UtcNow > deadline)
                    throw new TimeoutException("RDP 子会话重新连接超时。");
                await Task.Delay(400, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void CancelPendingReconnect() => Interlocked.Exchange(ref _reconnectCts, null)?.Cancel();

    public async Task ConnectAsync(bool showPreview = false, CancellationToken cancellationToken = default)
    {
        CancelPendingReconnect();
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ConnectInternalAsync(showPreview, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task EnsureConnectedWithAgentAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_rdpHost.State == ChildSessionConnectionState.Connected && _pipeHost.IsAgentConnected)
            {
                return;
            }

            try
            {
                await ConnectInternalAsync(showPreview: false, cancellationToken).ConfigureAwait(false);
            }
            catch (BlankPasswordBlockedException) when (!IsAutomaticQueue && BlankPasswordConsentHandler is not null)
            {
                // Only an interactive run can ask for permission to change the logon policy.
                if (!await BlankPasswordConsentHandler().ConfigureAwait(false))
                    throw;
                await ConnectInternalAsync(showPreview: false, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task ConnectInternalAsync(bool showPreview, CancellationToken cancellationToken)
    {
        if (_rdpHost.State == ChildSessionConnectionState.Connected && _pipeHost.IsAgentConnected)
        {
            if (showPreview) _rdpHost.SetPreviewVisible(true);
            return;
        }

        var env = _envService.CheckEnvironment(_pipeHost.IsAgentConnected);
        if (!env.IsSystemVersionSupported)
        {
            throw new InvalidOperationException(
                Loc.Format("Child_UnsupportedAlertMessage", env.SystemVersionDisplay));
        }

        if (!env.IsReady)
        {
            throw new InvalidOperationException(
                Loc.Get("Child_EnvNotReadyToRun") +
                string.Join(" ", env.DiagnosticMessages));
        }

        // Finish cleanup before opening a new pipe or RDP connection. A failed cleanup
        // must not enter the connection catch block and log the same session off twice.
        var blocked = await CleanupOrphanedSessionsAsync(cancellationToken).ConfigureAwait(false);
        if (blocked.HasValue)
            throw new InvalidOperationException($"无法注销残留的子会话 #{blocked.Value}。请保存工作并重启 Windows 后重试。");

        try
        {
            EnsureVideoEncodingPolicies();

            var pipeName = $"OKManager.ChildAgent.{Guid.NewGuid():N}";
            _pipeHost.StartListening(pipeName);

            var (width, height, matchPrimary) = _resolutionProvider();
            uint? childSessionId = null;

            // Obtain loopback credentials first (from Windows Credential Manager or native
            // locked-username prompt with no timeout) before suppressing startup apps.
            var credential = await _rdpHost.EnsureLoopbackCredentialAsync(cancellationToken).ConfigureAwait(false);

            // The guard below is account-wide: right after Windows starts it would also stop the main desktop's
            // startup apps, which Explorer launches only during the first minutes (#48). Let them start first.
            var startupWait = StartupAppsLogonGuard.TimeUntilMainDesktopStartupDone(
                StartupAppsLogonGuard.GetMainDesktopStartedAt(), DateTime.Now);
            if (startupWait > TimeSpan.Zero)
            {
                _logs.LogInfo("child-session",
                    $"Windows 刚启动，等待 {Math.Ceiling(startupWait.TotalSeconds):0} 秒让主桌面的开机启动项先运行，再登录子会话。", "子会话");
                await Task.Delay(startupWait, cancellationToken).ConfigureAwait(false);
            }

            // Check after the startup delay: UU may have started while we were waiting.
            // Reconnecting a surviving session does not sign the user in again.
            cancellationToken.ThrowIfCancellationRequested();
            var allowLogon = await MuMuChildSessionCheck.AllowUuLogonAsync(
                ChildSessionEnvironmentService.TryGetChildSessionId().HasValue, IsAutomaticQueue, UuLogonConsentHandler,
                (client, service) => _logs.LogInfo("child-session",
                    $"MuMu 正在运行，登录前 GameViewer={client}, GameViewerService={service}", "子会话")).ConfigureAwait(false);
            if (!allowLogon)
            {
                var reason = Loc.Get("Child_UuLogonSkipped");
                _logs.LogWarning("child-session", reason, "子会话");
                if (IsAutomaticQueue)
                    _ = SystemToastService.ShowAsync(Loc.Get("Child_MuMuWarnTitle"), reason);
                throw new OperationCanceledException(reason);
            }
            cancellationToken.ThrowIfCancellationRequested();

            // Suppress startup apps (Run keys and Startup folders) while the child session's explorer.exe
            // initializes. The guard restores the settings itself after HoldDuration or on disconnect/exit.
            _startupGuard?.Dispose();
            _startupGuard = new StartupAppsLogonGuard(GetTasksToBlock());
            if (_startupGuard.FailedTasks.Count > 0)
                _logs.LogWarning("child-session", $"未能临时禁用计划任务: {string.Join(", ", _startupGuard.FailedTasks)}", "子会话");

            // MuMu shuts its running emulators down when a session logs on, unless its remote service is
            // paused for the logon (#14). Resumed once the agent is up, or when connecting fails.
            _mumuPause?.Dispose();
            _mumuPause = MuMuRemoteServicePause.PauseIfNeeded(
                msg => _logs.LogInfo("child-session", msg, "子会话"),
                msg => _logs.LogWarning("child-session", msg, "子会话"));

            await _rdpHost.ConnectAsync(width, height, matchPrimary, showPreview, cancellationToken, credential).ConfigureAwait(false);

            // Wait until the child session is ready (no timeout while waiting on user authentication/login).
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                childSessionId = ChildSessionEnvironmentService.TryGetChildSessionId();
                if (childSessionId.HasValue && _rdpHost.State == ChildSessionConnectionState.Connected)
                {
                    _ownedSessionTracker.RecordSession(childSessionId.Value);
                    break;
                }

                if (_rdpHost.State is ChildSessionConnectionState.Disconnected or ChildSessionConnectionState.Error)
                {
                    throw new InvalidOperationException(DescribeConnectFailure());
                }

                await Task.Delay(400, cancellationToken).ConfigureAwait(false);
            }

            // Wait until the child session desktop has completed logon (OnLoginComplete) before
            // launching the agent or dispatching scripts. Starting GUI launchers before the
            // user profile and interactive desktop finish initializing can leave them hung.
            var desktopDeadline = DateTimeOffset.UtcNow.AddSeconds(15);
            while (!_rdpHost.IsDesktopReady && DateTimeOffset.UtcNow < desktopDeadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_rdpHost.State is ChildSessionConnectionState.Disconnected or ChildSessionConnectionState.Error)
                {
                    throw new InvalidOperationException("RDP 子会话连接已中断或认证失败，请重试。");
                }

                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }

            if (!_rdpHost.IsDesktopReady)
            {
                _logs.LogWarning("child-session", $"等待子会话 #{childSessionId.Value} 桌面就绪超时，继续尝试启动子会话代理。", "子会话");
            }

            _logs.LogInfo("child-session", $"正在尝试为子会话 #{childSessionId.Value} 启动代理...", "子会话");

            var currentExe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
            var launchDeadline = DateTimeOffset.UtcNow.AddSeconds(15);
            await using var launchTask = new ChildSessionProcessLauncher.AgentLaunchTask();
            (bool Success, string Message) launchResult = (false, "尚未尝试启动。");

            while (DateTimeOffset.UtcNow < launchDeadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                launchResult = await ChildSessionProcessLauncher.LaunchWithElevationFallbackAsync(
                    childSessionId.Value,
                    _paths.AgentExecutablePath,
                    pipeName,
                    currentExe,
                    launchTask,
                    cancellationToken).ConfigureAwait(false);

                if (launchResult.Success)
                    break;

                if (!launchResult.Message.Contains("尚未找到交互式桌面进程", StringComparison.OrdinalIgnoreCase))
                    break;

                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }

            if (!launchResult.Success)
            {
                _logs.LogWarning("child-session", launchResult.Message, "子会话");
                throw new InvalidOperationException(launchResult.Message);
            }

            _logs.LogInfo("child-session", launchResult.Message, "子会话");

            // The one-shot SYSTEM task only queues the agent launch; on a busy machine the agent process
            // itself can start 20+ seconds later, so give it time (the wait returns as soon as it connects).
            var waitSeconds = (int)AgentConnectTimeout.TotalSeconds;
            _logs.LogInfo("child-session", $"正在等待子会话代理通过命名管道连接（最长 {waitSeconds} 秒）...", "子会话");
            using var agentWait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            void OnStateChanged(ChildSessionConnectionState state, string _)
            {
                if (state is ChildSessionConnectionState.Disconnected or ChildSessionConnectionState.Error)
                {
                    try { agentWait.Cancel(); }
                    catch (ObjectDisposedException) { } // The RDP thread captured this handler just before unsubscribe.
                }
            }

            _rdpHost.StateChanged += OnStateChanged;
            try
            {
                if (_rdpHost.State is ChildSessionConnectionState.Disconnected or ChildSessionConnectionState.Error)
                    throw new InvalidOperationException(DescribeConnectFailure());
                var connection = _pipeHost.WaitForAgentAsync(AgentConnectTimeout, agentWait.Token);
                var connected = await launchTask.WaitAsync(
                    connection,
                    agentWait.Token,
                    msg => _logs.LogWarning("child-session", msg, "子会话")).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (agentWait.IsCancellationRequested)
                    throw new InvalidOperationException($"子会话 #{childSessionId.Value} 在代理连接前已断开。");
                if (!connected)
                {
                    if (!_rdpHost.IsDesktopReady)
                        throw new TimeoutException($"子会话 #{childSessionId.Value} 桌面登录未完成，代理未连接。");
                    throw new TimeoutException($"子会话代理未在 {waitSeconds} 秒内通过命名管道连接回主程序。");
                }
            }
            finally
            {
                _rdpHost.StateChanged -= OnStateChanged;
                agentWait.Cancel();
            }

            ResumeMuMuRemoteService();
        }
        catch
        {
            await DisconnectInternalAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task DisconnectAsync()
    {
        CancelPendingReconnect();
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisconnectInternalAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void ResumeMuMuRemoteService()
    {
        _mumuPause?.Dispose();
        _mumuPause = null;
    }

    private async Task<uint?> DisconnectInternalAsync(uint? expectedSessionId = null)
    {
        var childSessionId = _pipeHost.AgentSessionId ?? ChildSessionEnvironmentService.TryGetChildSessionId();
        if (expectedSessionId.HasValue && childSessionId != expectedSessionId)
            return null;

        _startupGuard?.Dispose();
        _startupGuard = null;
        ResumeMuMuRemoteService();

        var hasActiveConnection = _pipeHost.IsAgentConnected
            || _rdpHost.State is ChildSessionConnectionState.Connected or ChildSessionConnectionState.Connecting
            || childSessionId.HasValue;

        if (!hasActiveConnection)
        {
            _pipeHost.StopListening();
            return null;
        }

        _logs.LogInfo("child-session", "正在断开子会话并关闭运行代理...", "子会话");
        await _pipeHost.ShutdownAgentAsync().ConfigureAwait(false);
        await _rdpHost.DisconnectAsync().ConfigureAwait(false);

        if (childSessionId is not uint id || !await LogoffAndVerifyAsync(id).ConfigureAwait(false))
            return null;

        _ownedSessionTracker.ClearSession(id);
        return id;
    }

    private async Task<bool> LogoffAndVerifyAsync(uint sessionId, CancellationToken cancellationToken = default)
    {
        // The agent may also sign out on exit. Verify the result even if Windows rejected our request.
        if (!ChildSessionEnvironmentService.TryLogoffSession(sessionId, wait: false))
            _logs.LogWarning("child-session", $"Windows 未接受子会话 #{sessionId} 的注销请求，正在检查会话状态。", "子会话");

        if (!await ChildSessionEnvironmentService.WaitForSessionExitAsync(sessionId, cancellationToken).ConfigureAwait(false))
        {
            _logs.LogWarning("child-session", $"无法确认子会话 #{sessionId} 已注销。若持续无法连接，请保存工作并重启 Windows。", "子会话");
            return false;
        }

        _logs.LogInfo("child-session", $"子会话 #{sessionId} 已注销。", "子会话");
        return true;
    }

    public IReadOnlyList<UserSessionInfo> EnumerateOtherUserSessions()
        => ChildSessionEnvironmentService.EnumerateOtherCurrentUserSessions();

    public async Task<(int LoggedOffCount, int FailedCount, IReadOnlyList<uint> LoggedOffIds)> LogoffOtherUserSessionsAsync(
        IEnumerable<uint> sessionIds,
        CancellationToken cancellationToken = default)
    {
        var targets = sessionIds.Distinct().OrderBy(id => id).ToList();
        if (targets.Count == 0)
            return (0, 0, Array.Empty<uint>());

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var activeOwnedId = _pipeHost.AgentSessionId ?? ChildSessionEnvironmentService.TryGetChildSessionId();
            var loggedOff = new List<uint>();
            var failedCount = 0;
            if (activeOwnedId.HasValue && targets.Remove(activeOwnedId.Value))
            {
                if (await DisconnectInternalAsync(activeOwnedId.Value).ConfigureAwait(false) == activeOwnedId.Value)
                    loggedOff.Add(activeOwnedId.Value);
                else
                    failedCount++;
            }

            foreach (var sessionId in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await LogoffAndVerifyAsync(sessionId, cancellationToken).ConfigureAwait(false))
                {
                    _ownedSessionTracker.ClearSession(sessionId);
                    loggedOff.Add(sessionId);
                }
                else
                    failedCount++;
            }

            return (loggedOff.Count, failedCount, loggedOff);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task CleanupOnStartupAsync()
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await CleanupOrphanedSessionsAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logs.LogWarning("child-session", $"启动时清理残留子会话失败：{ex.Message}", "子会话");
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task<uint?> CleanupOrphanedSessionsAsync(CancellationToken cancellationToken)
    {
        var childId = ChildSessionEnvironmentService.TryGetChildSessionId();
        var live = _pipeHost.IsAgentConnected || _rdpHost.State is ChildSessionConnectionState.Connected or ChildSessionConnectionState.Connecting;
        var activeId = live ? _pipeHost.AgentSessionId ?? childId : null;
        if (live && activeId is null)
            return null;

        uint? blocked = null;
        await _ownedSessionTracker.CleanupOrphanedSessionsAsync(
            () => ChildSessionEnvironmentService.TryEnumerateOtherCurrentUserSessions(childId),
            async id =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                _logs.LogInfo("child-session", $"正在自动注销残留的子会话 #{id}。", "子会话");
                var exited = await LogoffAndVerifyAsync(id, cancellationToken).ConfigureAwait(false);
                if (!exited && id == childId)
                    blocked = id;
                return exited;
            }, activeId, childId).ConfigureAwait(false);
        return blocked;
    }

    /// <summary>
    /// The selected tasks that are still eligible. state.json is writable without elevation, so it must not
    /// be able to make this elevated app disable arbitrary (e.g. SYSTEM) tasks.
    /// </summary>
    private IReadOnlyList<string> GetTasksToBlock()
    {
        var selected = _blockedTasksProvider();
        var blockMuMu = MuMuChildSessionCheck.IsMuMuInstanceRunning();
        if (selected.Count == 0 && !blockMuMu) return [];
        try
        {
            var eligible = new LogonTaskService().ListUserLogonTasks();
            var toBlock = new List<string>();
            var autoBlockedMuMu = new List<string>();
            foreach (var task in eligible)
            {
                if (selected.Contains(task.Path, StringComparer.OrdinalIgnoreCase))
                {
                    toBlock.Add(task.Path);
                }
                else if (blockMuMu && MuMuChildSessionCheck.IsMuMuLogonTask(task.Path))
                {
                    toBlock.Add(task.Path);
                    autoBlockedMuMu.Add(task.Path);
                }
            }

            if (autoBlockedMuMu.Count > 0)
            {
                _logs.LogInfo("child-session",
                    $"MuMu 模拟器正在运行：已在子会话登录期间临时屏蔽 MuMu 登录计划任务（{string.Join(", ", autoBlockedMuMu)}）。", "子会话");
            }
            return toBlock;
        }
        catch (Exception ex)
        {
            _logs.LogWarning("child-session", $"读取登录计划任务失败: {ex.Message}", "子会话");
            return [];
        }
    }

    public void SetPreviewVisible(bool visible) => _rdpHost.SetPreviewVisible(visible);

    private string DescribeConnectFailure()
    {
        if (_rdpHost.LastDisconnectReason != RdpChildSessionHost.SocketConnectFailedReason)
            return "RDP 子会话连接已中断或认证失败，请重试。";

        // 516: the client never reached the Remote Desktop service, so it is not a password problem.
        var dll = ChildSessionEnvironmentService.ReadTermServiceDll();
        return dll is not null && !ChildSessionEnvironmentService.IsNativeTermServiceDll(dll, Environment.SystemDirectory)
            ? Loc.Format("Child_DiagTermServiceDllReplaced", dll)
            : Loc.Get("Child_ConnectSocketFailed");
    }

    public bool IsBlankPasswordRemoteLogonAllowed => !RdpChildSessionHost.IsBlankPasswordRemoteLogonBlocked();

    /// <summary>
    /// Turns the LimitBlankPasswordUse policy off or back on. Only called after the user
    /// confirmed it, since allowing blank-password network logons lowers the machine's security.
    /// </summary>
    /// <summary>Frame rate the Child Session runs at: 30 (the Windows default), 60 or 120.</summary>
    public int SessionFrameRate => ChildSessionEnvironmentService.ReadSessionFrameRate();

    /// <summary>Sets the Child Session frame rate (30, 60 or 120); it applies from the next Child Session logon.</summary>
    public (bool Success, string Message) SetSessionFrameRate(int fps)
    {
        try
        {
            ChildSessionEnvironmentService.SetSessionFrameRate(fps);
            EnsureVideoEncodingPolicies();
            var msg = Loc.Format("Child_FrameRateSetLog", fps);
            _logs.LogInfo("child-session", msg, "子会话");
            return (true, msg);
        }
        catch (Exception ex)
        {
            var msg = Loc.Format("Child_FrameRateFailed", ex.Message);
            _logs.LogError("child-session", msg, "子会话");
            return (false, msg);
        }
    }

    /// <summary>
    /// Turns on GPU video encoding at high image quality for the Child Session before it logs on, so its
    /// picture does not depend on the user having run One-Click Repair. Skipped when not elevated.
    /// </summary>
    private void EnsureVideoEncodingPolicies()
    {
        if (!ChildSessionEnvironmentService.IsAdministrator())
            return;
        try
        {
            var changed = ChildSessionEnvironmentService.EnsureRdpVideoEncodingPolicies();
            if (changed.Count > 0)
                _logs.LogInfo("child-session", Loc.Format("Child_VideoEncodingSetLog", string.Join(", ", changed)), "子会话");
        }
        catch (Exception ex)
        {
            _logs.LogWarning("child-session", Loc.Format("Child_VideoEncodingFailed", ex.Message), "子会话");
        }
    }

    public (bool Success, string Message) SetBlankPasswordRemoteLogonAllowed(bool allowed)
    {
        try
        {
            RdpChildSessionHost.SetBlankPasswordRemoteLogonAllowed(allowed);
            var msg = Loc.Get(allowed ? "Child_BlankPasswordAllowedLog" : "Child_BlankPasswordRestoredLog");
            if (allowed)
                _logs.LogWarning("child-session", msg, "子会话");
            else
                _logs.LogInfo("child-session", msg, "子会话");
            return (true, msg);
        }
        catch (Exception ex)
        {
            var msg = Loc.Format("Child_BlankPasswordPolicyFailed", ex.Message);
            _logs.LogError("child-session", msg, "子会话");
            return (false, msg);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelPendingReconnect();
        _startupGuard?.Dispose();
        _startupGuard = null;
        ResumeMuMuRemoteService();
        _pipeHost.Dispose();
        _rdpHost.Dispose();
        _lifecycleLock.Dispose();
    }
}

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Agent;

/// <summary>
/// Lightweight runner agent executed inside the Windows Child Session.
/// Connects back to the main OK-Manager app via a local Named Pipe, launches scripts
/// attached to Windows Job Objects (JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE), streams live
/// stdout/stderr logs, and cleanly terminates process trees on stop or disconnect.
/// </summary>
internal static class Program
{
    private static readonly ConcurrentDictionary<string, ManagedScriptProcess> ActiveScripts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, (string Ticket, OfficialLauncher.CloseRequest Request)> ClientWindows = new();
    private static readonly SemaphoreSlim WriteLock = new(1, 1);
    private static volatile IReadOnlyList<GameWindowFitRule> _syncedGameWindowRules = Array.Empty<GameWindowFitRule>();
    private static StreamWriter? _writer;
    private static DirectViewStreamer? _directView;
    private static DirectViewStreamer? _fpsCounter;
    private static CancellationTokenSource? _fpsReportCts;

    public static async Task<int> Main(string[] args)
    {
        var pipeName = ParsePipeName(args);
        if (string.IsNullOrWhiteSpace(pipeName))
        {
            return 2;
        }

        // Decided now, while the Remote Desktop service can answer: after that service crashes the session loses its
        // RDP client details and no longer looks like a Child Session, yet it must still be signed out on exit.
        var inChildSession = ChildSessionEnvironmentService.IsCurrentProcessInChildSession();

        using var cts = new CancellationTokenSource();
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

        try
        {
            await client.ConnectAsync(15_000, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            return 3;
        }

        using var reader = new StreamReader(client, new UTF8Encoding(false), leaveOpen: true);
        _writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = false };
        var mouseMoveFailing = false;

        try
        {
            await SendPongAsync(cts.Token).ConfigureAwait(false);
            _ = Task.Run(() => RunSystemAppsDialogDismisserLoopAsync(cts.Token), cts.Token);
            if (inChildSession)
            {
                var sessionFitter = new GameWindowFitter(
                    GetCurrentGameWindowRules,
                    (targetScriptId, message) => _ = SendAsync(new AgentMessage
                    {
                        Type = AgentMessageType.Log,
                        ScriptId = targetScriptId ?? "child-session",
                        LogLevel = LogLevelKind.Info,
                        LogSource = "ChildAgent",
                        Message = message
                    }),
                    fitUnknownOversizedWindows: true)
                {
                    PrepareFullscreen = ChildSessionTaskbar.PrepareFullscreen
                };
                _ = Task.Run(() => sessionFitter.RunAsync(TimeSpan.FromSeconds(2), cts.Token), cts.Token);
                _ = Task.Run(() => ChildSessionTaskbar.RunAsync(
                    TimeSpan.FromSeconds(3),
                    message => _ = SendAsync(new AgentMessage
                    {
                        Type = AgentMessageType.Log,
                        ScriptId = "child-session",
                        LogLevel = LogLevelKind.Info,
                        LogSource = "ChildAgent",
                        Message = message
                    }),
                    cts.Token), cts.Token);
            }

            while (!cts.IsCancellationRequested && client.IsConnected)
            {
                var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
                if (line is null)
                    break;

                var msg = AgentMessage.DeserializeLine(line);
                if (msg is null)
                    continue;

                switch (msg.Type)
                {
                    case AgentMessageType.Ping:
                        await SendPongAsync(cts.Token).ConfigureAwait(false);
                        SendSessionGpu(DirectViewStreamer.GetDisplayAdapterName());
                        if (Interlocked.Exchange(ref _gameGpuWatchStarted, 1) == 0)
                        {
                            _ = Task.Run(() => WatchGameGpuAsync(cts.Token));
                            _ = Task.Run(() => WatchCursorAsync(cts.Token));
                        }
                        break;

                    case AgentMessageType.StartScript:
                        // Register before reading a possible StopScript sent immediately after StartScript.
                        _ = StartScriptAsync(msg, cts.Token);
                        break;

                    case AgentMessageType.CloseClaimedClient:
                        _ = Task.Run(() => CloseClaimedClientAsync(msg, cts.Token), cts.Token);
                        break;

                    case AgentMessageType.StopScript:
                        if (!string.IsNullOrWhiteSpace(msg.ScriptId))
                        {
                            StopScript(msg.ScriptId);
                        }
                        break;

                    case AgentMessageType.StopAll:
                        StopAllScripts();
                        break;

                    case AgentMessageType.CaptureNow:
                        if (!string.IsNullOrWhiteSpace(msg.ScriptId) &&
                            ActiveScripts.TryGetValue(msg.ScriptId, out var capturing))
                        {
                            capturing.Capture?.CaptureNow?.Invoke();
                        }
                        break;

                    case AgentMessageType.SyncGameWindows:
                        UpdateSyncedGameWindows(msg.GameWindows);
                        break;

                    case AgentMessageType.SendShortcut:
                        var shortcutError = KeyboardShortcuts.Press(msg.Shortcut);
                        if (shortcutError is not null)
                        {
                            _ = SendAsync(new AgentMessage
                            {
                                Type = AgentMessageType.Log,
                                ScriptId = "child-session",
                                LogLevel = LogLevelKind.Warning,
                                LogSource = "ChildAgent",
                                Message = shortcutError
                            });
                        }
                        break;

                    case AgentMessageType.MouseMove:
                        var mouseError = RelativeMouse.MoveBy(msg.MouseDeltaX ?? 0, msg.MouseDeltaY ?? 0);
                        // Log only the first failure of a run, not one per move.
                        if (mouseError is not null && !mouseMoveFailing)
                        {
                            _ = SendAsync(new AgentMessage
                            {
                                Type = AgentMessageType.Log,
                                ScriptId = "child-session",
                                LogLevel = LogLevelKind.Warning,
                                LogSource = "ChildAgent",
                                Message = mouseError
                            });
                        }
                        mouseMoveFailing = mouseError is not null;
                        break;

                    case AgentMessageType.StartStream:
                        StopDirectView();
                        if (!string.IsNullOrWhiteSpace(msg.StreamName))
                        {
                            lock (_captureLock) _directViewStreamName = msg.StreamName;
                            StartDirectView(msg.StreamName);
                            UpdateFpsCounter(); // direct view counts the frames now
                        }
                        break;

                    case AgentMessageType.StopStream:
                        StopDirectView();
                        UpdateFpsCounter();
                        break;

                    case AgentMessageType.SetFpsReport:
                        SetFpsReport(msg.Enabled == true, cts.Token);
                        break;

                    case AgentMessageType.Shutdown:
                        StopAllScripts();
                        cts.Cancel();
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Clean exit.
        }
        finally
        {
            SetFpsReport(false, CancellationToken.None);
            StopDirectView();
            StopAllScripts();
            _writer?.Dispose();
            _writer = null;

            // Sign this Child Session out whenever the agent exits: after Shutdown the host signs it out as well,
            // but that fails while the Remote Desktop service is down (e.g. it crashed), and a host that crashed
            // or was killed does not sign it out at all. Either way it must not linger as a disconnected session.
            if (inChildSession)
            {
                ChildSessionEnvironmentService.SignOutCurrentSession();
            }
        }

        return 0;
    }

    private static async Task CloseClaimedClientAsync(AgentMessage message, CancellationToken token)
    {
        // Never accept PID/HWND arguments over the pipe. Only consume the agent's own, single-use ticket.
        var status = "关窗请求已失效，保留现场。";
        if (message.ScriptId is { } id && message.CloseBefore > DateTimeOffset.UtcNow &&
            !ActiveScripts.ContainsKey(id) && ClientWindows.TryGetValue(id, out var owned) &&
            message.RequestId == owned.Ticket && ClientWindows.TryRemove(new(id, owned)))
        {
            try { status = await owned.Request.CloseAsync(token).ConfigureAwait(false); }
            catch (Exception) { status = "未确认原游戏窗口关闭，保留现场。"; }
        }
        await SendAsync(new AgentMessage
        {
            Type = AgentMessageType.ClientCloseResult, ScriptId = message.ScriptId,
            RequestId = message.RequestId, Message = status
        }, token).ConfigureAwait(false);
    }

    internal static async Task StartScriptAsync(AgentMessage request, CancellationToken agentToken,
        Func<CancellationToken, Task<bool>>? waitForDesktop = null, Func<AgentMessage, Task>? send = null)
    {
        send ??= message => SendAsync(message);
        waitForDesktop ??= InteractiveDesktop.WaitAsync;
        var scriptId = request.ScriptId ?? "unknown";
        var executable = request.Executable ?? string.Empty;
        var arguments = request.Arguments ?? string.Empty;
        var workingDir = string.IsNullOrWhiteSpace(request.WorkingDirectory)
            ? Path.GetDirectoryName(executable) ?? Environment.CurrentDirectory
            : request.WorkingDirectory;

        if (!File.Exists(executable))
        {
            await send(new AgentMessage
            {
                Type = AgentMessageType.ScriptExited,
                ScriptId = scriptId,
                ExitCode = -1,
                Message = $"Executable not found: '{executable}'."
            }).ConfigureAwait(false);
            return;
        }

        var managed = new ManagedScriptProcess(CancellationTokenSource.CreateLinkedTokenSource(agentToken));
        var fitSpec = new GameWindowSpec { Process = request.GameProcess, Title = request.GameTitle };
        if (!fitSpec.IsEmpty)
        {
            managed.FitRule = new GameWindowFitRule(fitSpec, request.GameFitToScreen != false, scriptId);
        }
        if (!ActiveScripts.TryAdd(scriptId, managed))
        {
            managed.Dispose();
            await send(new AgentMessage
            {
                Type = AgentMessageType.Error,
                ScriptId = scriptId,
                Message = $"Script '{scriptId}' is already running in Child Session."
            }).ConfigureAwait(false);
            return;
        }

        // The host may immediately retry on receipt of ScriptExited. Release the
        // registration and resources before publishing that single terminal result.
        ClientWindows.TryRemove(scriptId, out _);
        await Task.Yield();
        var result = await RunRegisteredAsync(request, scriptId, executable, arguments, workingDir,
            managed, waitForDesktop, send).ConfigureAwait(false);
        await send(result).ConfigureAwait(false);
    }

    private static async Task<AgentMessage> RunRegisteredAsync(AgentMessage request, string scriptId,
        string executable, string arguments, string workingDir, ManagedScriptProcess managed,
        Func<CancellationToken, Task<bool>> waitForDesktop, Func<AgentMessage, Task> send)
    {
        try
        {
            // Keep the Child Session desktop awake while a script is running so idle display/screensaver
            // lock does not switch away from the interactive desktop and cause Access Denied (5) on
            // SetForegroundWindow, GetCursorPos, or SendInput.
            using var keepAwake = new KeepAwakeHold($"child:{scriptId}", keepDisplayOn: true);

            // A connected RDP pipe can precede both Explorer and the interactive desktop.
            var desktopWait = Stopwatch.StartNew();
            var desktopReady = await waitForDesktop(managed.Cts.Token).ConfigureAwait(false);
            await send(new AgentMessage
            {
                Type = AgentMessageType.Log, ScriptId = scriptId, LogSource = "ChildAgent",
                LogLevel = desktopReady ? LogLevelKind.Info : LogLevelKind.Warning,
                Message = $"启动前等待子会话桌面 {desktopWait.ElapsedMilliseconds} ms，" +
                    (desktopReady ? "任务栏响应且默认输入桌面持续可用。" : "未确认桌面可交互，已停止启动。")
            }).ConfigureAwait(false);
            managed.Cts.Token.ThrowIfCancellationRequested();
            if (!desktopReady) throw new TimeoutException("子会话桌面未就绪或仍处于锁屏状态，请检查子会话。");
            MaaEndStartup? startup = MaaEndStartup.AppliesTo(scriptId, arguments) ? new MaaEndStartup(workingDir) : null;

            var psi = new ProcessStartInfo
            {
                FileName = executable,
                Arguments = arguments,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            if (ProcessOutputEncoding.Resolve(request.OutputEncoding, out _) is { } encoding)
            {
                psi.StandardOutputEncoding = encoding;
                psi.StandardErrorEncoding = encoding;
            }

            if (request.EnvironmentVariables is not null)
            {
                foreach (var (key, value) in request.EnvironmentVariables)
                    psi.Environment[key] = value;
            }

            var close = await OfficialLauncher.PrepareHelperAsync(scriptId, request.OfficialLauncher, psi,
                managed.Cts.Token, message => _ = send(new AgentMessage
                {
                    Type = AgentMessageType.Log, ScriptId = scriptId, LogSource = "ChildAgent",
                    LogLevel = LogLevelKind.Info, Message = message
                })).ConfigureAwait(false);
            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            managed.Process = process;

            process.OutputDataReceived += (_, e) =>
            {
                managed.Recorder?.ObserveOutput(e.Data);
                close?.ObserveOutput(e.Data);
                if (e.Data is not null)
                {
                    startup?.Observe(e.Data);
                    _ = send(new AgentMessage
                    {
                        Type = AgentMessageType.Log,
                        ScriptId = scriptId,
                        LogLevel = LogLevelKind.StdOut,
                        LogSource = "child:stdout",
                        Message = e.Data
                    });
                }
            };

            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    startup?.Observe(e.Data);
                    _ = send(new AgentMessage
                    {
                        Type = AgentMessageType.Log,
                        ScriptId = scriptId,
                        LogLevel = LogLevelKind.StdErr,
                        LogSource = "child:stderr",
                        Message = e.Data
                    });
                }
            };

            try
            {
                managed.Cts.Token.ThrowIfCancellationRequested();
                if (!process.Start())
                {
                    return new AgentMessage
                    {
                        Type = AgentMessageType.ScriptExited,
                        ScriptId = scriptId,
                        ExitCode = -1,
                        Message = "Process.Start returned false in Child Session."
                    };
                }
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 740)
            {
                // ERROR_ELEVATION_REQUIRED: the script's exe manifest requires Administrator but this
                // agent was started with an unelevated token.
                return new AgentMessage
                {
                    Type = AgentMessageType.ScriptExited,
                    ScriptId = scriptId,
                    ExitCode = -1,
                    Message = $"「{executable}」需要管理员权限运行，但子会话代理未以管理员身份启动。" +
                              "请在项目卡中改用主桌面模式运行，或重试连接子会话以让代理以管理员身份进入。"
                };
            }

            var startedAt = ScriptRunResult.ProcessStartedAt(process);
            try
            {
                var job = new JobObject();
                job.AssignProcess(process);
                managed.Job = job;
            }
            catch (Exception ex)
            {
                await send(new AgentMessage
                {
                    Type = AgentMessageType.Log,
                    ScriptId = scriptId,
                    LogLevel = LogLevelKind.Warning,
                    LogSource = "ChildAgent",
                    Message = $"JobObject warning: {ex.Message}"
                }).ConfigureAwait(false);
            }

            try { process.StandardInput.Close(); } catch { }

            if (!string.IsNullOrWhiteSpace(request.CaptureDirectory))
            {
                StartCapture(request, managed, process.Id, request.OfficialLauncher is null ? null : psi);
            }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            await send(new AgentMessage
            {
                Type = AgentMessageType.ScriptStarted,
                AssistantStartedAt = startedAt,
                ScriptId = scriptId,
                Message = $"Started PID {process.Id} in Child Session #{Process.GetCurrentProcess().SessionId}."
            }).ConfigureAwait(false);

            using var reg = managed.Cts.Token.Register(() => managed.TerminateTree());

            // Watch the run from the start: a script may close the game before it exits and leave
            // the game's launcher open, which is then only known as the game from earlier snapshots.
            var gameTracker = new GameProcessTracker(request.GameProcess, request.WorkingDirectory);
            using var watchCts = CancellationTokenSource.CreateLinkedTokenSource(managed.Cts.Token);
            var drained = false;
            if (managed.Job is { } watchedJob)
                _ = gameTracker.Watch(watchedJob, watchCts.Token);

            try
            {
                var exit = process.WaitForProcessExitOnlyAsync(managed.Cts.Token);
                if (startup is not null && await Task.WhenAny(exit, Task.Delay(MaaEndStartup.Deadline, watchCts.Token))
                        .ConfigureAwait(false) != exit && !process.HasExited)
                {
                    managed.Cts.Token.ThrowIfCancellationRequested();
                    var check = startup.CheckDeadline(process.Id, HasWindowOrExited(process));
                    if (check.Message is not null && !process.HasExited)
                    {
                        await send(new AgentMessage
                        {
                            Type = AgentMessageType.Log, ScriptId = scriptId, LogSource = "ChildAgent",
                            LogLevel = check.Failed ? LogLevelKind.Error : LogLevelKind.Warning,
                            Message = check.Message
                        }).ConfigureAwait(false);
                        managed.Cts.Token.ThrowIfCancellationRequested();
                        if (check.Failed && !process.HasExited)
                        {
                            managed.TerminateTree();
                            await exit.ConfigureAwait(false);
                            managed.Cts.Token.ThrowIfCancellationRequested();
                            return new AgentMessage
                            {
                                Type = AgentMessageType.ScriptExited, ScriptId = scriptId,
                                ExitCode = -1, Message = check.Message
                            };
                        }
                    }
                }
                await exit.ConfigureAwait(false);

                if (managed.Job is { ActiveProcessCount: > 0 } job)
                {
                    var leftRunning = await job.WaitForScriptProcessesExitAsync(
                        gameTracker,
                        waiting => _ = send(new AgentMessage
                        {
                            Type = AgentMessageType.Log,
                            ScriptId = scriptId,
                            LogLevel = LogLevelKind.Info,
                            LogSource = "ChildAgent",
                            Message = $"仍在等待脚本进程退出：{ProcessJobExtensions.DescribeProcesses(waiting)}"
                        }),
                        managed.Cts.Token).ConfigureAwait(false);
                    if (leftRunning.Count > 0)
                        job.KeepProcessesOnClose(); // the script left the game or a background service (adb) running
                }

                drained = await process.DrainOutputAndCancelAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                if (!drained)
                {
                    await send(new AgentMessage
                    {
                        Type = AgentMessageType.Log,
                        ScriptId = scriptId,
                        LogLevel = LogLevelKind.Info,
                        LogSource = "ChildAgent",
                        Message = $"脚本主进程已退出（退出码 {process.ExitCode}），但仍有存活子进程占用输出流，已结束日志读取并继续队列。"
                    }).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                managed.TerminateTree();
                try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
                return new AgentMessage
                {
                    Type = AgentMessageType.ScriptExited,
                    ScriptId = scriptId,
                    ExitCode = -1,
                    WasCancelled = true,
                    Message = "Terminated in Child Session."
                };
            }
            finally
            {
                watchCts.Cancel();
            }

            var release = close?.TryAcceptFailureProof(process.ExitCode, drained) == true;
            var ticket = close != null && (process.ExitCode == 0 || release) ? Guid.NewGuid().ToString("N") : null;
            if (ticket != null) ClientWindows[scriptId] = (ticket, close!);
            return new AgentMessage
            {
                Type = AgentMessageType.ScriptExited,
                ScriptId = scriptId,
                RequestId = ticket,
                ClientIdle = close?.Idle,
                IdleAfterFailure = release,
                ExitCode = process.ExitCode,
                WasCancelled = false
            };
        }
        catch (OperationCanceledException) when (managed.Cts.IsCancellationRequested)
        {
            return new AgentMessage
            {
                Type = AgentMessageType.ScriptExited, ScriptId = scriptId,
                ExitCode = -1, WasCancelled = true, Message = "Terminated in Child Session."
            };
        }
        catch (Exception ex)
        {
            return new AgentMessage
            {
                Type = AgentMessageType.ScriptExited,
                ScriptId = scriptId,
                ExitCode = -1,
                Message = ex.Message
            };
        }
        finally
        {
            if (managed.Recorder is not null)
            {
                await managed.Recorder.DisposeAsync().ConfigureAwait(false);
            }
            ActiveScripts.TryRemove(scriptId, out _);
            managed.Dispose();
        }
    }

    /// <summary>Screenshots the script's window and the game window in this session for the host's run report.</summary>
    private static void StartCapture(AgentMessage request, ManagedScriptProcess managed, int rootProcessId,
        ProcessStartInfo? officialHelper)
    {
        var scriptId = request.ScriptId ?? "unknown";
        var game = new GameWindowSpec { Process = request.GameProcess, Title = request.GameTitle };
        var capture = new RunCapture
        {
            FramesDirectory = request.CaptureDirectory!,
            Interval = TimeSpan.FromMilliseconds(Math.Max(2000, request.CaptureIntervalMs)),
            GameWindow = game.IsEmpty ? null : game,
            OnFrame = frame => _ = SendAsync(new AgentMessage
            {
                Type = AgentMessageType.Frame,
                ScriptId = scriptId,
                FrameSequence = frame.Sequence,
                FrameTime = frame.Time,
                FrameKind = frame.Kind,
                FrameFile = frame.FileName,
                FrameWidth = frame.Width,
                FrameHeight = frame.Height,
                FrameChange = frame.Change,
                FrameTitle = frame.WindowTitle
            })
        };

        managed.Capture = capture;
        managed.Recorder = new RunFrameRecorder(
            new WindowCapturer(),
            capture,
            () => managed.Job is { } job ? job.GetProcessIds() : new[] { rootProcessId },
            warning => _ = SendAsync(new AgentMessage
            {
                Type = AgentMessageType.Log,
                ScriptId = scriptId,
                LogLevel = LogLevelKind.Warning,
                LogSource = RunMonitor.LogSource,
                Message = warning
            }), officialHelper: officialHelper);
        managed.Recorder.Start();
    }

    /// <summary>Tells the host which GPU drives the session's display, for the preview's title bar.</summary>
    private static void SendSessionGpu(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        _ = Task.Run(async () =>
        {
            try { await SendAsync(new AgentMessage { Type = AgentMessageType.SessionGpu, GpuName = name }).ConfigureAwait(false); }
            catch { /* the pipe is closing */ }
        });
    }

    private static int _gameGpuWatchStarted;

    /// <summary>
    /// Tells the host when the session's mouse cursor appears or disappears (checked every 50 ms). Games hide it while
    /// the mouse turns the camera; the preview's game mouse then stops the local cursor so Remote Desktop sends no
    /// cursor positions, which games that re-centre the cursor would read as huge turns.
    /// </summary>
    private static async Task WatchCursorAsync(CancellationToken ct)
    {
        bool? last = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var visible = SessionCursor.IsVisible();
                if (visible != last)
                {
                    await SendAsync(new AgentMessage { Type = AgentMessageType.SessionCursor, Enabled = visible }, ct).ConfigureAwait(false);
                    last = visible;
                }
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SendChildSessionLog($"鼠标指针检测已停止：{ex.Message}", LogLevelKind.Warning);
        }
    }

    /// <summary>Every two seconds, tells the host when the GPU of the session's foreground app changes.</summary>
    private static async Task WatchGameGpuAsync(CancellationToken ct)
    {
        string? last = null;
        var sent = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                string? gpu = null;
                try { gpu = GameGpuProbe.GetForegroundAppGpu(); }
                catch { /* best effort */ }
                if (!sent || gpu != last)
                {
                    await SendAsync(new AgentMessage { Type = AgentMessageType.GameGpu, GpuName = gpu }, ct).ConfigureAwait(false);
                    last = gpu;
                    sent = true;
                }
                await Task.Delay(2000, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SendChildSessionLog($"游戏显卡检测已停止：{ex.Message}", LogLevelKind.Warning);
        }
    }

    private static readonly object _captureLock = new();
    private static string? _directViewStreamName; // the stream the host asked for; null while direct view is off

    private static void StartDirectView(string streamName, int attempt = 1, bool allowStallRestart = true)
    {
        const int maxAttempts = 10;
        lock (_captureLock)
        {
            // Turned off, or turned off and on again, while a retry waited.
            if (_directView is not null || _directViewStreamName != streamName) return;
            try
            {
                var streamer = DirectViewStreamer.Start(streamName, SendChildSessionLog, allowStallRestart);
                streamer.Lost += reason => RestartDirectView(streamer, streamName, reason);
                _directView = streamer;
                SendSessionGpu(streamer.AdapterName); // the display may have moved to another GPU
                UpdateFpsCounterLocked(); // direct view counts the frames now
                return;
            }
            catch (Exception ex)
            {
                // Right after sign-in the session's display may not be ready yet; try again shortly.
                SendChildSessionLog(attempt < maxAttempts
                    ? $"直连画面启动失败（第 {attempt} 次，2 秒后重试）：{ex.Message}"
                    : $"直连画面启动失败：{ex.Message}", LogLevelKind.Warning);
                if (attempt >= maxAttempts) return;
            }
        }
        _ = Task.Delay(2000).ContinueWith(_ => StartDirectView(streamName, attempt + 1, allowStallRestart), TaskScheduler.Default);
    }

    /// <summary>Starts a fresh capture when the running one stopped working (unless direct view was turned off).</summary>
    private static void RestartDirectView(DirectViewStreamer lost, string streamName, string reason)
    {
        lock (_captureLock)
        {
            if (!ReferenceEquals(_directView, lost)) return;
            _directView = null;
        }
        // A stalled Windows capture may block in Close. Keep the pipe free to stop or replace this stream.
        SendChildSessionLog($"直连画面捕获中断（{reason}），正在尝试重新捕获。");
        try { lost.Dispose(); } catch { }
        Thread.Sleep(500); // let a display that is being re-created settle
        StartDirectView(streamName, allowStallRestart: false);
    }

    private static void StopDirectView()
    {
        DirectViewStreamer? streamer;
        lock (_captureLock)
        {
            _directViewStreamName = null;
            streamer = Interlocked.Exchange(ref _directView, null);
        }
        if (streamer is null) return;
        try { streamer.Dispose(); }
        catch (Exception ex) { SendChildSessionLog($"直连画面停止时出错：{ex.Message}", LogLevelKind.Warning); }
    }

    /// <summary>
    /// FPS display: once a second, sends how many frames the session drew, counted by direct view's capture when it
    /// runs and otherwise by a capture that only counts.
    /// </summary>
    private static void SetFpsReport(bool enabled, CancellationToken agentToken)
    {
        Interlocked.Exchange(ref _fpsReportCts, null)?.Cancel();
        if (enabled)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(agentToken);
            _fpsReportCts = cts;
            UpdateFpsCounter();
            _ = Task.Run(() => ReportFpsLoopAsync(cts.Token));
        }
        else
        {
            UpdateFpsCounter();
        }
    }

    /// <summary>Runs the counting-only capture exactly while the FPS display is on and direct view is off.</summary>
    private static void UpdateFpsCounter()
    {
        lock (_captureLock) UpdateFpsCounterLocked();
    }

    private static void UpdateFpsCounterLocked()
    {
        var wanted = _fpsReportCts is not null && _directView is null;
        if (wanted && _fpsCounter is null)
        {
            try
            {
                var counter = DirectViewStreamer.StartCounting(SendChildSessionLog);
                counter.Lost += _ =>
                {
                    // The display was replaced: count on the new one.
                    if (!ReferenceEquals(_fpsCounter, counter)) return;
                    _fpsCounter = null;
                    try { counter.Dispose(); } catch { }
                    Thread.Sleep(500);
                    UpdateFpsCounter();
                };
                _fpsCounter = counter;
            }
            catch (Exception ex) { SendChildSessionLog($"帧率统计启动失败：{ex.Message}", LogLevelKind.Warning); }
        }
        else if (!wanted && _fpsCounter is not null)
        {
            var counter = _fpsCounter;
            _fpsCounter = null;
            try { counter.Dispose(); } catch { }
        }
    }

    private static async Task ReportFpsLoopAsync(CancellationToken ct)
    {
        DirectViewStreamer? source = null;
        long lastFrames = 0;
        var clock = Stopwatch.StartNew();
        var lastTime = TimeSpan.Zero;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                var current = _directView ?? _fpsCounter;
                var now = clock.Elapsed;
                if (current is null) continue;
                var frames = current.FramesCaptured;
                if (!ReferenceEquals(current, source))
                {
                    // The counting capture changed (direct view turned on or off): start over from it.
                    source = current;
                    lastFrames = frames;
                    lastTime = now;
                    continue;
                }
                var fps = (frames - lastFrames) / (now - lastTime).TotalSeconds;
                lastFrames = frames;
                lastTime = now;
                await SendAsync(new AgentMessage { Type = AgentMessageType.SessionFps, FrameRate = Math.Round(fps, 1) }, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static void SendChildSessionLog(string message) => SendChildSessionLog(message, LogLevelKind.Info);

    private static void SendChildSessionLog(string message, LogLevelKind level)
        => _ = SendAsync(new AgentMessage
        {
            Type = AgentMessageType.Log,
            ScriptId = "child-session",
            LogLevel = level,
            LogSource = "ChildAgent",
            Message = message
        });

    private static bool HasWindowOrExited(Process process)
    {
        try
        {
            process.Refresh();
            return process.HasExited || process.MainWindowHandle != IntPtr.Zero;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // An unavailable window query cannot establish a stalled startup.
            return true;
        }
    }

    private static void StopScript(string scriptId)
    {
        if (ActiveScripts.TryGetValue(scriptId, out var managed))
        {
            managed.Cts.Cancel();
            managed.TerminateTree();
        }
    }

    private static void StopAllScripts()
    {
        foreach (var kv in ActiveScripts)
        {
            kv.Value.Cts.Cancel();
            kv.Value.TerminateTree();
        }
    }

    private static Task SendPongAsync(CancellationToken ct)
    {
        using var current = Process.GetCurrentProcess();
        using var identity = WindowsIdentity.GetCurrent();
        return SendAsync(new AgentMessage
        {
            Type = AgentMessageType.Pong,
            SupportsOfficialLauncher = true,
            AgentPid = current.Id,
            SessionId = (uint)current.SessionId,
            IsElevated = ChildSessionEnvironmentService.IsAdministrator(),
            AccountName = identity.Name,
            IsServiceAccount = !ChildSessionProcessLauncher.IsUserAccountSid(identity.User)
        }, ct);
    }

    private static async Task SendAsync(AgentMessage message, CancellationToken ct = default)
    {
        await WriteLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_writer is null) return;
            await _writer.WriteLineAsync(message.SerializeLine().AsMemory(), ct).ConfigureAwait(false);
            await _writer.FlushAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Pipe may already be closed.
        }
        finally
        {
            WriteLock.Release();
        }
    }

    private static async Task RunSystemAppsDialogDismisserLoopAsync(CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                SystemAppsErrorDialogDismisser.DismissVisibleDialogs();
            }
            catch
            {
                // Best-effort cleanup; never interrupt the agent.
            }

            try
            {
                // Poll every 1s during initial logon when Windows launches shell extensions,
                // then every 5s in case AIXHost retries after its cooldown.
                var delay = (DateTimeOffset.UtcNow - startedAt) < TimeSpan.FromMinutes(3)
                    ? TimeSpan.FromSeconds(1)
                    : TimeSpan.FromSeconds(5);
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static void UpdateSyncedGameWindows(IReadOnlyList<GameWindowSpec>? specs)
    {
        if (specs is null || specs.Count == 0)
        {
            _syncedGameWindowRules = Array.Empty<GameWindowFitRule>();
            return;
        }

        var rules = new List<GameWindowFitRule>(specs.Count);
        foreach (var spec in specs)
        {
            if (spec is { IsEmpty: false })
                rules.Add(new GameWindowFitRule(spec, spec.FitToScreen != false));
        }
        _syncedGameWindowRules = rules;
    }

    private static IReadOnlyList<GameWindowFitRule> GetCurrentGameWindowRules()
    {
        var synced = _syncedGameWindowRules;
        if (ActiveScripts.IsEmpty)
            return synced;

        var combined = new List<GameWindowFitRule>(synced.Count + ActiveScripts.Count);
        // Active script rules first so their ScriptId and explicit FitToScreen override take priority.
        foreach (var managed in ActiveScripts.Values)
        {
            if (managed.FitRule is { } rule)
                combined.Add(rule);
        }
        combined.AddRange(synced);
        return combined;
    }

    private static string? ParsePipeName(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--pipe", StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private sealed class ManagedScriptProcess : IDisposable
    {
        public CancellationTokenSource Cts { get; }
        public Process? Process { get; set; }
        public JobObject? Job { get; set; }
        public RunCapture? Capture { get; set; }
        public RunFrameRecorder? Recorder { get; set; }
        public GameWindowFitRule? FitRule { get; set; }

        public ManagedScriptProcess(CancellationTokenSource cts)
        {
            Cts = cts;
        }

        public void TerminateTree()
        {
            try
            {
                if (Job is not null)
                {
                    Job.Terminate(1);
                    Job.Dispose();
                    Job = null;
                }
                else if (Process is { HasExited: false })
                {
                    Process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Best effort cleanup.
            }
        }

        public void Dispose()
        {
            Job?.Dispose();
            Process?.Dispose();
            Cts.Dispose();
        }
    }
}

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;
using ScriptManager.Core.Models;

namespace ScriptManager.Core.Services;

public sealed class MainDesktopScriptRunner : IScriptSessionRunner, IDisposable
{
    private readonly AppPaths _paths;
    private readonly LogHubService _logs;
    private readonly IProcessJobFactory _jobFactory;
    private readonly IWindowCapturer? _capturer;
    private readonly ConcurrentDictionary<string, ActiveProcess> _active = new(StringComparer.OrdinalIgnoreCase);

    private nint _managerWindow;

    public ExecutionSessionMode SessionMode => ExecutionSessionMode.MainDesktop;

    public void SetManagerWindow(nint handle) => Volatile.Write(ref _managerWindow, handle);

    public MainDesktopScriptRunner(AppPaths paths, LogHubService logs, IProcessJobFactory jobFactory, IWindowCapturer? capturer = null)
    {
        _paths = paths;
        _logs = logs;
        _jobFactory = jobFactory;
        _capturer = capturer;
    }

    public bool IsRunning(string scriptId) => _active.ContainsKey(scriptId);

    public async Task<ScriptRunResult> RunAsync(
        ScriptManifest manifest,
        string? argumentsOverride = null,
        CancellationToken cancellationToken = default,
        RunCapture? capture = null)
    {
        var hoyo = manifest.Id is "zzz-od" or "m7a" ? new OfficialLauncher.HoyoProgress() : null;
        var result = await RunDesktopAsync(manifest, argumentsOverride, cancellationToken, capture, hoyo).ConfigureAwait(false);
        return hoyo?.Receipt is { } receipt ? result with { HoyoLaunch = receipt } : result;
    }

    private async Task<ScriptRunResult> RunDesktopAsync(ScriptManifest manifest, string? argumentsOverride,
        CancellationToken cancellationToken, RunCapture? capture, OfficialLauncher.HoyoProgress? hoyo)
    {
        var launch = _paths.ResolveSessionLaunch(manifest, argumentsOverride);
        var exePath = launch.ExecutablePath;
        if (launch.Error is { } launchError)
        {
            _logs.LogError(manifest.Id, launchError, "运行器");
            return new ScriptRunResult(manifest.Id, -1, false, launchError)
                { PreflightFailed = true, DesktopStartNotAttempted = true };
        }

        if (!File.Exists(exePath))
        {
            var err = $"未找到可执行文件: {exePath}，请先安装脚本。";
            _logs.LogError(manifest.Id, err, "运行器");
            return new ScriptRunResult(manifest.Id, -1, false, err)
                { PreflightFailed = true, DesktopStartNotAttempted = true };
        }

        var workingDir = launch.WorkingDirectory;
        var args = launch.Arguments;

        var needsElevation = manifest.RequiresAdmin && !IsProcessElevated();
        var active = new ActiveProcess(CancellationTokenSource.CreateLinkedTokenSource(cancellationToken));
        RunFrameRecorder? recorder = null;
        DateTimeOffset? started = null;
        var startAttempted = false;

        if (!_active.TryAdd(manifest.Id, active))
        {
            active.Dispose();
            return new ScriptRunResult(manifest.Id, -1, false, $"Script '{manifest.Id}' is already running.") { PreflightFailed = true };
        }

        OfficialLauncher.DesktopHandoff? preparing = null;
        OfficialLauncher.SilverRestart? restart = null;
        RunFrameRecorder? firstRecorder = null;
        try
        {
            using var input = OfficialLauncher.EnterDesktopRun();
            var result = await RunHelperAsync(null).ConfigureAwait(false);
            if (restart == null || firstRecorder == null) return result;
            // The original cancellation registration and job have drained. Retain the
            // active slot, timeout, first start receipt and report across this single handoff.
            active.ReleaseHelper();
            active.Cts.Token.ThrowIfCancellationRequested();
            return await RunHelperAsync(restart).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (active.Cts.IsCancellationRequested)
        {
            return new ScriptRunResult(manifest.Id, -1, WasCancelled: true)
                { PreflightFailed = started == null, AssistantStartedAt = started };
        }
        catch (Exception ex)
        {
            var message = preparing?.KuroSnapshot is { } snapshot ? $"{ex.Message} {snapshot}" : ex.Message;
            _logs.LogError(manifest.Id, $"启动失败: {message}", "运行器");
            return new ScriptRunResult(manifest.Id, -1, WasCancelled: false, ErrorMessage: message)
                { PreflightFailed = started == null, AssistantStartedAt = started, DesktopStartNotAttempted = !startAttempted };
        }
        finally
        {
            if (recorder is not null) await recorder.DisposeAsync().ConfigureAwait(false);
            _active.TryRemove(new KeyValuePair<string, ActiveProcess>(manifest.Id, active));
            active.Dispose();
        }

        async Task<ScriptRunResult> RunHelperAsync(OfficialLauncher.SilverRestart? resume)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                WorkingDirectory = workingDir
            };

            if (needsElevation)
            {
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                _logs.LogWarning(
                    manifest.Id,
                    "Script requires Administrator privileges and OK-Manager is not elevated. Launching via UAC prompt (stdout/stderr redirection unavailable unless OK-Manager runs elevated).",
                    "Runner");
            }
            else
            {
                psi.UseShellExecute = false;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                if ((launch.OfficialLauncher != null ? System.Text.Encoding.UTF8 : ResolveOutputEncoding(manifest, _logs)) is { } encoding)
                {
                    psi.StandardOutputEncoding = encoding;
                    psi.StandardErrorEncoding = encoding;
                }

                if (launch.EnvironmentVariables is not null)
                {
                    foreach (var (key, value) in launch.EnvironmentVariables)
                        psi.Environment[key] = value;
                }
            }

            var handoff = new OfficialLauncher.DesktopHandoff(launch.OfficialLauncher)
                { ManagerWindow = () => Volatile.Read(ref _managerWindow), RequestedDay = manifest.RequestedDay };
            void Report(string message) => _logs.LogInfo(manifest.Id, message, "Runner");
            async Task<OfficialLauncher.CloseRequest?> PrepareAsync(CancellationToken token)
            {
                var request = resume == null
                    ? await OfficialLauncher.PrepareHelperAsync(manifest.Id, launch.OfficialLauncher, psi,
                        token, Report, mainDesktop: true, handoff: handoff, hoyo: hoyo).ConfigureAwait(false)
                    : await resume.RestartAsync(psi, token, Report, handoff.RequestedDay).ConfigureAwait(false);
                if (handoff.Requested is { } profile)
                {
                    var outcome = await OfficialLauncher.HandoffAsync(profile, CaptureWindowIdentity.FromHelper(psi),
                        handoff.ManagerWindow, token, handoff.StartedAp, handoff.RequestedDay).ConfigureAwait(false);
                    _logs.LogInfo(manifest.Id, Localization.Loc.Get($"Handoff_{outcome}"), "Runner");
                }
                return request;
            }
            preparing = handoff;
            var close = manifest.RequestedDay is { } day
                ? await day.PrepareAsync(PrepareAsync, active.Cts.Token).ConfigureAwait(false)
                : await PrepareAsync(active.Cts.Token).ConfigureAwait(false);
            preparing = null;
            var silver = resume != null ? null : OfficialLauncher.SilverRestart.Arm(manifest, launch.OfficialLauncher,
                handoff.SilverOrigin, close?.OwnedSilver, _paths, _capturer != null ? capture : null, psi);
            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            active.Process = process;

            if (!needsElevation)
            {
                process.OutputDataReceived += (_, e) =>
                {
                    silver?.Observe(e.Data);
                    // Never write the private continuity proof into a report or a log.
                    if (manifest.Id == "ok-spa" && e.Data?.Contains(OfficialLauncher.SilverUpdateReply.Marker,
                        StringComparison.Ordinal) == true) return;
                    recorder?.ObserveOutput(e.Data);
                    close?.ObserveOutput(e.Data);
                    if (e.Data is not null)
                        _logs.Log(manifest.Id, LogLevelKind.StdOut, "stdout", e.Data);
                };
                process.ErrorDataReceived += (_, e) =>
                {
                    if (manifest.Id == "ok-spa" && e.Data?.Contains(OfficialLauncher.SilverUpdateReply.Marker,
                        StringComparison.Ordinal) == true) return;
                    if (e.Data is not null)
                        _logs.Log(manifest.Id, LogLevelKind.StdErr, "stderr", e.Data);
                };
            }

            _logs.LogInfo(manifest.Id, $"在主桌面启动: \"{exePath}\" {launch.DisplayArguments}", "运行器");

            var nteClaim = manifest.IsQueueRun ? handoff.StartedNte?.Arm(_paths, manifest.DispatchScope, psi,
                _capturer != null ? capture : null) : null;
            active.Cts.Token.ThrowIfCancellationRequested();
            resume?.Resume(psi, active.Cts.Token);
            active.Cts.Token.ThrowIfCancellationRequested();
            BindRequestedDay(manifest, launch.OfficialLauncher, psi);
            manifest.RequestedDay?.Check();
            // A throw or a false return from Start is no longer proof of non-dispatch.
            startAttempted = true;
            if (!process.Start())
            {
                return new ScriptRunResult(manifest.Id, -1, false, "Process.Start returned false.") { PreflightFailed = true };
            }
            if (started == null)
            {
                started = ScriptRunResult.ProcessStartedAt(process);
                manifest.AssistantStarted?.Invoke(started.Value);
            }

            if (!needsElevation)
            {
                IProcessJob? job = null;
                try
                {
                    job = _jobFactory.CreateKillOnCloseJob();
                    job.AssignProcess(process);
                    active.Job = job;
                }
                catch (Exception ex)
                {
                    job?.Dispose();
                    _logs.LogWarning(manifest.Id, $"Could not attach process to Windows Job Object: {ex.Message}", "Runner");
                }

                try { process.StandardInput.Close(); } catch { }
            }

            if (capture is not null && _capturer is not null)
            {
                var rootId = process.Id;
                recorder = new RunFrameRecorder(
                    _capturer,
                    capture,
                    () => active.Job is { } j ? j.GetProcessIds() : new[] { rootId },
                    warning => _logs.LogWarning(manifest.Id, warning, RunMonitor.LogSource),
                    officialHelper: launch.OfficialLauncher is null ? null : psi);
                if (firstRecorder != null) recorder.ContinueAfter(firstRecorder);
                recorder.Start();
            }

            if (!needsElevation)
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }

            // One registration owns termination. A stop during startup is replayed here once
            // the process and its job are known, even if cancellation preceded registration.
            using var reg = active.Cts.Token.Register(() => TerminateActive(active, manifest.Id));

            // Watch the run from the start: a script may close the game before it exits and leave
            // the game's launcher open, which is then only known as the game from earlier snapshots.
            var gameTracker = new GameProcessTracker(manifest.GameWindow?.Process, workingDir);
            using var watchCts = CancellationTokenSource.CreateLinkedTokenSource(active.Cts.Token);
            var drained = false;
            var releaseJob = active.Job;
            string? incident = null;
            if (active.Job is { } watchedJob)
                _ = gameTracker.Watch(watchedJob, watchCts.Token);

            try
            {
                active.Cts.Token.ThrowIfCancellationRequested();
                async Task ObserveCrashAsync(Task pending)
                {
                    if (close?.Nte?.CrashRecovery(nteClaim) is not { } crash ||
                        await crash.ObserveAsync(pending, active.Cts.Token).ConfigureAwait(false) is not { } detail) return;
                    detail = crash.Describe(detail);
                    _logs.LogWarning(manifest.Id, detail, "运行器");
                    if (!crash.Attempted) return;
                    incident = detail;
                    nteClaim = null; // Recovery never authorizes closing the game or crediting the run.
                }

                var exited = process.WaitForProcessExitOnlyAsync(active.Cts.Token);
                if (nteClaim != null) await ObserveCrashAsync(exited).ConfigureAwait(false);
                await exited.ConfigureAwait(false);

                if (active.Job is { ActiveProcessCount: > 0 } job)
                {
                    _logs.LogInfo(manifest.Id, $"启动器已退出（退出码 {process.ExitCode}），等待其子进程结束...", "运行器");
                    var descendants = job.WaitForScriptProcessesExitAsync(
                        gameTracker,
                        waiting => _logs.LogInfo(manifest.Id, $"仍在等待脚本进程退出：{ProcessJobExtensions.DescribeProcesses(waiting)}", "运行器"),
                        active.Cts.Token,
                        m9aProcessId: manifest.AppAdapter == ScriptAppAdapter.M9a ? process.Id : null);
                    if (nteClaim != null) await ObserveCrashAsync(descendants).ConfigureAwait(false);
                    var leftRunning = await descendants.ConfigureAwait(false);
                    if (leftRunning.Count > 0)
                    {
                        releaseJob = null;
                        // The script left the game or a background service (adb) running; closing the job must not kill it.
                        job.KeepProcessesOnClose();
                        var names = string.Join("、", leftRunning.Select(p => Path.GetFileName(p.ExecutablePath ?? $"PID {p.Id}")).Distinct());
                        _logs.LogInfo(manifest.Id, $"脚本进程已全部退出，以下游戏或后台服务进程保持运行：{names}。", "运行器");
                    }
                }

                if (!needsElevation)
                {
                    drained = await process.DrainOutputAndCancelAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                    if (!drained)
                    {
                        _logs.LogInfo(manifest.Id, $"脚本主进程已退出（退出码 {process.ExitCode}），但仍有存活子进程占用输出流，已结束日志读取并继续队列。", "运行器");
                    }
                }
                active.Cts.Token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
                _logs.LogInfo(manifest.Id, "已终止脚本及其整个进程树。", "运行器");
                return new ScriptRunResult(manifest.Id, -1, WasCancelled: true) { AssistantStartedAt = started };
            }
            finally
            {
                watchCts.Cancel();
            }

            var exitCode = process.ExitCode;
            _logs.LogInfo(manifest.Id, $"进程已退出，退出码 {exitCode}。", "运行器");
            // Only a naturally exited helper with a fully stopped recorder may release NTE.
            if (nteClaim != null && recorder != null)
            {
                await recorder.DisposeAsync().ConfigureAwait(false);
                if (close == null || !close.AcceptNte(exitCode, drained, recorder.Drained, releaseJob))
                    nteClaim = null;
                recorder = null;
            }
            else nteClaim = null;
            if (silver != null && exitCode == OfficialLauncher.SilverUpdateReply.Exit && recorder != null)
            {
                await recorder.DisposeAsync().ConfigureAwait(false);
                active.Cts.Token.ThrowIfCancellationRequested();
                if (silver.Accept(exitCode, drained, recorder, releaseJob))
                {
                    capture!.BeforeRestart = recorder.LastGameSequence;
                    firstRecorder = recorder;
                    recorder = null;
                    restart = silver;
                }
                else _logs.LogWarning(manifest.Id, "白银之城更新回执或录制不完整，未请求重新启动。", "运行器");
            }
            return new ScriptRunResult(manifest.Id, exitCode, WasCancelled: false, ErrorMessage: incident)
            {
                AssistantStartedAt = started,
                ClientIdle = close?.Idle == true,
                IdleAfterFailure = close?.TryAcceptFailureProof(exitCode, drained) == true,
                NteClaim = nteClaim,
                RequestClose = close == null || close.Nte != null && nteClaim == null ? null : close.CloseAsync
            };
        }
    }

    public Task StopAsync(string scriptId, CancellationToken cancellationToken = default)
    {
        if (_active.TryGetValue(scriptId, out var active))
            Stop(scriptId, active);

        return Task.CompletedTask;
    }

    public Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        // A script id can be reused while a previous stop is unwinding.
        foreach (var (id, active) in _active.ToArray())
            Stop(id, active);
        return Task.CompletedTask;
    }

    private void Stop(string scriptId, ActiveProcess active)
    {
        _logs.LogInfo(scriptId, "Stopping script and child process tree...", "Runner");
        active.Cancel();
    }

    private void TerminateActive(ActiveProcess active, string scriptId)
    {
        try
        {
            if (active.Job is { } job)
            {
                job.Terminate(1);
            }
            else if (active.Process is { HasExited: false } proc)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            _logs.LogWarning(scriptId, $"Termination cleanup note: {ex.Message}", "Runner");
        }
    }

    // A reset can fall between the last Check and process creation. The NTE helper
    // compares the original request with its own birth day, even on a reused client.
    internal static void BindRequestedDay(ScriptManifest manifest, OfficialLauncherProfile? launcher,
        ProcessStartInfo helper)
    {
        if (launcher == null || !manifest.Id.Equals("ok-nte", StringComparison.OrdinalIgnoreCase)) return;
        const string dateKey = "OK_MANAGER_REQUESTED_DAY", hourKey = "OK_MANAGER_RESET_HOUR";
        if (manifest.RequestedDay is { } request)
        {
            helper.Environment[dateKey] = request.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            helper.Environment[hourKey] = request.ResetHour.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            // An undated run must not inherit a request from the parent or the manifest.
            helper.Environment.Remove(dateKey);
            helper.Environment.Remove(hourKey);
        }
    }

    private static System.Text.Encoding? ResolveOutputEncoding(ScriptManifest manifest, LogHubService logs)
    {
        var encoding = ProcessOutputEncoding.Resolve(manifest.OutputEncoding, out var isUnknown);
        if (isUnknown)
        {
            logs.LogWarning(manifest.Id, $"未知的输出编码「{manifest.OutputEncoding}」，改用系统默认编码。", "运行器");
        }
        return encoding;
    }

    private static bool IsProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        // RunAsync owns disposal after its cancellation callback and waits have unwound.
        foreach (var entry in _active.ToArray())
        {
            entry.Value.Cancel();
            _active.TryRemove(entry);
        }
    }

    private sealed class ActiveProcess : IDisposable
    {
        public CancellationTokenSource Cts { get; }
        public Process? Process { get; set; }
        public IProcessJob? Job { get; set; }

        public ActiveProcess(CancellationTokenSource cts)
        {
            Cts = cts;
        }

        public void Cancel()
        {
            try { Cts.Cancel(); }
            catch (ObjectDisposedException) { /* The run finished after the dictionary lookup. */ }
        }

        public void ReleaseHelper()
        {
            Job?.Dispose();
            Job = null;
            Process?.Dispose();
            Process = null;
        }

        public void Dispose()
        {
            ReleaseHelper();
            Cts.Dispose();
        }
    }
}

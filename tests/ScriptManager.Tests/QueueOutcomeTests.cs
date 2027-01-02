using ScriptManager.App.ViewModels;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class QueueOutcomeTests : IDisposable
{
    private readonly AppPaths _paths = new(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
    private readonly LogHubService _logs;

    public QueueOutcomeTests() => _logs = new LogHubService(_paths);

    private ScriptManifest Load(string id)
    {
        var file = id + ".json";
        File.Copy(Path.Combine(AppContext.BaseDirectory, "../../../../../scripts", file),
            Path.Combine(_paths.ScriptsDirectory, file));
        return Assert.Single(new ManifestService(_paths).LoadAll().Manifests);
    }

    [Fact]
    public async Task MaaEnd_ShellWaitIsBoundedAndCancellable()
    {
        Assert.True(await ChildSessionTaskbar.WaitForShellAsync(TimeSpan.Zero, default, () => true));
        Assert.False(await ChildSessionTaskbar.WaitForShellAsync(TimeSpan.Zero, default, () => false));
        using var stop = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ChildSessionTaskbar.WaitForShellAsync(TimeSpan.FromSeconds(30), stop.Token, () =>
            {
                stop.Cancel();
                return false;
            }));
    }

    [Theory]
    [InlineData("主 WebView 已创建")]
    [InlineData("run_pretask")]
    public void MaaEnd_OtherLaunchProgressCannotHideCurrentWebViewStall(string milestone)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_paths.BaseDirectory, "debug"));
        var file = Path.Combine(dir.FullName, "mxu-tauri.log");
        var startup = new MaaEndStartup(_paths.BaseDirectory);
        File.WriteAllText(file, $"启动 (pid=100)\n[startup] {milestone}\n" +
            "启动 (pid=200)\n[startup] 开始创建主 WebView\n");
        Assert.True(startup.CheckDeadline(200, false).Failed);
        Assert.False(startup.CheckDeadline(100, false).Failed);
        File.AppendAllText(file, $"[startup] {milestone}\n");
        Assert.Null(startup.CheckDeadline(200, false).Message);
    }

    [Fact]
    public void MaaEnd_RequiresNewUnfinishedWebViewForThisProcess()
    {
        Assert.False(MaaEndStartup.AppliesTo("maaend", ""));
        Assert.False(MaaEndStartup.AppliesTo("other", "--autostart"));
        var folder = Directory.CreateDirectory(Path.Combine(_paths.BaseDirectory, "debug"));
        var file = Path.Combine(folder.FullName, "mxu-tauri.log");
        const string start = "启动 elevated=true exe=MaaEnd.exe (pid=49840)\n[startup] 开始创建主 WebView\n";
        File.WriteAllText(file, start);
        var startup = new MaaEndStartup(_paths.BaseDirectory);
        var stale = startup.CheckDeadline(49840, false);
        Assert.False(stale.Failed);
        Assert.Contains("无窗口", stale.Message);
        File.AppendAllText(file, start);
        Assert.False(startup.CheckDeadline(9988, false).Failed);
        Assert.Null(startup.CheckDeadline(49840, true).Message);
        var stalled = startup.CheckDeadline(49840, false);
        Assert.True(stalled.Failed);
        Assert.Contains("debug/mxu-tauri.log", stalled.Message);
        File.AppendAllText(file, "[startup] 主 WebView 已创建，耗时 7154ms\n");
        Assert.Null(startup.CheckDeadline(49840, false).Message);
        var next = new MaaEndStartup(_paths.BaseDirectory);
        File.AppendAllText(file, start);
        next.Observe("正在执行预任务: 启动游戏（PC）");
        Assert.Null(next.CheckDeadline(49840, false).Message);
        var shared = new MaaEndStartup(_paths.BaseDirectory);
        File.AppendAllText(file, "启动 (pid=123)\n" + start);
        Assert.False(shared.CheckDeadline(123, false).Failed);
    }

    private sealed class Runner(LogHubService logs, string[] lines, bool stayOpen, bool manual, ExecutionSessionMode mode, bool stderr,
        Action? finish = null, int exitCode = 0) : IScriptSessionRunner
    {
        public ExecutionSessionMode SessionMode => mode;
        public bool IsRunning(string scriptId) => false;
        public Task StopAsync(string scriptId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task StopAllAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<ScriptRunResult> RunAsync(ScriptManifest manifest, string? argumentsOverride = null,
            CancellationToken cancellationToken = default, RunCapture? capture = null)
        {
            foreach (var line in lines)
                logs.Log(manifest.Id, stderr ? LogLevelKind.StdErr : LogLevelKind.StdOut,
                    (mode == ExecutionSessionMode.ChildSession ? "child:" : "") + (stderr ? "stderr" : "stdout"), line);
            if (stayOpen)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(4), cancellationToken); }
                catch (OperationCanceledException) { return new(manifest.Id, -1, true, "Terminated in Child Session."); }
                Assert.Fail("The script kept the queue blocked.");
            }
            Assert.False(cancellationToken.IsCancellationRequested);
            logs.Log(manifest.Id, LogLevelKind.StdOut, "child:stdout", "cleanup finished");
            finish?.Invoke();
            return new(manifest.Id, exitCode, manual);
        }
    }

    [Theory]
    [InlineData(ExecutionSessionMode.MainDesktop)]
    [InlineData(ExecutionSessionMode.ChildSession)]
    public async Task MaaSp_QueueUsesFinalResultOfCurrentInstance(ExecutionSessionMode mode)
    {
        var gui = Load("maasp");
        var queue = ManifestService.CreateQueueRunManifest(gui);
        var directory = _paths.ResolveInstallDirectory(gui);
        Directory.CreateDirectory(Path.Combine(directory, "config"));
        var history = Directory.CreateDirectory(Path.Combine(directory, "history")).FullName;
        File.WriteAllText(Path.Combine(directory, "config", "mxu-MaaSilverPalace.json"), """
            {"settings":{"autoStartInstanceId":"a"},"instances":[{"id":"a","name":"日常"},{"id":"b","name":"备用 2"}]}
            """);
        var selected = MaaInstanceService.AppendInstanceArgument(queue.Arguments, "备用 2");

        void Save(string id, string outcome, int days = 0)
        {
            var now = DateTimeOffset.UtcNow.AddDays(days);
            File.WriteAllText(Path.Combine(history, id + ".json"), System.Text.Json.JsonSerializer.Serialize(
                new[] { new { id = "run", startedAt = now, endedAt = now, result = outcome } }));
        }

        async Task Check(string scenario, int code, bool failed, string? args = null, bool manual = false,
            bool interactive = false, bool preTask = false)
        {
            void Finish()
            {
                if (scenario.StartsWith("no-history", StringComparison.Ordinal))
                {
                    File.Delete(Path.Combine(history, "a.json"));
                    return;
                }
                Save("a", scenario == "failed-default" ? "failed" : "succeeded");
                Save("b", scenario is "failed" or "stale" ? "failed" : "succeeded", scenario == "stale" ? -1 : 0);
            }
            string[] lines = preTask ? ["预任务执行失败：预任务退出码：1"] :
                scenario == "no-history-retry" ? ["Tasker.Task.Failed", "Tasker.Task.Succeeded"] :
                scenario is "no-history-failed" or "recovered" ? ["Tasker.Task.Failed"] : [];
            var runner = new Runner(_logs, lines, preTask, manual, mode, false, Finish, code);
            var coordinator = new ScriptExecutionCoordinator([runner], _logs, _paths,
                () => new RunMonitorOptions(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)));
            var result = await coordinator.RunAsync(interactive ? gui : queue, mode, args);
            Assert.Equal(preTask ? -1 : code, result.ExitCode);
            Assert.Equal(manual ? RunHistoryItemStatus.Cancelled :
                failed ? RunHistoryItemStatus.Failed : RunHistoryItemStatus.Succeeded, result.GetHistoryStatus());
            Assert.Equal(failed, File.ReadAllText(result.ReportPath!).Contains("运行失败"));
        }

        await Check("succeeded", 0, false);
        await Check("failed", 0, true, preTask: true);
        await Check("failed", 7, true, selected);
        await Check("failed", 0, true, selected);
        await Check("failed-default", 0, true);
        await Check("failed", 0, false); // Only the other instance failed.
        await Check("stale", 0, false, selected);
        await Check("failed-default", 0, false, interactive: true);
        await Check("failed-default", 0, false, manual: true);
        await Check("no-history-failed", 0, true);
        await Check("no-history-retry", 0, false);
        await Check("recovered", 0, false); // Saved success outweighs a partial log.
        await Check("succeeded", 0, false, selected);
    }

    private Task<ScriptRunResult> Run(ScriptManifest manifest, string[] lines, bool stayOpen = false, bool manual = false,
        ExecutionSessionMode mode = ExecutionSessionMode.ChildSession, bool stderr = false)
    {
        var runner = new Runner(_logs, lines, stayOpen, manual, mode, stderr);
        var coordinator = new ScriptExecutionCoordinator([runner], _logs, _paths,
            () => new RunMonitorOptions(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)));
        return coordinator.RunAsync(manifest, runner.SessionMode);
    }

    [Theory]
    [InlineData("resolution check failed aspect_ratio_ok=false height=1032 stop_task=true width=1920")]
    [InlineData("警告：分辨率不符合要求！🚨 🚫 任务已强制停止")]
    [InlineData("预任务执行失败: Error: 预任务退出码: 1")]
    [InlineData("[Task] 实例 全套日常: 任务启动异常：Error: 预任务退出码：-12")]
    public async Task MaaEnd_StopsOnTerminalFailure(string line)
    {
        var result = await Run(ManifestService.CreateQueueRunManifest(Load("maaend")), [line], stayOpen: true);
        Assert.False(result.WasCancelled);
        Assert.Contains(line, result.ErrorMessage);
    }

    [Fact]
    public async Task MaaEnd_IgnoresRecoverableChecks()
    {
        var result = await Run(ManifestService.CreateQueueRunManifest(Load("maaend")),
            ["resolution check failed aspect_ratio_ok=false stop_task=false", "resolution check passed",
             "预任务执行失败: Error: 预任务退出码: 0", "任务启动异常: 正在重试", "Screen copy failed 6"]);
        Assert.Null(result.ErrorMessage);
    }

    [Theory]
    [InlineData("ok-end-field", "日常任务", ExecutionSessionMode.MainDesktop)]
    [InlineData("ok-ap", "一键日常", ExecutionSessionMode.MainDesktop)]
    [InlineData("ok-end-field", "日常任务", ExecutionSessionMode.ChildSession)]
    [InlineData("ok-ap", "一键日常", ExecutionSessionMode.ChildSession)]
    public async Task TerminalDailyExceptionDoesNotCompleteQueueDespiteExitZero(string id, string name, ExecutionSessionMode mode)
    {
        var original = Load(id);
        var queue = ManifestService.CreateQueueRunManifest(original, selectedOkScriptTask: true);
        var line = $"ERROR TaskExecutor TaskExecutor:{name} exception stopped Traceback (most recent call last):";
        var result = await Run(ManifestService.Clone(queue), [line], mode: mode, stderr: true);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(RunHistoryItemStatus.Failed, result.GetHistoryStatus());
        Assert.Contains(line, result.ErrorMessage);
        var report = File.ReadAllText(result.ReportPath!);
        Assert.Contains("运行失败", report);
        Assert.Contains("cleanup finished", report);

        var state = new AppState();
        var list = new ScriptsViewModel(_paths, new ManifestService(_paths), new StateStoreService(_paths), state,
            new QueueViewModel(new PowerCountdownViewModel()));
        var card = new ScriptItemViewModel(original, new InstalledScriptState { QueueTask = "" }, _paths);
        list.Scripts.Add(card);
        var now = new DateTimeOffset(DateTime.Today.AddHours(12));
        state.ClearedProgressAt = now.AddMinutes(-1);
        state.ClearedQueueTasks = [new(id, card.QueueTaskName, null)];
        var store = new RunHistoryStoreService(_paths);
        await store.AddAsync(new RunHistoryEntry
        {
            StartedAt = now, IsQueueRun = true,
            Items = [new() { ScriptId = id, Status = result.GetHistoryStatus(), TaskName = card.QueueTaskName,
                ExitCode = result.ExitCode, ReportPath = result.ReportPath, ErrorMessage = result.ErrorMessage }]
        });
        await store.IndexReady;
        var history = store.Load(now);
        list.ApplyDailyRunStatus(DailyResetSchedule.GetLatestItemPerScriptForDay(history, now, state),
            DailyResetSchedule.GetQueueProgress(history, now, state));
        Assert.Equal(QueueItemStatus.Failed, card.QueueStatus);
        Assert.False(card.IsQueueCompleted);
    }

    [Theory]
    [InlineData("ok-end-field", "日常任务")]
    [InlineData("ok-ap", "一键日常")]
    public async Task DailyFailureRuleIgnoresGuiRetriesAndUserStops(string id, string name)
    {
        var original = Load(id);
        var queue = ManifestService.CreateQueueRunManifest(original);
        var line = $"ERROR TaskExecutor TaskExecutor:{name} exception stopped Traceback (most recent call last):";
        var recovered = await Run(queue, ["窗口激活失败", "DailyTask:任务失败标记 | 重试",
            "TaskExecutor:其他任务 exception stopped", "TaskExecutor:Successfully Executed Task, Exiting Game and App!"]);
        Assert.Equal(RunHistoryItemStatus.Succeeded, recovered.GetHistoryStatus());
        Assert.Equal(RunHistoryItemStatus.Cancelled, (await Run(queue, [line], manual: true)).GetHistoryStatus());
        Assert.Equal(RunHistoryItemStatus.Succeeded, (await Run(original, [line])).GetHistoryStatus());
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public async Task OkWw_OnlyTerminalQueueFailureOverridesCleanExit(bool queued, bool failed, bool manual)
    {
        var original = Load("okww");
        var manifest = queued ? ManifestService.CreateQueueRunManifest(original, selectedOkScriptTask: true) : original;
        var result = await Run(manifest, ["wait timeout, retrying", failed
            ? "ERROR TaskExecutor TaskExecutor:📅 Daily Task exception stopped Traceback (most recent call last):"
            : "login succeeded"], manual: manual);
        Assert.Null(original.FailureLogPattern);
        Assert.Equal(manual, result.WasCancelled);
        Assert.Equal(0, result.ExitCode);
        var report = File.ReadAllText(result.ReportPath!);
        Assert.Contains("cleanup finished", report);
        if (queued && failed && !manual)
        {
            Assert.Contains("Daily Task exception stopped", result.ErrorMessage);
            Assert.Contains("运行失败", report);
        }
        else Assert.Null(result.ErrorMessage);
    }

    [Theory]
    [InlineData("INFO TaskExecutor TaskExecutor:start ExecutorJob(1, quit after login timeout, owner=None)", true)]
    [InlineData("INFO TaskExecutor TaskExecutor:submitted ExecutorJob(1, quit after login timeout, owner=None)", false)]
    public async Task OkWw_KeepSelectedTaskLauncherAndDetectActualTimeoutExit(string line, bool failed)
    {
        var manifest = Load("okww");
        manifest.QueueExecutable = "other.exe";
        manifest.QueueArguments = "--other";
        var selected = ManifestService.CreateQueueRunManifest(manifest, selectedOkScriptTask: true);
        Assert.Equal(manifest.Executable, selected.Executable);
        Assert.Equal(manifest.Arguments, selected.Arguments);
        var result = await Run(ManifestService.Clone(selected), [line]);
        Assert.Equal(failed, result.ErrorMessage is not null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReportDistinguishesQueueTimeoutFromCancellation(bool timedOut)
    {
        var runner = new Runner(_logs, [], false, true, ExecutionSessionMode.ChildSession, false);
        var coordinator = new ScriptExecutionCoordinator([runner], _logs, _paths,
            () => new RunMonitorOptions(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)));
        var result = await coordinator.RunAsync(Load("maaend"), runner.SessionMode,
            getTimeoutError: () => timedOut ? "运行超过 90 分钟" : null);
        Assert.Equal(timedOut, result.TimedOut);
        Assert.Equal(!timedOut, result.WasCancelled);
        var report = File.ReadAllText(result.ReportPath!);
        Assert.Contains(timedOut ? "运行超过 90 分钟" : "执行已取消", report);
        Assert.DoesNotContain("已手动停止", report);
        Assert.DoesNotContain("—（已停止）", report);
        Assert.Equal(!timedOut, report.Contains("—（已取消）"));
        Assert.Equal(!timedOut, report.Contains("执行已取消"));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Auto", false)]
    [InlineData("Unknown", false)]
    [InlineData("Daily", true)]
    public void BetterGi_OnlyArmGraceStopForKnownNonExitingProfile(string? profile, bool stop)
    {
        var dir = Path.Combine(_paths.BaseDirectory, "User", "OneDragon");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "../config.json"), """{"SelectedOneDragonFlowConfigName":"Daily"}""");
        File.WriteAllText(Path.Combine(dir, "a.json"), """{"Name":"Daily","CompletionAction":""}""");
        File.WriteAllText(Path.Combine(dir, "b.json"), """{"Name":"Auto","CompletionAction":"关闭游戏和软件"}""");
        var catalog = Load("bettergi");
        var run = ManifestService.CreateQueueRunManifest(catalog);
        var warnings = new List<LogEntry>();
        _logs.EntryLogged += warnings.Add;
        BetterGiOneDragonService.PrepareQueueExit(run, _paths.BaseDirectory, profile, _logs);
        Assert.Equal(stop, run.CompletionLogPattern is not null);
        Assert.Equal(stop, warnings.Any(e => e.Level == LogLevelKind.Warning));
        Assert.Null(catalog.CompletionLogPattern);
        Assert.Equal(30, run.QueueCompletionGraceSeconds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BetterGi_ManualStopAndFailureDuringGraceArePreserved(bool manual)
    {
        var run = ManifestService.CreateQueueRunManifest(Load("bettergi"));
        var result = await Run(run, ["[16:23:55 INF] 一条龙和配置组任务结束",
            "检查每日奖励结果：未领取，请手动检查！"], manual: manual);
        Assert.Equal(manual, result.WasCancelled);
        Assert.Equal(!manual, result.ErrorMessage is not null);
    }

    [Theory]
    [InlineData("检查每日奖励结果：未领取，请手动检查！", true, true)]
    [InlineData("检查每日奖励结果：今日奖励已领取", true, false)]
    [InlineData("[16:23:53 ERR] 领取纪行奖励失败：未传送", false, true)]
    [InlineData("OCR 识别失败，重试", false, false)]
    public async Task BetterGi_EndAllowsCleanupAndRetainsFailedSubtasks(string status, bool staysOpen, bool failed)
    {
        var run = ManifestService.CreateQueueRunManifest(Load("bettergi"));
        run.QueueCompletionGraceSeconds = 1;
        var result = await Run(run, [status, "[16:23:55 INF] 一条龙和配置组任务结束"], staysOpen);
        Assert.False(result.WasCancelled);
        Assert.Equal(failed, result.ErrorMessage is not null);
        if (!staysOpen) Assert.Contains("cleanup finished", File.ReadAllText(result.ReportPath!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BetterGi_RecoveredTeleportDoesNotFailTheRun(bool staysOpen)
    {
        var run = ManifestService.CreateQueueRunManifest(Load("bettergi"));
        run.QueueCompletionGraceSeconds = 1;
        var result = await Run(run, [
            "[12:36:48 ERR] 前往合成台领取奖励执行异常：点击传送点后未出现交互面板",
            "[12:36:49 INF] 重试前往合成台领取奖励",
            "[12:36:54 INF] 传送完成",
            "[12:37:05 INF] 合成浓缩树脂",
            "[12:42:54 INF] 检查每日奖励结果：今日奖励已领取",
            "[12:42:56 INF] 一条龙和配置组任务结束"], staysOpen);
        Assert.Null(result.ErrorMessage);
        Assert.False(result.WasCancelled);
        Assert.Equal(0, result.ExitCode);
    }

    [Theory]
    [InlineData("委托追踪全部执行完成，共执行 4/4 个委托", true)]
    [InlineData("委托追踪全部执行完成，共执行 3/4 个委托", false)]
    [InlineData("委托追踪全部执行完成，共执行 0/0 个委托", false)]
    [InlineData("地图追踪执行完成", false)]
    public async Task BetterGi_CommissionMapErrorRequiresFullRecovery(string summary, bool recovered)
    {
        var run = ManifestService.CreateQueueRunManifest(Load("bettergi"));
        const string failure = "[08:33:52 ERR] findCommissionTarget第2步失败: 无法从大地图中识别位置";
        var result = await Run(run, [
            "[08:31:09 ERR] 获取委托目标坐标时出错: Unexpected end of JSON input",
            failure, "[08:33:52 INF] 执行流程步骤 1: 地图追踪",
            "[08:35:22 INF] 委托 鸽子鸭子小孩子 执行成功", "[08:35:22 INF] " + summary,
            "[08:37:02 INF] 检查每日奖励结果：今日奖励已领取", "[08:37:04 INF] 一条龙和配置组任务结束"]);
        if (recovered) Assert.Null(result.ErrorMessage);
        else Assert.Contains(failure, result.ErrorMessage);
    }

    [Fact]
    public async Task BetterGi_LaterGroupCannotClearEarlierMapFailure()
    {
        var run = ManifestService.CreateQueueRunManifest(Load("bettergi"));
        const string failure = "[07:31:26 ERR] findCommissionTarget第2步失败: 无法从大地图中识别位置";
        var result = await Run(run, [failure, "[07:33:39 INF] 配置组 蒙德委托 执行结束",
            "[08:35:22 INF] 委托追踪全部执行完成，共执行 4/4 个委托", "一条龙和配置组任务结束"]);
        Assert.Contains(failure, result.ErrorMessage);
    }

    [Theory]
    [InlineData("[08:33:53 ERR] 领取纪行奖励失败：未传送")]
    [InlineData("[08:33:53 ERR] 合成执行异常：超时")]
    [InlineData("检查每日奖励结果：未领取")]
    public async Task BetterGi_CommissionRecoveryPreservesOtherFailures(string other)
    {
        var run = ManifestService.CreateQueueRunManifest(Load("bettergi"));
        var result = await Run(run, [
            "[08:33:52 ERR] findCommissionTarget第2步失败: 无法从大地图中识别位置", other,
            "[08:35:22 INF] 委托追踪全部执行完成，共执行 4/4 个委托", "一条龙和配置组任务结束"]);
        Assert.Contains(other, result.ErrorMessage);
    }

    [Theory]
    [InlineData("[12:36:50 ERR] 合成执行异常：再次失败")]
    [InlineData("[12:36:50 ERR] 其他任务执行异常：失败")]
    [InlineData("检查每日奖励结果：未领取")]
    public async Task BetterGi_RetryCannotClearOtherOrExhaustedFailures(string error)
    {
        var run = ManifestService.CreateQueueRunManifest(Load("bettergi"));
        var result = await Run(run, ["[12:36:48 ERR] 合成执行异常：超时", "[12:36:49 INF] 重试合成",
            error, "[12:36:51 INF] 重试其他", "检查每日奖励结果：今日奖励已领取", "一条龙和配置组任务结束"]);
        Assert.Contains(error, result.ErrorMessage);
    }

    private sealed class MaaGuiLogRunner(Action writeGuiLog, bool manual = false) : IScriptSessionRunner
    {
        public ExecutionSessionMode SessionMode => ExecutionSessionMode.ChildSession;
        public bool IsRunning(string scriptId) => false;
        public Task StopAsync(string scriptId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task StopAllAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ScriptRunResult> RunAsync(ScriptManifest manifest, string? argumentsOverride = null,
            CancellationToken cancellationToken = default, RunCapture? capture = null)
        {
            writeGuiLog();
            return Task.FromResult(new ScriptRunResult(manifest.Id, 0, manual));
        }
    }

    [Fact]
    public async Task Maa_QueueRunWithTaskErrorsAndExitZeroIsMarkedFailed()
    {
        var maa = Load("maa");
        var installDir = _paths.ResolveInstallDirectory(maa);
        var logFile = Path.Combine(Directory.CreateDirectory(Path.Combine(installDir, "debug")).FullName, "gui.log");
        var past = DateTimeOffset.Now.AddMinutes(-10);
        // Pre-existing error from an earlier run must not bleed into this run.
        File.WriteAllText(logFile, $"[{past:yyyy-MM-dd HH:mm:ss.fff}][ERR][TaskQueueViewModel]     <2> 任务出错: 历史残留\r\n");

        var runner = new MaaGuiLogRunner(() =>
        {
            var t = DateTimeOffset.Now;
            File.AppendAllText(logFile,
                $"[{t:yyyy-MM-dd HH:mm:ss.fff}][ERR][TaskQueueViewModel]     <2> 任务出错: 自动公招\r\n" +
                $"[{t:yyyy-MM-dd HH:mm:ss.fff}][ERR][TaskQueueViewModel]     <2> 任务出错: 基建换班\r\n" +
                $"[{t:yyyy-MM-dd HH:mm:ss.fff}][ERR][TaskQueueViewModel]     <2> 任务已结束，以下任务出现错误:\r\n" +
                "自动公招, 基建换班, 信用收支\r\n" +
                $"[{t:yyyy-MM-dd HH:mm:ss.fff}][INF][TaskQueueViewModel]     <2> Post actions: 退出 MAA\r\n");
        });
        var coordinator = new ScriptExecutionCoordinator([runner], _logs, _paths,
            () => new RunMonitorOptions(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)));
        var result = await coordinator.RunAsync(ManifestService.CreateQueueRunManifest(maa), ExecutionSessionMode.ChildSession);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(RunHistoryItemStatus.Failed, result.GetHistoryStatus());
        Assert.Contains("自动公招", result.ErrorMessage);
        Assert.Contains("基建换班", result.ErrorMessage);
        Assert.Contains("信用收支", result.ErrorMessage);
        Assert.DoesNotContain("历史残留", result.ErrorMessage);
        Assert.True(result.IssueCount >= 1);
        var report = File.ReadAllText(result.ReportPath!);
        Assert.Contains("运行失败", report);
        Assert.Contains("自动公招", report);
    }

    [Fact]
    public async Task Maa_CleanRunStaleLogsManualGuiAndUserStopAreNotMarkedFailed()
    {
        var maa = Load("maa");
        var installDir = _paths.ResolveInstallDirectory(maa);
        var logFile = Path.Combine(Directory.CreateDirectory(Path.Combine(installDir, "debug")).FullName, "gui.log");
        var past = DateTimeOffset.Now.AddHours(-1);
        File.WriteAllText(logFile, $"[{past:yyyy-MM-dd HH:mm:ss.fff}][ERR][TaskQueueViewModel]     <2> 任务出错: 旧错误\r\n");

        var cleanRunner = new MaaGuiLogRunner(() =>
        {
            var t = DateTimeOffset.Now;
            File.AppendAllText(logFile,
                $"[{past:yyyy-MM-dd HH:mm:ss.fff}][ERR][TaskQueueViewModel]     <2> 任务出错: 过期时间戳\r\n" +
                $"[{t:yyyy-MM-dd HH:mm:ss.fff}][INF][TaskQueueViewModel]     <2> 任务已全部完成\r\n");
        });
        var cleanCoordinator = new ScriptExecutionCoordinator([cleanRunner], _logs, _paths,
            () => new RunMonitorOptions(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)));
        var clean = await cleanCoordinator.RunAsync(ManifestService.CreateQueueRunManifest(maa), ExecutionSessionMode.ChildSession);
        Assert.Equal(RunHistoryItemStatus.Succeeded, clean.GetHistoryStatus());
        Assert.Null(clean.ErrorMessage);
        Assert.Equal(0, clean.IssueCount);

        // Manual Start (without CreateQueueRunManifest) and user cancellation keep their own outcomes.
        var errorRunner = new MaaGuiLogRunner(() =>
        {
            var t = DateTimeOffset.Now;
            File.AppendAllText(logFile, $"[{t:yyyy-MM-dd HH:mm:ss.fff}][ERR][TaskQueueViewModel]     <2> Task Error: Recruit\r\n");
        });
        var manualCoordinator = new ScriptExecutionCoordinator([errorRunner], _logs, _paths,
            () => new RunMonitorOptions(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)));
        var manualGui = await manualCoordinator.RunAsync(maa, ExecutionSessionMode.ChildSession);
        Assert.Equal(RunHistoryItemStatus.Succeeded, manualGui.GetHistoryStatus());

        var cancelledRunner = new MaaGuiLogRunner(() =>
        {
            var t = DateTimeOffset.Now;
            File.AppendAllText(logFile, $"[{t:yyyy-MM-dd HH:mm:ss.fff}][ERR][TaskQueueViewModel]     <2> Task Error: Recruit\r\n");
        }, manual: true);
        var cancelCoordinator = new ScriptExecutionCoordinator([cancelledRunner], _logs, _paths,
            () => new RunMonitorOptions(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(5)));
        var cancelled = await cancelCoordinator.RunAsync(ManifestService.CreateQueueRunManifest(maa), ExecutionSessionMode.ChildSession);
        Assert.Equal(RunHistoryItemStatus.Cancelled, cancelled.GetHistoryStatus());
    }

    public void Dispose()
    {
        _logs.Dispose();
        Directory.Delete(_paths.BaseDirectory, recursive: true);
    }
}

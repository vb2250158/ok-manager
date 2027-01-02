using System.IO.Pipes;
using System.Text.Json;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Core.Services.RunAdapters;
using ScriptManager.Win32;
using static ScriptManager.Core.Services.OfficialLauncher;

namespace ScriptManager.Tests;

public sealed class OfficialLauncherTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ok-launch-test-");
    private string Local(string name) => Path.Combine(_root.FullName, name);
    public void Dispose() => _root.Delete(true);

    private void Bind(string id, OfficialLauncherProfile profile)
    {
        var folder = Directory.CreateDirectory(Local("custom/official-launchers"));
        File.WriteAllText(Path.Combine(folder.FullName, id + ".json"), JsonSerializer.Serialize(profile, AgentMessage.JsonOptions));
    }

    [Theory]
    [InlineData("okww", "Client-Win64-Shipping.exe", "launcher.exe", null)]
    [InlineData("ok-nte", "HTGame.exe", "NTELauncher.exe", null)]
    [InlineData("zzz-od", "ZenlessZoneZero.exe", "launcher.exe", "绝区零")]
    [InlineData("ok-spa", "SilverPalaceClient-Win64-Shipping.exe", "Launcher.exe", null)]
    [InlineData("ok-ap", "AzurPromilia.exe", "launcher.exe", null)]
    [InlineData("m7a", "StarRail.exe", "launcher.exe", "崩坏：星穹铁道")]
    [InlineData("ok-end-field", "Endfield.exe", "Launcher.exe", null)]
    [InlineData("custom-ok-nikke-cn", "nikke.exe", "wegame.exe", "胜利女神：新的希望")]
    public void OnlyBoundOfficialEntryIsAccepted(string id, string client, string launcher, string? page)
    {
        var profile = new OfficialLauncherProfile(Local(launcher), Local(client), SelectedGame: page);
        Assert.Null(Validate(id, profile));
        Assert.NotNull(Validate(id, profile with { LauncherPath = Local(client) }));
        Assert.NotNull(Validate(id, profile with { LauncherPath = launcher }));
        Assert.NotNull(Validate(id, profile with { UiLauncherPath = Local("../fake/" + launcher) }));
        Assert.NotNull(Validate(id, profile with { Arguments = [Local(client)] }));
        Assert.NotNull(Validate(id, profile with { SelectedGame = "其他游戏" }));
        Assert.NotNull(Validate(id, profile with { StartButton = "立即购买" }));
        var custom = new ScriptManifest { Id = "custom-other", Executable = Local(client.ToUpperInvariant()) };
        Assert.Contains("本体", new AppPaths(_root.FullName).ResolveLaunch(custom).Error);
    }

    [Theory]
    [InlineData("maasp", false, true)]
    [InlineData("maasp", true, true)]
    [InlineData("MaaSP", true, true)]
    [InlineData("ok-sp", true, true)]
    [InlineData("ok-sp-xicheng-z", false, true)]
    [InlineData("maasp-local", true, false)]
    public void SilverPalaceAlternativesCannotReplaceABoundAssistant(string id, bool queued, bool alternative)
    {
        var paths = new AppPaths(_root.FullName);
        var manifest = new ScriptManifest { Id = id, Executable = "MaaSilverPalace.exe", IsQueueRun = queued };
        var arguments = queued ? "--autostart --quit-after-run" : "";
        var original = paths.ResolveSessionLaunch(manifest, arguments);
        Assert.Null(original.Error);
        Assert.False(Supports(id));

        Bind("ok-spa", new(Local("Launcher.exe"), Local("SilverPalaceClient-Win64-Shipping.exe")));
        var resolved = paths.ResolveSessionLaunch(manifest, arguments);
        if (alternative) Assert.Contains("未绑定", resolved.Error);
        else Assert.Null(resolved.Error);
        Assert.Equal(original.ExecutablePath, resolved.ExecutablePath);
    }

    [Fact]
    public void SilverPalaceVersionedWindowHostIsOnlyAnObservationTarget()
    {
        var host = Local("cn/1.2.8.2416/SilverPalaceLauncherCN.exe");
        var profile = new OfficialLauncherProfile(Local("cn/Launcher.exe"), Local("SilverPalaceClient-Win64-Shipping.exe"),
            UiLauncherPath: host);
        Assert.Null(Validate("ok-spa", profile));
        Assert.NotNull(Validate("ok-spa", profile with { LauncherPath = host }));
        Assert.NotNull(Validate("ok-spa", profile with { ClientPath = host }));
        Assert.NotNull(Validate("ok-spa", profile with { UiLauncherPath = Local("other/1.2.8.2416/SilverPalaceLauncherCN.exe") }));
        Assert.NotNull(Validate("ok-spa", profile with { UiLauncherPath = Local("cn/other/SilverPalaceLauncherCN.exe") }));
        Assert.NotNull(Validate("ok-ap", profile with { ClientPath = Local("AzurPromilia.exe") }));
        Assert.Contains("本体", new AppPaths(_root.FullName).ResolveLaunch(
            new ScriptManifest { Id = "custom-test", Executable = host }).Error);
    }

    [Fact]
    public void SilverRecoveryReloadsTheActiveBindingWithoutChangingEitherCleanupSwitch()
    {
        var paths = new AppPaths(_root.FullName);
        var manifest = new ScriptManifest
        {
            Id = "ok-spa", IsOkScript = true, Executable = Local("python.exe"),
            Source = new() { Type = DownloadSourceType.GitCheckout }
        }.ForOfficialClient();
        var helper = Path.Combine(Directory.CreateDirectory(Local("custom/attach-only")).FullName, "ok-spa.py");
        File.WriteAllText(helper, "");
        var file = Path.Combine(Directory.CreateDirectory(Local("custom/official-launchers")).FullName, "ok-spa.json");
        var launcher = Local("cn/Launcher.exe");
        var ui = Local("cn/1.2.3.4/SilverPalaceLauncherCN.exe");
        var json = new Dictionary<string, object>
        {
            ["launcherPath"] = launcher,
            ["clientPath"] = Local("game/SilverPalaceClient-Win64-Shipping.exe"),
            ["uiLauncherPath"] = ui,
            ["uiLauncherSha256"] = new string('a', 64),
            ["closeStartedClient"] = true,
            ["closeOwnedLauncher"] = true,
            ["timeoutSeconds"] = 210
        };

        var arguments = OkScriptTaskService.AppendTaskArguments("-X utf8 -u \"main.py\"",
            new(1, "daily", "AutoDailyTask"), new(1920, 1080));

        void Check(bool cleanup, bool recover, bool restart = false)
        {
            var contents = JsonSerializer.Serialize(json);
            File.WriteAllText(file, contents);
            var launch = paths.ResolveSessionLaunch(manifest, arguments);
            Assert.Null(launch.Error);
            Assert.Equal(manifest.Executable, launch.ExecutablePath);
            Assert.Contains(helper, launch.Arguments);
            Assert.True(SilverRestart.DailyEntry(new(launch.ExecutablePath, launch.Arguments)
                { UseShellExecute = false, RedirectStandardOutput = true }, helper));
            var actual = Assert.IsType<OfficialLauncherProfile>(launch.OfficialLauncher);
            Assert.Equal(launcher, actual.LauncherPath);
            Assert.Equal(ui, actual.UiLauncherPath);
            Assert.Equal(210, actual.TimeoutSeconds);
            Assert.Equal(cleanup, SilverSession.Enabled(manifest.Id, actual, mainDesktop: true));
            Assert.Equal(recover, SilverRecovery.Enabled(manifest.Id, actual, mainDesktop: true));
            Assert.False(SilverRecovery.Enabled(manifest.Id, actual, mainDesktop: false));
            Assert.Equal(restart, SilverRestart.Enabled(manifest.Id, actual, mainDesktop: true));
            Assert.False(SilverRestart.Enabled(manifest.Id, actual, mainDesktop: false));
            Assert.Equal(contents, File.ReadAllText(file));
        }

        Check(cleanup: true, recover: false);
        json["recoverWaitingSilverLauncher"] = true;
        Check(cleanup: true, recover: true);
        json["restartAfterSilverUpdate"] = true;
        Check(cleanup: true, recover: true, restart: true);
        json["closeOwnedLauncher"] = false;
        Check(cleanup: false, recover: true, restart: true);
        json["closeOwnedLauncher"] = true;
        json["closeStartedClient"] = false;
        Check(cleanup: false, recover: true, restart: true);
        json.Remove("recoverWaitingSilverLauncher");
        Check(cleanup: false, recover: false, restart: true);
        json["restartAfterSilverUpdate"] = false;
        Check(cleanup: false, recover: false);
    }

    [Fact]
    public void WutheringWavesVersionedUiCanOnlyBeObservedBelowTheOfficialRoot()
    {
        var ui = Local("game/3.2.0.2/launcher_main.exe");
        var profile = new OfficialLauncherProfile(Local("game/launcher.exe"), Local("Client-Win64-Shipping.exe"),
            UiLauncherPath: ui, Arguments: ["--game", "Aki"], StartButton: "进入游戏");
        Assert.Null(Validate("okww", profile));
        Assert.Null(Validate("okww", profile with { UiLauncherPath = Local("game/3.1.0.1/launcher.exe") }));
        Assert.Null(Validate("okww", profile with { UiLauncherPath = Local("game/3.3.1.0/launcher_main.exe") }));
        Assert.NotNull(Validate("okww", profile with { LauncherPath = ui }));
        Assert.NotNull(Validate("okww", profile with { Arguments = null }));
        Assert.NotNull(Validate("okww", profile with { Arguments = ["--game", "other"] }));
        foreach (var path in new[] { "other/3.2.0.2", "game", "game/3.2.0", "game/3.2.0.2.1", "game/other/3.2.0.2" })
            Assert.NotNull(Validate("okww", profile with { UiLauncherPath = Local(path + "/launcher_main.exe") }));
        Assert.NotNull(Validate("ok-ap", profile with { ClientPath = Local("AzurPromilia.exe"), Arguments = null }));
        Assert.True(IsClient(ui));
    }

    [Fact]
    public void KuroOnlyAcceptsOneSelectedWutheringWavesPageAndItsOwnWebViewButton()
    {
        var host = Local("3.2.0.2/launcher_main.exe");
        var browser = Path.GetFullPath(Local("3.2.0.2/KRWebViewRuntime/msedgewebview2.exe"));
        const string selected = "launcher-sidebar-game-item is-idle is-selected";
        const string action = "launcher-button launcher-button-normal main-action-button";
        KuroPage Page(string game = "鸣潮", string classes = selected, int buttonOwner = 7)
        {
            var page = new KuroPage(host);
            page.Observe(game, classes, 7, false);
            Assert.True(page.Observe("进入游戏", action, buttonOwner, true));
            return page;
        }
        Assert.True(Page().Ready(_ => browser));
        Assert.False(Page("战双帕弥什").Ready(_ => browser));
        Assert.False(Page(classes: "launcher-sidebar-game-item is-idle").Ready(_ => browser));
        Assert.False(Page(buttonOwner: 8).Ready(_ => browser));
        Assert.False(Page().Ready(_ => Local("other/KRWebViewRuntime/msedgewebview2.exe")));
        var duplicate = Page();
        duplicate.Observe("鸣潮", selected, 7, false);
        Assert.False(duplicate.Ready(_ => browser));
        var otherAction = Page();
        otherAction.Observe("更新", action, 7, true);
        Assert.False(otherAction.Ready(_ => browser));
        Assert.False(new KuroPage(host).Observe("进入游戏", "launcher-button", 7, true));
    }

    [Fact]
    public void OnlyTheMatchingOfficialShortcutArgumentsCanSelectAGame()
    {
        var zzz = new OfficialLauncherProfile(Local("launcher.exe"), Local("ZenlessZoneZero.exe"),
            Arguments: ["--game=nap_cn"], SelectedGame: "绝区零");
        Assert.Null(Validate("zzz-od", zzz));
        Assert.NotNull(Validate("zzz-od", zzz with { Arguments = ["--game=hkrpg_cn"] }));
        Assert.Null(Validate("m7a", zzz with
        {
            ClientPath = Local("StarRail.exe"), SelectedGame = "崩坏：星穹铁道", Arguments = ["--game=hkrpg_cn"]
        }));
        Assert.Null(Validate("okww", new(Local("launcher.exe"), Local("Client-Win64-Shipping.exe"),
            Arguments: ["--game", "Aki"])));
        Assert.Null(Validate("ok-end-field", new(Local("launcher.exe"), Local("Endfield.exe"),
            UiLauncherPath: Local("v1/Games.exe"), Arguments: ["--game=endfield", "--reason=4"])));
        var nte = new OfficialLauncherProfile(Local("NTELauncher.exe"), Local("HTGame.exe"),
            UiLauncherPath: Local("NTELauncher/NTEGame.exe"));
        Assert.Null(Validate("ok-nte", nte));
        Assert.NotNull(Validate("ok-nte", nte with { LauncherPath = nte.UiLauncherPath! }));
        Assert.True(IsClient(nte.UiLauncherPath!));
        Assert.True(IsApStartGroup("LaunchGameBtn_launchGameBtn_container_full__eGMED font-cn-bold"));
        Assert.False(IsApStartGroup("LaunchGameBtn_launchGameBtn_container__S4SST"));
    }

    [Fact]
    public async Task SingleTaskAndDefaultCheckoutKeepArgumentsAndOnlyUseTheAttachScript()
    {
        var manifest = new ScriptManifest
        {
            Id = "ok-nte", IsOkScript = true, Source = new() { Type = DownloadSourceType.GitCheckout },
            Executable = Local("python.exe"), Arguments = "-X utf8 -u \"main.py\"",
            QueueArguments = "-t DailyRoutineTask -e --auto-start true"
        };
        var paths = new AppPaths(_root.FullName);
        var adapters = new ScriptRunAdapterRegistry();
        var desktop = ExecutionTarget.Desktop(ExecutionSessionMode.MainDesktop);
        Bind(manifest.Id, new(Local("NTELauncher.exe"), Local("HTGame.exe")));
        using var daily = await adapters.PrepareAsync(ManifestService.CreateQueueRunManifest(manifest),
            _root.FullName, desktop, null, true);
        Assert.True(daily.Manifest.RequiresOfficialClient);
        Assert.False(manifest.RequiresOfficialClient);
        Assert.Contains("只连接", paths.ResolveSessionLaunch(daily.Manifest, null).Error);
        var bootstrap = Path.Combine(Directory.CreateDirectory(Local("custom/attach-only")).FullName, "ok-nte.py");
        File.WriteAllText(bootstrap, "");
        var launch = paths.ResolveSessionLaunch(daily.Manifest, null);
        Assert.Null(launch.Error);
        Assert.NotNull(launch.OfficialLauncher);
        Assert.Equal($"-I -B -X utf8 -u \"{bootstrap}\" -t DailyRoutineTask -e", launch.Arguments);
        var special = paths.ResolveSessionLaunch(manifest, manifest.Arguments + " -t 4 -e --headless");
        Assert.NotNull(special.OfficialLauncher);
        Assert.EndsWith(" -t 4 -e --headless", special.Arguments);
        var settings = paths.ResolveSessionLaunch(manifest, null);
        Assert.Null(settings.OfficialLauncher);
        Assert.Contains(bootstrap, settings.Arguments);
    }

    [Fact]
    public async Task QueueKeepsItsResolvedAccountWithoutModifyingTheConfiguration()
    {
        var manifest = new ScriptManifest { Id = "m7a", March7thAccount = "all", CompletionLogPattern = "done" };
        using var run = await new ScriptRunAdapterRegistry().PrepareAsync(manifest, _root.FullName,
            ExecutionTarget.Desktop(ExecutionSessionMode.ChildSession), null, true);
        Assert.True(run.Manifest.RequiresOfficialClient);
        Assert.False(manifest.RequiresOfficialClient);
        Assert.Equal("all", run.Manifest.March7thAccount);
        Assert.Equal("done", run.Manifest.CompletionLogPattern);
    }

    [Fact]
    public async Task MissingBindingAndMissingLauncherDoNotStartTheHelperOrBlockTheNextProject()
    {
        var paths = new AppPaths(_root.FullName);
        using var logs = new LogHubService(paths);
        using var runner = new MainDesktopScriptRunner(paths, logs, new Win32ProcessJobFactory());
        var blocked = new ScriptManifest
        {
            Id = "zzz-od", Executable = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            InstallDirectory = _root.FullName, WorkingDirectory = _root.FullName, Arguments = "/d /c echo wrong>wrong.txt"
        }.ForOfficialClient();
        var missing = await runner.RunAsync(blocked);
        Assert.True(missing.PreflightFailed);
        Assert.True(missing.StoppedBeforeDesktopStart);
        Assert.Contains("绑定", missing.ErrorMessage);
        var profile = new OfficialLauncherProfile(Local("launcher.exe"), Local("ZenlessZoneZero.exe"), SelectedGame: "绝区零");
        Bind(blocked.Id, profile);
        var unverified = await runner.RunAsync(blocked);
        Assert.True(unverified.PreflightFailed);
        Assert.True(unverified.StoppedBeforeDesktopStart);
        Assert.Null(unverified.AssistantStartedAt);
        Assert.Contains("只连接", unverified.ErrorMessage);
        var python = Path.Combine(Directory.CreateDirectory(Local(".venv/Scripts")).FullName, "python.exe");
        var entry = Local("zzz-od.py");
        File.WriteAllText(python, "");
        File.WriteAllText(entry, "");
        Bind(blocked.Id, profile with
        {
            HelperPath = python, HelperWorkingDirectory = _root.FullName,
            HelperArguments = ["-I", "-B", "-u", "-X", "utf8", entry]
        });
        blocked.Arguments = "--onedragon --close-game";
        var prepared = paths.ResolveSessionLaunch(blocked, null);
        Assert.Equal(python, prepared.ExecutablePath);
        Assert.EndsWith("--onedragon", prepared.Arguments);
        Assert.DoesNotContain(_root.FullName, prepared.DisplayArguments);
        var result = await runner.RunAsync(blocked);
        Assert.True(result.PreflightFailed);
        Assert.True(result.StoppedBeforeDesktopStart);
        Assert.Contains("找不到官方启动器", result.ErrorMessage);
        Assert.Equal(RunHistoryItemStatus.Failed, (result with { ExitCode = 0, ErrorMessage = null }).GetHistoryStatus());
        Assert.False(File.Exists(Local("wrong.txt")));
        var next = await runner.RunAsync(new ScriptManifest
        {
            Id = "unrelated", Executable = blocked.Executable, InstallDirectory = _root.FullName, WorkingDirectory = _root.FullName,
            Arguments = "/d /c echo ok>next.txt"
        });
        Assert.False(next.PreflightFailed);
        Assert.False(next.DesktopStartNotAttempted);
        Assert.NotNull(next.AssistantStartedAt);
        Assert.Equal(0, next.ExitCode);
        Assert.True(File.Exists(Local("next.txt")));
    }

    [Fact]
    public void HoyoSourceHelperKeepsSingleTasksAndRejectsUnboundAccountRotation()
    {
        var entry = Path.Combine(Directory.CreateDirectory(Local("tools")).FullName, "ok_manager.py");
        File.WriteAllText(entry, "");
        var python = Local(".venv/Scripts/python.exe");
        Bind("m7a", new(Local("launcher.exe"), Local("StarRail.exe"), SelectedGame: "崩坏：星穹铁道",
            HelperPath: python, HelperWorkingDirectory: _root.FullName, HelperArguments: ["-X", "utf8", entry]));
        var paths = new AppPaths(_root.FullName);
        var manifest = new ScriptManifest { Id = "m7a", Executable = "packaged.exe" };
        var setup = paths.ResolveSessionLaunch(manifest, null);
        Assert.EndsWith("packaged.exe", setup.ExecutablePath);
        Assert.Null(setup.OfficialLauncher);
        var args = "daily --non-interactive --after-finish Exit";
        var task = paths.ResolveSessionLaunch(manifest, args);
        Assert.Null(task.Error);
        Assert.Equal(python, task.ExecutablePath);
        Assert.EndsWith(args, task.Arguments);
        Assert.NotNull(paths.ResolveSessionLaunch(manifest, args + " --account all").Error);
    }

    [Fact]
    public async Task OldAgentCannotRunAHelperWithoutItsPreflight()
    {
        using var logs = new LogHubService(new AppPaths(_root.FullName));
        using var host = new ChildSessionPipeHost(logs);
        host.StartListening("OKManager.TestLauncher." + Guid.NewGuid().ToString("N"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var pipe = new NamedPipeClientStream(".", host.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeout.Token);
        using var reader = new StreamReader(pipe);
        await using var writer = new StreamWriter(pipe) { AutoFlush = true };
        Assert.NotNull(await reader.ReadLineAsync(timeout.Token));
        await writer.WriteLineAsync(new AgentMessage { Type = AgentMessageType.Pong }.SerializeLine());
        var result = await host.RunScriptAsync(new ScriptManifest { Id = "okww" }, "unused.exe", "", _root.FullName,
            timeout.Token, officialLauncher: new(Local("launcher.exe"), Local("Client-Win64-Shipping.exe")));
        Assert.True(result.PreflightFailed);
        Assert.Contains("不支持官方启动器", result.ErrorMessage);
        Assert.Null(result.AssistantStartedAt);
    }

    [Fact]
    public async Task UnresponsiveChildStopReturnsAndLateExitDoesNotChangeTheResult()
    {
        var time = DateTimeOffset.Now.AddMinutes(-1);
        var pending = new ChildSessionPipeHost.PendingRun { Started = true, StartedAt = time };
        await pending.LimitStopAsync("okww", TimeSpan.FromMilliseconds(10));
        pending.Complete(new ScriptRunResult("okww", 0, false));
        var result = await pending.Task;
        Assert.True(result.WasCancelled);
        Assert.False(result.PreflightFailed);
        Assert.Equal(time, result.AssistantStartedAt);
        Assert.Contains("尚未确认停止", result.ErrorMessage);
    }

    [Fact]
    public async Task ChildSessionChecksTheTransmittedProfileBeforeItStartsTheHelper()
    {
        var request = new AgentMessage
        {
            Type = AgentMessageType.StartScript, ScriptId = "m7a",
            Executable = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = "/d /c echo wrong>wrong.txt", WorkingDirectory = _root.FullName,
            OfficialLauncher = new(Local("launcher.exe"), Local("StarRail.exe"), SelectedGame: "绝区零")
        };
        var messages = new List<AgentMessage>();
        await Agent.Program.StartScriptAsync(AgentMessage.DeserializeLine(request.SerializeLine())!, CancellationToken.None,
            _ => Task.FromResult(true), message => { messages.Add(message); return Task.CompletedTask; });
        Assert.DoesNotContain(messages, message => message.Type == AgentMessageType.ScriptStarted);
        var exit = Assert.Single(messages, message => message.Type == AgentMessageType.ScriptExited);
        Assert.Contains("当前游戏页", exit.Message);
        Assert.False(File.Exists(Local("wrong.txt")));
    }

    [Fact]
    public async Task UpdateRestartAndStableClientAreObservedWithoutRepeatedClicks()
    {
        var actions = new List<string>();
        Action Signal(string value) => () => actions.Add(value);
        var launch = new Observation(Step.Launch, Signal("launch"));
        var select = ChooseAction(false, false, [Signal("select")], [], [Signal("wrong game")]);
        var update = ChooseAction(true, false, [], [Signal("update")], []);
        var start = ChooseAction(true, false, [], [], [Signal("start")]);
        var transient = new Observation(Step.Ready, Client: new(42, 123, 1, Local("StarRail.exe")));
        var game = new Observation(Step.Ready, Client: new(42, 123, 2, Local("StarRail.exe")));
        var states = new Queue<Observation?>([launch, launch, select, update, update, null, start, start,
            transient, new(Step.Wait), launch, transient, game, game]);
        var started = 0;
        var actual = await WaitForClientAsync(() => states.Dequeue() ?? throw new FileNotFoundException(),
            _ => Task.CompletedTask, _ => { }, CancellationToken.None, () => started++);
        Assert.Equal(1, started);
        Assert.Empty(states);
        Assert.Equal(game.Client, actual);
        Assert.Equal(["launch", "select", "update", "start"], actions);
    }

    [Fact]
    public async Task ReusesExistingClientAndCancelsBeforeAnyStaleClick()
    {
        var ready = new Observation(Step.Ready, Client: new(43, 123, 2, Local("StarRail.exe")));
        var result = await WaitForClientAsync(() => ready, _ => Task.CompletedTask, _ => { }, CancellationToken.None,
            () => Assert.Fail("An existing game must never receive a close ticket."));
        Assert.Equal(ready.Client, result);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitForClientAsync(() =>
        {
            cancel.Cancel();
            return new Observation(Step.Start, () => Assert.Fail("Stale action."));
        }, _ => Task.CompletedTask, _ => { }, cancel.Token));
    }

    [Fact]
    public async Task CloseIsOnlyRequestedForThisSuccessfulRunAndVerifiedClaim()
    {
        var requests = 0;
        var result = new ScriptRunResult("okww", 0, false)
        {
            ReportId = Guid.NewGuid(),
            RequestClose = _ => { requests++; return Task.FromResult("closed"); }
        };
        var row = new RunHistoryItem
        {
            Status = RunHistoryItemStatus.Succeeded, ScriptId = result.ScriptId,
            ReportId = result.ReportId, Completed = true, ScreenshotMatched = true
        };
        Assert.Null(await result.CloseClaimedClientAsync(row, default));
        row.PostClaimFile = "claimed.jpg";
        Assert.Null(await result.CloseClaimedClientAsync(row, new CancellationToken(true)));
        Assert.Null(await (result with { ReportId = Guid.NewGuid() }).CloseClaimedClientAsync(row, default));
        Assert.Null(await (result with { ExitCode = 1 }).CloseClaimedClientAsync(row, default));
        Assert.Null(await (result with { TimedOut = true }).CloseClaimedClientAsync(row, default));
        row.ScreenshotMatched = false;
        Assert.Null(await result.CloseClaimedClientAsync(row, default));
        row.ScreenshotMatched = true;
        row.Completed = false;
        Assert.Null(await result.CloseClaimedClientAsync(row, default));
        row.Completed = true;
        Assert.Equal("closed", await result.CloseClaimedClientAsync(row, default));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task ExplicitFinalIdleSignalDoesNotPromoteAnUnverifiedClaim()
    {
        var close = new CloseRequest(new Window(61, 123, 2, Local("StarRail.exe")));
        close.ObserveOutput("fake OK_MANAGER_CLIENT_IDLE");
        Assert.False(close.Idle);
        close.ObserveOutput("OK_MANAGER_CLIENT_IDLE");
        close.ObserveOutput("login required");
        Assert.False(close.Idle);
        close.ObserveOutput("OK_MANAGER_CLIENT_IDLE");
        close.ObserveOutput(null);
        Assert.True(close.Idle);
        var id = Guid.NewGuid();
        var result = new ScriptRunResult("m7a", 0, false)
        {
            ReportId = id, ClientIdle = close.Idle, RequestClose = _ => Task.FromResult("closed")
        };
        var row = new RunHistoryItem
        {
            ReportId = id, ScriptId = "m7a", Status = RunHistoryItemStatus.Succeeded, Completed = false,
            ScreenshotMatched = false, ClaimReason = "templates-missing"
        };
        Assert.Null(await result.CloseClaimedClientAsync(row, new CancellationToken(true)));
        Assert.Null(await (result with { WasCancelled = true }).CloseClaimedClientAsync(row, default));
        Assert.Equal("closed", await result.CloseClaimedClientAsync(row, default));
        Assert.False(row.Completed);
        Assert.False(row.ScreenshotMatched);
        Assert.Equal("templates-missing", row.ClaimReason);
    }

    [Fact]
    public async Task CloseRechecksWindowIdentityAndOnlyWaitsForABoundedInterval()
    {
        var window = new Window(51, 79, 100, Local("StarRail.exe"));
        var requests = 0;
        var ticks = 0;
        bool Send() { requests++; return true; }
        Task Delay(CancellationToken _) { ticks++; return Task.CompletedTask; }
        foreach (var other in new Window?[] { null, window with { Pid = 52 }, window with { Handle = 80 },
                     window with { Created = 101 }, window with { Image = Local("other.exe") } })
            await CloseWindowAsync(window, () => other, Send, Delay, default);
        Assert.Equal(0, requests);
        Assert.Equal(0, ticks);
        var timedOut = await CloseWindowAsync(window, () => window, Send, Delay, default);
        Assert.Contains("继续队列", timedOut);
        Assert.Equal(1, requests);
        Assert.Equal(15, ticks);
        var closed = await CloseWindowAsync(window, () => ticks < 17 ? window : null, Send, Delay, default);
        Assert.Contains("已关闭", closed);
        Assert.Equal(2, requests);
        Assert.Equal(17, ticks);
    }

    [Fact]
    public void SharedLaunchersRejectOtherPagesAndAmbiguousOrLoginControls()
    {
        const string host = "https://hyp-api.mihoyo.com/hypfe/index.html#/";
        Assert.True(IsGamePage("绝区零", host + "nap_cn"));
        Assert.True(IsGamePage("崩坏：星穹铁道", host + "hkrpg_cn"));
        Assert.False(IsGamePage("绝区零", host + "hkrpg_cn"));
        Assert.False(IsGamePage("绝区零", "https://example.org/hypfe/index.html#/nap_cn"));
        Assert.False(IsGamePage("绝区零", "https://hyp-api.mihoyo.com:9999/hypfe/index.html#/nap_cn"));
        static void Forbidden() => Assert.Fail("A control on another page was used.");
        Assert.Null(ChooseAction(false, false, [], [], [Forbidden]).Invoke);
        Assert.Null(ChooseAction(true, false, [], [Forbidden], [Forbidden]).Invoke);
        Assert.Null(ChooseAction(true, false, [], [], [Forbidden, Forbidden]).Invoke);
        Assert.Throws<InvalidOperationException>(() => ChooseAction(true, true, [], [], [Forbidden]));
    }
}

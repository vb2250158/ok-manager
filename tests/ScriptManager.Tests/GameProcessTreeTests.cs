using System.Diagnostics;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public class GameProcessTreeTests
{
    private const string GameRoot = @"D:\Games\Wuthering Waves\Wuthering Waves Game";

    private static JobProcessInfo P(int id, int parent, string? path) => new(id, parent, path);

    [Fact]
    public void Finds_game_its_launcher_and_their_children()
    {
        var processes = new[]
        {
            P(10, 1, $@"{GameRoot}\Wuthering Waves.exe"),
            P(11, 10, $@"{GameRoot}\Client\Binaries\Win64\Client-Win64-Shipping.exe"),
            P(12, 10, $@"{GameRoot}\Client\Binaries\Win64\ThirdParty\KRWebClient.exe"),
        };

        var game = GameProcessTree.Find(processes, "Client-Win64-Shipping.exe");

        Assert.Equal(new[] { 10, 11, 12 }, game.Order());
    }

    [Fact]
    public void Script_that_started_the_game_is_not_part_of_it()
    {
        var processes = new[]
        {
            P(5, 1, @"E:\projects\ok-wuthering-waves\.venv\Scripts\python.exe"),
            P(6, 5, @"E:\Python312\python.exe"),
            P(10, 6, $@"{GameRoot}\Wuthering Waves.exe"),
            P(11, 10, $@"{GameRoot}\Client\Binaries\Win64\Client-Win64-Shipping.exe"),
        };

        var game = GameProcessTree.Find(processes, "Client-Win64-Shipping");

        Assert.Equal(new[] { 10, 11 }, game.Order());
    }

    [Fact]
    public void Game_started_directly_by_the_script()
    {
        var processes = new[]
        {
            P(5, 1, @"E:\ok-manager\installed\m7a\March7th Assistant.exe"),
            P(7, 5, @"D:\Star Rail\Game\StarRail.exe"),
        };

        Assert.Equal(new[] { 7 }, GameProcessTree.Find(processes, "StarRail.exe").Order());
    }

    [Fact]
    public void No_game_name_or_no_game_process_finds_nothing()
    {
        var processes = new[] { P(5, 1, @"C:\a\script.exe"), P(6, 5, null) };

        Assert.Empty(GameProcessTree.Find(processes, null));
        Assert.Empty(GameProcessTree.Find(processes, "Client-Win64-Shipping.exe"));
    }

    private const string NteRoot = @"G:\Neverness To Everness";
    private const string NteGame = "HTGame.exe";

    private static JobProcessInfo OkNte => P(5, 1, @"E:\ok-manager\installed\ok-nte\ok-nte.exe");
    private static JobProcessInfo NteLauncher => P(20, 5, $@"{NteRoot}\NTELauncher\NTEGame.exe");
    private static JobProcessInfo NteBrowser => P(22, 20, $@"{NteRoot}\NTELauncher\NTEBrowser.exe");
    private static JobProcessInfo NteWebBooster => P(23, 20, $@"{NteRoot}\NTELauncher\NTEWebBooster.exe");
    private static JobProcessInfo NteGameProcess => P(21, 20, $@"{NteRoot}\Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe");

    [Fact]
    public void Finds_launcher_in_sibling_folder_under_same_game_root()
    {
        var processes = new[] { OkNte, NteLauncher, NteBrowser, NteWebBooster, NteGameProcess };

        var game = GameProcessTree.Find(processes, NteGame);

        Assert.Equal(new[] { 20, 21, 22, 23 }, game.Order());
    }

    [Fact]
    public void Finds_launcher_in_sibling_folder_when_parent_chain_is_broken()
    {
        // Intermediate bootstrapper PID 999 already exited, so HTGame.exe's ParentId is no longer in the job.
        var detachedGame = P(21, 999, $@"{NteRoot}\Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe");
        var nteUpdate = P(24, 20, $@"{NteRoot}\NTELauncher\NTEUpdate.exe");
        var processes = new[] { OkNte, NteLauncher, NteBrowser, NteWebBooster, nteUpdate, detachedGame };

        var game = GameProcessTree.Find(processes, NteGame, @"E:\ok-manager\installed\ok-nte");

        Assert.Equal(new[] { 20, 21, 22, 23, 24 }, game.Order());
    }

    [Fact]
    public void Tracker_recognizes_launcher_when_game_ran_outside_job_object()
    {
        var gamePath = $@"{NteRoot}\Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe";
        var externalFound = true;
        var tracker = new GameProcessTracker(
            NteGame,
            @"E:\ok-manager\installed\ok-nte",
            _ => externalFound ? new[] { gamePath } : Array.Empty<string>());

        // While the game runs outside the job, the launcher and its helpers in the job are recognized.
        Assert.Equal(new[] { 20, 22, 23 }, tracker.Observe(new[] { OkNte, NteLauncher, NteBrowser, NteWebBooster }).Order());

        // After the game exits, the tracker still remembers the launcher and its directory.
        externalFound = false;
        var lateHelper = P(25, 999, $@"{NteRoot}\NTELauncher\NTEUpdate.exe");
        Assert.Equal(new[] { 20, 22, 23, 25 }, tracker.Observe(new[] { OkNte, NteLauncher, NteBrowser, NteWebBooster, lateHelper }).Order());
    }

    [Fact]
    public void Script_in_sibling_folder_is_not_treated_as_game_launcher()
    {
        var script = P(5, 1, @"D:\Games\ok-nte\ok-nte.exe");
        var launcher = P(20, 5, @"D:\Games\Neverness To Everness\NTELauncher\NTEGame.exe");
        var gameProc = P(21, 20, @"D:\Games\Neverness To Everness\Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe");

        var game = GameProcessTree.Find(new[] { script, launcher, gameProc }, NteGame, @"D:\Games\ok-nte");

        Assert.Equal(new[] { 20, 21 }, game.Order());
    }

    [Fact]
    public void Script_at_drive_root_sibling_is_not_treated_as_game_launcher()
    {
        var script = P(5, 1, @"D:\ok-nte\ok-nte.exe");
        var gameProc = P(21, 5, @"D:\Neverness To Everness\Client\WindowsNoEditor\HT\Binaries\Win64\HTGame.exe");

        var game = GameProcessTree.Find(new[] { script, gameProc }, NteGame);

        Assert.Equal(new[] { 21 }, game.Order());
    }

    [Fact]
    public void Tracker_keeps_the_launcher_as_game_after_the_game_exits()
    {
        var tracker = new GameProcessTracker(NteGame);
        Assert.Equal(new[] { 20, 21, 22, 23 }, tracker.Observe(new[] { OkNte, NteLauncher, NteBrowser, NteWebBooster, NteGameProcess }).Order());

        // The script killed HTGame.exe and left the launcher and its web helpers open.
        Assert.Equal(new[] { 20, 22, 23 }, tracker.Observe(new[] { OkNte, NteLauncher, NteBrowser, NteWebBooster }).Order());
        Assert.Empty(GameProcessTree.Find(new[] { OkNte, NteLauncher, NteBrowser, NteWebBooster }, NteGame));
    }

    [Fact]
    public void Tracker_adds_later_children_of_the_launcher_and_forgets_exited_processes()
    {
        var tracker = new GameProcessTracker(NteGame);
        tracker.Observe(new[] { OkNte, NteLauncher, NteGameProcess });

        var helper = P(22, 20, $@"{NteRoot}\Launcher\WebHelper.exe");
        Assert.Equal(new[] { 20, 22 }, tracker.Observe(new[] { OkNte, NteLauncher, helper }).Order());

        // PID 20 exited and was reused by an unrelated script process: not the game any more.
        Assert.Empty(tracker.Observe(new[] { OkNte }));
        Assert.Empty(tracker.Observe(new[] { OkNte, P(20, 5, @"C:\Python\python.exe") }));
    }

    [Fact]
    public async Task Wait_ends_when_only_the_launcher_of_an_exited_game_is_left()
    {
        var tracker = new GameProcessTracker(NteGame);
        tracker.Observe(new[] { OkNte, NteLauncher, NteGameProcess });

        var job = new FakeJob(new[] { NteLauncher });
        var reported = new List<IReadOnlyList<JobProcessInfo>>();
        var game = await job.WaitForScriptProcessesExitAsync(tracker, reported.Add, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { 20 }, game.Select(p => p.Id));
        Assert.Empty(reported);
    }

    [Fact]
    public async Task Wait_reports_the_script_processes_it_waits_for()
    {
        var job = new FakeJob(
            new[] { P(6, 1, @"C:\script\helper.exe") },
            Array.Empty<JobProcessInfo>());
        var reported = new List<IReadOnlyList<JobProcessInfo>>();

        var game = await job.WaitForScriptProcessesExitAsync(new GameProcessTracker(NteGame), reported.Add, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(game);
        Assert.Equal(new[] { 6 }, Assert.Single(reported).Select(p => p.Id));
        Assert.Equal("helper.exe (PID 6)", ProcessJobExtensions.DescribeProcesses(reported[0]));
    }

    [Fact]
    public async Task Wait_does_not_wait_for_an_adb_server_the_script_started()
    {
        // ALAS exited after starting the adb server ("daemon started successfully"); the server never exits.
        var job = new FakeJob(new[] { P(30, 5, @"I:\BLHX\AzurLaneAutoScript\toolkit\Lib\site-packages\adbutils\binaries\adb.exe") });
        var reported = new List<IReadOnlyList<JobProcessInfo>>();

        var left = await job.WaitForScriptProcessesExitAsync(new GameProcessTracker(null), reported.Add, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { 30 }, left.Select(p => p.Id));
        Assert.Empty(reported);
    }

    [Fact]
    public async Task Wait_does_not_wait_for_ime_helper_spawned_inside_script_job()
    {
        // Sogou IME injects into GUI scripts (e.g. BetterGI) and spawns SogouCloud.exe inside the Job Object.
        var job = new FakeJob(new[] { P(34252, 33376, @"C:\Program Files (x86)\SogouInput\SogouCloud.exe") });
        var reported = new List<IReadOnlyList<JobProcessInfo>>();

        var left = await job.WaitForScriptProcessesExitAsync(new GameProcessTracker("YuanShen.exe"), reported.Add, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { 34252 }, left.Select(p => p.Id));
        Assert.Empty(reported);
    }

    [Fact]
    public async Task Wait_does_not_wait_for_mumu_manager_and_its_conhost_left_by_m9a()
    {
        // M9A (MaaFramework) runs MuMuManager.exe to enumerate the MuMu instances. After m9a.exe
        // exits, the CLI helper and its console host can still be alive inside the Job Object.
        var job = new FakeJob(new[]
        {
            P(7908, 26092, @"C:\Program Files\Netease\MuMuPlayer-12.0\nx_main\MuMuManager.exe"),
            P(5716, 7908, @"C:\Windows\System32\conhost.exe"),
        });
        var reported = new List<IReadOnlyList<JobProcessInfo>>();

        var left = await job.WaitForScriptProcessesExitAsync(new GameProcessTracker(null), reported.Add,
            CancellationToken.None, m9aProcessId: 26092).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { 5716, 7908 }, left.Select(p => p.Id).OrderBy(id => id));
        Assert.Empty(reported);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task Wait_keeps_unrelated_console_hosts_and_real_workers(int? m9aRoot)
    {
        var job = new FakeJob(new[]
        {
            P(2, 1, "MuMuManager.exe"), P(3, 2, "conhost.exe"),
            P(4, 1, "worker.exe"), P(5, 4, "conhost.exe"), P(6, 4, "MuMuManager.exe")
        }, Array.Empty<JobProcessInfo>());
        var reported = new List<IReadOnlyList<JobProcessInfo>>();
        var left = await job.WaitForScriptProcessesExitAsync(new GameProcessTracker(null), reported.Add,
            CancellationToken.None, m9aRoot).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(left);
        Assert.Equal(m9aRoot.HasValue ? new[] { 4, 5, 6 } : new[] { 2, 3, 4, 5, 6 },
            Assert.Single(reported).Select(p => p.Id));
    }

    [Fact]
    public async Task Wait_does_not_wait_for_taptap_and_orphaned_conhost_after_script_exits()
    {
        // TapTap-distributed games (e.g. NTE / Endfield) leave TapTap.exe Electron processes
        // and sometimes a console host kept alive by the inherited console handle (#137).
        var job = new FakeJob(new[]
        {
            P(16512, 15724, @"C:\Windows\System32\conhost.exe"), // parent script PID 15724 already exited
            P(5216, 15724, @"I:\TapTap\TapTap.exe"),
            P(12840, 5216, @"I:\TapTap\TapTap.exe"),
            P(49216, 5216, @"I:\TapTap\TapTap.exe"),
        });
        var reported = new List<IReadOnlyList<JobProcessInfo>>();

        var left = await job.WaitForScriptProcessesExitAsync(
            new GameProcessTracker("Endfield.exe"), reported.Add, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { 5216, 12840, 16512, 49216 }, left.Select(p => p.Id).OrderBy(id => id));
        Assert.Empty(reported);
    }

    [Fact]
    public async Task Stop_interrupts_the_worker_wait_even_with_taptap_descendants()
    {
        using var stop = new CancellationTokenSource();
        var job = new FakeJob(new[]
        {
            P(43, 42, "webview.exe"),
            P(42, 41, "service.exe"),
            P(41, 40, "TapTap.exe"),
            P(44, 40, "worker.exe"),
        });
        var wait = job.WaitForScriptProcessesExitAsync(new GameProcessTracker("Endfield.exe"), pending =>
        {
            Assert.Equal(44, Assert.Single(pending).Id);
            stop.Cancel();
        }, stop.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Wait_still_waits_for_script_process_when_taptap_is_also_present()
    {
        var job = new FakeJob(
            new[]
            {
                P(16512, 15724, @"C:\Windows\System32\conhost.exe"),
                P(34948, 15724, @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\msedgewebview2.exe"),
                P(5216, 15724, @"I:\TapTap\TapTap.exe"),
            },
            new[]
            {
                P(16512, 15724, @"C:\Windows\System32\conhost.exe"),
                P(5216, 15724, @"I:\TapTap\TapTap.exe"),
            });
        var reported = new List<IReadOnlyList<JobProcessInfo>>();

        var left = await job.WaitForScriptProcessesExitAsync(
            new GameProcessTracker("Endfield.exe"), reported.Add, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { 5216, 16512 }, left.Select(p => p.Id).OrderBy(id => id));
        Assert.Equal(new[] { 16512, 34948 }, Assert.Single(reported).Select(p => p.Id).OrderBy(id => id));
    }

    [Theory]
    [InlineData(@"C:\platform-tools\adb.exe", true)]
    [InlineData(@"D:\Nox\bin\nox_adb.exe", true)]
    [InlineData(@"C:\Program Files\BlueStacks_nxt\HD-Adb.exe", true)]
    [InlineData(@"C:\Program Files (x86)\SogouInput\SogouCloud.exe", true)]
    [InlineData(@"C:\Program Files\Tencent\WeType\MetasequoiaImeServer.exe", true)]
    [InlineData(@"C:\Program Files\Tencent\WeType\MetasequoiaImeWatchdog.exe", true)]
    [InlineData(@"C:\Windows\System32\ctfmon.exe", true)]
    [InlineData(@"I:\TapTap\TapTap.exe", true)]
    [InlineData(@"C:\Program Files\Netease\MuMuPlayer-12.0\nx_main\MuMuManager.exe", false)]
    [InlineData(@"C:\Windows\System32\conhost.exe", false)]
    [InlineData(@"C:\a\python.exe", false)]
    [InlineData(null, false)]
    public void Background_services_are_recognized_by_name(string? path, bool expected)
    {
        Assert.Equal(expected, BackgroundServiceProcesses.IsBackgroundService(path));
    }

    private sealed class FakeJob(params IReadOnlyList<JobProcessInfo>[] snapshots) : IProcessJob
    {
        private int _next;

        public IReadOnlyList<JobProcessInfo> GetProcesses()
            => snapshots[Math.Min(_next++, snapshots.Length - 1)];

        public int ActiveProcessCount => GetProcesses().Count;
        public IReadOnlyList<int> GetProcessIds() => GetProcesses().Select(p => p.Id).ToList();
        public void AssignProcess(Process process) { }
        public void AssignProcessHandle(IntPtr processHandle) { }
        public void Terminate(uint exitCode = 1) { }
        public void KeepProcessesOnClose() { }
        public void Dispose() { }
    }

    [Fact]
    public void Released_job_leaves_processes_running_when_closed()
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 30 127.0.0.1")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        try
        {
            var job = new JobObject();
            job.AssignProcess(process);
            job.KeepProcessesOnClose();
            job.Dispose();

            Assert.False(process.WaitForExit(500));
        }
        finally
        {
            process.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public void Job_lists_processes_with_parent_and_path()
    {
        using var job = new JobObject();
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        })!;
        try
        {
            job.AssignProcess(process);
            var self = job.GetProcesses().Single(p => p.Id == process.Id);
            Assert.Equal(Environment.ProcessId, self.ParentId);
            Assert.EndsWith("cmd.exe", self.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            job.Terminate();
        }
    }
}

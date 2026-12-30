using Avalonia;
using Avalonia.Media;
using ScriptManager.App.Services;
using ScriptManager.Core.Services;
using ScriptManager.Win32;
using System;
using System.Diagnostics;
using System.Linq;

namespace ScriptManager.App;

sealed class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        StartupTrace.Mark("main");
        var isAutoStart = args.Any(a => string.Equals(a, WindowsStartupService.AutoStartArgument, StringComparison.OrdinalIgnoreCase));
        var isWake = args.Any(a => string.Equals(a, WakeTaskService.WakeArgument, StringComparison.OrdinalIgnoreCase));

        try
        {
            return Run(args, isAutoStart, isWake);
        }
        catch (StateReadException ex)
        {
            // Logon and wake check state before taking the mutex. The running instance owns the schedule.
            if (isAutoStart || isWake)
            {
                using var instance = SingleInstanceGuard.TryAcquire();
                if (instance is null)
                    return 0;
            }
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int Run(string[] args, bool isAutoStart, bool isWake)
    {
        if (args.Length > 0)
        {
            if (string.Equals(args[0], "--repair-child-session", StringComparison.OrdinalIgnoreCase))
            {
                var (success, _) = ChildSessionEnvironmentService.RepairElevated();
                return success ? 0 : 1;
            }

            if (string.Equals(args[0], "--launch-child-agent", StringComparison.OrdinalIgnoreCase) &&
                args.Length >= 3 &&
                uint.TryParse(args[1], out var sessionId))
            {
                return RunLaunchChildAgent(sessionId, args[2]).HelperExitCode;
            }

            if (string.Equals(args[0], "--launch-child-agent-service", StringComparison.OrdinalIgnoreCase) &&
                args.Length >= 4 &&
                uint.TryParse(args[1], out var svcSessionId))
            {
                var pipeName = args[2];
                var serviceName = args[3];
                return ChildSessionProcessLauncher.RunOneShotServiceEntry(
                    serviceName,
                    () => RunLaunchChildAgent(svcSessionId, pipeName).Success);
            }
        }

        // Started by Windows logon auto-start: never run inside a Windows Child Session
        // or if auto-start is disabled in config.
        if (isAutoStart)
        {
            if (ChildSessionEnvironmentService.IsCurrentProcessInChildSession())
            {
                return 0;
            }

            var state = new StateStoreService(new AppPaths()).Load();
            if (!state.AutoStartWithWindows ||
                QueueAutoRunScheduler.ShouldSkipAutoStart(
                    state.LastCompletedQueueLogicalDate,
                    state.LastExitedAfterQueueLogicalDate,
                    DateTimeOffset.Now,
                    state.DailyResetHour))
            {
                return 0;
            }
        }

        // Started by the wake task before a scheduled run: never run inside a Windows Child Session.
        if (isWake && ChildSessionEnvironmentService.IsCurrentProcessInChildSession())
        {
            return 0;
        }

        // Validate the requested time window independently from Windows logon auto-start.
        if (isWake)
        {
            var state = new StateStoreService(new AppPaths()).Load();
            if (QueueAutoRunScheduler.ShouldSkipWake(state, DateTimeOffset.Now))
            {
                return 0;
            }
        }

        // Started by the in-app updater: wait for the previous instance to exit before taking over.
        var acquireTimeout = TimeSpan.Zero;
        if (args.Length >= 2 &&
            string.Equals(args[0], AppRestart.WaitPidArgument, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(args[1], out var previousPid))
        {
            AppRestart.WaitForExit(previousPid, TimeSpan.FromSeconds(60));
            args = args[2..];
            acquireTimeout = TimeSpan.FromSeconds(5);
        }

        if (!QueueRunOptions.TryParse(args, out var request))
            return 2;

        // Enforce a single running instance per user across sessions (including sleep/wake & manual launches).
        using var singleInstance = SingleInstanceGuard.TryAcquire(acquireTimeout);
        if (singleInstance is null)
        {
            if (!isAutoStart && !isWake)
            {
                var notified = SingleInstanceGuard.NotifyExistingInstance(SingleInstanceGuard.ActivationCommand(request));
                if (request is not null && !notified) return 1;
            }
            return 0;
        }

        AppUpdateService.CleanupAfterUpdate(AppContext.BaseDirectory);
        StartupPreload.Start();

        App.SingleInstance = singleInstance;
        App.StartupQueue = request;
        StartupTrace.Mark("avalonia-start");
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            App.SingleInstance = null;
            App.StartupQueue = null;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .With(CreateFontOptions())
            .LogToTrace()
            .AfterPlatformServicesSetup(_ => StartupPreload.OnPlatformReady());

    private static FontManagerOptions CreateFontOptions()
    {
        // Some installed fonts claim Han characters but draw the same placeholder for every glyph.
        // Prefer known Chinese families before platform fallback, leaving Latin text and icons alone.
        var chinese = UnicodeRange.Parse("3000-303F,3400-4DBF,4E00-9FFF,F900-FAFF,FF01-FF60,20000-323AF");
        string[] families =
        [
            "Microsoft YaHei UI", "Microsoft JhengHei UI", "Microsoft YaHei", "Microsoft JhengHei",
            "Noto Sans SC", "Noto Sans TC", "Noto Sans CJK SC", "Noto Sans CJK TC", "SimSun"
        ];
        return new FontManagerOptions
        {
            FontFallbacks = families.Select(name => new FontFallback
            {
                FontFamily = new FontFamily(name),
                UnicodeRange = chinese
            }).ToArray()
        };
    }

    private static ChildSessionProcessLauncher.SessionLaunchResult RunLaunchChildAgent(uint sessionId, string pipeName)
    {
        var paths = new AppPaths();
        ChildSessionProcessLauncher.SessionLaunchResult result =
            new(false, 0, "尚未尝试启动。", Elevated: false);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(12);
        while (DateTimeOffset.UtcNow < deadline)
        {
            result = ChildSessionProcessLauncher.LaunchInSession(
                sessionId,
                paths.AgentExecutablePath,
                $"--pipe \"{pipeName}\"");
            if (result.Success)
                break;
            System.Threading.Thread.Sleep(400);
        }
        try
        {
            paths.EnsureDirectoriesExist();
            using var logs = new LogHubService(paths);
            if (result.Success)
                logs.LogInfo("child-session", $"[SYSTEM启动器] {result.Message}", "子会话");
            else
                logs.LogError("child-session", $"[SYSTEM启动器] 启动失败: {result.Message}", "子会话");
        }
        catch { }
        return result;
    }
}

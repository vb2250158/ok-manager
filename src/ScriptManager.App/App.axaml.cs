using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using ScriptManager.App.Services;
using ScriptManager.App.ViewModels;
using ScriptManager.App.Views;
using ScriptManager.Core.Localization;
using ScriptManager.Core.Models;
using ScriptManager.Core.Services;
using ScriptManager.Win32;

namespace ScriptManager.App;

public partial class App : Application
{
    internal static SingleInstanceGuard? SingleInstance { get; set; }
    internal static QueueRunOptions? StartupQueue { get; set; }

    private TrayIcon? _trayIcon;
    private NativeMenuItem? _showMenuItem;
    private NativeMenuItem? _startQueueMenuItem;
    private NativeMenuItem? _stopQueueMenuItem;
    private NativeMenuItem? _exitMenuItem;
    private bool _isExiting;
    private bool _isHandlingClose;

    public override void Initialize()
    {
        StartupTrace.Mark("app-init");
        AvaloniaXamlLoader.Load(this);
        StartupTrace.Mark("app-xaml");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MainViewModel mainVm;
            try
            {
                mainVm = new MainViewModel(explicitQueue: StartupQueue is not null);
            }
            catch (StateReadException) when (desktop.Args is not { Length: > 0 } && !StartupTrace.ExitWhenComplete
                                              && Environment.UserInteractive && Console.Error == TextWriter.Null)
            {
                // A double-click has no console. Let the user restart even while this alert is open.
                SingleInstance?.Dispose();
                Loc.SetLanguage(AppLanguageHelper.SystemPreference);
                var alert = new ConfirmWindow(Loc.AppName, Loc.Get("Main_StateReadFailed"), Loc.Get("Common_Ok"), showCancel: false)
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ShowInTaskbar = true
                };
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                alert.Closed += (_, _) => desktop.Shutdown(1);
                desktop.MainWindow = alert;
                base.OnFrameworkInitializationCompleted();
                return;
            }
            StartupTrace.Mark("viewmodel");
            var mainWindow = new MainWindow
            {
                DataContext = mainVm,
            };
            StartupTrace.Mark("window-created");

            // Usually loaded by now (see StartupPreload): the window then opens with its project list.
            mainVm.ApplyManifestsIfLoaded();
            StartupTrace.Mark("projects-preapplied");

            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            SetupTrayIcon(desktop, mainWindow, mainVm);

            mainVm.RequestExitHandler = () => Dispatcher.UIThread.Post(() =>
            {
                if (_isExiting) return;
                _isExiting = true;
                desktop.Shutdown();
            });

            mainWindow.Closing += async (_, e) =>
            {
                if (!_isExiting && e.CloseReason == WindowCloseReason.WindowClosing)
                {
                    e.Cancel = true;
                    await HandleWindowCloseAsync(desktop, mainWindow, mainVm);
                }
            };

            desktop.ShutdownRequested += (_, _) =>
            {
                _isExiting = true;
                mainVm.SetManagerWindow(0);
                SingleInstance?.StopListening();
                Loc.LanguageChanged -= OnLanguageChanged;
                DisposeTrayIcon();
                try
                {
                    Task.WhenAny(mainVm.ShutdownAsync(), Task.Delay(TimeSpan.FromSeconds(8)))
                        .GetAwaiter()
                        .GetResult();
                }
                catch
                {
                    // Ensure clean process exit.
                }
                finally
                {
                    mainVm.Dispose();
                }
            };

            desktop.MainWindow = mainWindow;

            SingleInstance?.StartListening(command =>
            {
                Dispatcher.UIThread.Post(async () =>
                {
                    if (_isExiting) return;
                    // A second dispatch (including one rejected as busy) must not obscure a running game.
                    if (string.Equals(command, SingleInstanceGuard.ActivateCommand, StringComparison.OrdinalIgnoreCase))
                        BringMainWindowToFront(mainWindow);
                    else if (SingleInstanceGuard.ReadQueueRequest(command) is { } request)
                    {
                        await mainVm.RunQueueFromCommandAsync(request);
                    }
                });
            });

            var initialized = false;
            mainWindow.Opened += async (_, _) =>
            {
                mainVm.SetManagerWindow(mainWindow.TryGetPlatformHandle()?.Handle ?? 0);
                if (initialized) return;
                initialized = true;
                StartupTrace.Mark("window-opened");
                mainWindow.RequestAnimationFrame(_ => StartupTrace.Mark("first-frame"));
                var initTask = mainVm.InitializeAsync();
                if (!mainVm.IsProjectListLoaded)
                {
                    await initTask;
                    StartupTrace.Mark("projects-applied");
                }
                // The UI is fully displayed once the next frame, which includes the project list, is rendered.
                mainWindow.RequestAnimationFrame(_ =>
                    Dispatcher.UIThread.Post(() => CompleteStartupTrace(desktop, mainVm), DispatcherPriority.Background));
                await initTask;
                if (StartupQueue is { } request)
                {
                    await mainVm.RunQueueFromCommandAsync(request);
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Runs once the project list has been laid out and rendered: the UI is fully displayed.</summary>
    private static void CompleteStartupTrace(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel mainVm)
    {
        var summary = StartupTrace.Complete("ui-ready");
        if (summary is null) return;
        mainVm.LogStartupTiming(summary);
        if (StartupTrace.ExitWhenComplete)
            desktop.Shutdown();
    }

    private void SetupTrayIcon(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow mainWindow,
        MainViewModel mainVm)
    {
        void ShowMainWindow() => BringMainWindowToFront(mainWindow);

        _showMenuItem = new NativeMenuItem(Loc.Get("Tray_ShowWindow"));
        _showMenuItem.Click += (_, _) => ShowMainWindow();

        _startQueueMenuItem = new NativeMenuItem(Loc.Get("Tray_StartQueue"))
        {
            IsEnabled = mainVm.QueueVm.CanStartQueue
        };
        _startQueueMenuItem.Click += async (_, _) =>
        {
            if (mainVm.QueueVm.CanStartQueue)
            {
                await mainVm.QueueVm.StartQueueCommand.ExecuteAsync(null);
            }
        };

        _stopQueueMenuItem = new NativeMenuItem(Loc.Get("Tray_StopQueue"))
        {
            IsEnabled = mainVm.QueueVm.IsQueueRunning
        };
        _stopQueueMenuItem.Click += async (_, _) =>
        {
            if (mainVm.QueueVm.IsQueueRunning)
            {
                await mainVm.QueueVm.StopQueueCommand.ExecuteAsync(null);
            }
        };

        _exitMenuItem = new NativeMenuItem(Loc.Get("Tray_Exit"));
        _exitMenuItem.Click += async (_, _) =>
        {
            await RequestExitAsync(desktop, mainWindow, mainVm);
        };

        var menu = new NativeMenu();
        menu.Add(_showMenuItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(_startQueueMenuItem);
        menu.Add(_stopQueueMenuItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(_exitMenuItem);

        WindowIcon? trayWindowIcon = null;
        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://ScriptManager.App/Assets/ok-manager.ico"));
            trayWindowIcon = new WindowIcon(iconStream);
        }
        catch
        {
            // Fallback to no explicit icon if asset cannot be loaded.
        }

        _trayIcon = new TrayIcon
        {
            Icon = trayWindowIcon,
            ToolTipText = Loc.AppName,
            Menu = menu,
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => ShowMainWindow();

        TrayIcon.SetIcons(this, new TrayIcons { _trayIcon });

        mainVm.QueueVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(QueueViewModel.CanStartQueue) or nameof(QueueViewModel.IsQueueRunning))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_startQueueMenuItem is not null)
                        _startQueueMenuItem.IsEnabled = mainVm.QueueVm.CanStartQueue;
                    if (_stopQueueMenuItem is not null)
                        _stopQueueMenuItem.IsEnabled = mainVm.QueueVm.IsQueueRunning;
                });
            }
        };

        Loc.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(AppLanguage _)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_trayIcon is not null)
                _trayIcon.ToolTipText = Loc.AppName;
            if (_showMenuItem is not null)
                _showMenuItem.Header = Loc.Get("Tray_ShowWindow");
            if (_startQueueMenuItem is not null)
                _startQueueMenuItem.Header = Loc.Get("Tray_StartQueue");
            if (_stopQueueMenuItem is not null)
                _stopQueueMenuItem.Header = Loc.Get("Tray_StopQueue");
            if (_exitMenuItem is not null)
                _exitMenuItem.Header = Loc.Get("Tray_Exit");
        });
    }

    private async Task HandleWindowCloseAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow mainWindow,
        MainViewModel mainVm)
    {
        if (_isHandlingClose || _isExiting) return;
        _isHandlingClose = true;
        try
        {
            var savedAction = mainVm.AppState.CloseWindowAction;
            if (savedAction == CloseWindowAction.MinimizeToTray)
            {
                mainWindow.Hide();
                return;
            }

            if (savedAction == CloseWindowAction.Exit)
            {
                await ConfirmAndExitAsync(desktop, mainWindow, mainVm);
                return;
            }

            var selection = await ConfirmWindow.ShowClosePromptAsync(
                mainWindow,
                Loc.Get("Close_DialogTitle"),
                Loc.Get("Close_DialogMessage"),
                Loc.Get("Close_MinimizeToTray"),
                Loc.Get("Close_ExitApp"),
                Loc.Get("Close_DontAskAgain"));

            if (selection.Result == ClosePromptResult.MinimizeToTray)
            {
                if (selection.DontAskAgain)
                {
                    mainVm.AppState.CloseWindowAction = CloseWindowAction.MinimizeToTray;
                    await mainVm.StateStore.SaveAsync(mainVm.AppState);
                }
                mainWindow.Hide();
                return;
            }

            if (selection.Result != ClosePromptResult.Exit)
                return;

            if (selection.DontAskAgain)
            {
                mainVm.AppState.CloseWindowAction = CloseWindowAction.Exit;
                await mainVm.StateStore.SaveAsync(mainVm.AppState);
            }

            await ConfirmAndExitAsync(desktop, mainWindow, mainVm);
        }
        finally
        {
            _isHandlingClose = false;
        }
    }

    private async Task RequestExitAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow mainWindow,
        MainViewModel mainVm)
    {
        if (_isHandlingClose || _isExiting) return;
        _isHandlingClose = true;
        try
        {
            await ConfirmAndExitAsync(desktop, mainWindow, mainVm);
        }
        finally
        {
            _isHandlingClose = false;
        }
    }

    private async Task ConfirmAndExitAsync(
        IClassicDesktopStyleApplicationLifetime desktop,
        MainWindow mainWindow,
        MainViewModel mainVm)
    {
        if (mainVm.HasRunningTasks)
        {
            if (!mainWindow.IsVisible)
                mainWindow.Show();
            if (mainWindow.WindowState == WindowState.Minimized)
                mainWindow.WindowState = WindowState.Normal;
            mainWindow.Activate();

            var confirm = new ConfirmWindow(
                Loc.Get("Close_RunningTasksTitle"),
                Loc.Get("Close_RunningTasksMessage"),
                Loc.Get("Close_StopAndExit"));
            var confirmed = await confirm.ShowDialog<bool>(mainWindow);
            if (!confirmed)
                return;
        }

        await mainVm.MarkUserExitAsync();
        _isExiting = true;
        desktop.Shutdown();
    }

    private static void BringMainWindowToFront(MainWindow mainWindow)
    {
        if (!mainWindow.IsVisible)
            mainWindow.Show();
        if (mainWindow.WindowState == WindowState.Minimized)
            mainWindow.WindowState = WindowState.Normal;
        if (!mainWindow.Topmost)
        {
            mainWindow.Topmost = true;
            mainWindow.Topmost = false;
        }
        mainWindow.Activate();
    }

    private void DisposeTrayIcon()
    {
        if (_trayIcon is null) return;
        try
        {
            _trayIcon.IsVisible = false;
            _trayIcon.Dispose();
        }
        catch
        {
            // Ignore disposal errors during shutdown.
        }
        _trayIcon = null;
    }
}

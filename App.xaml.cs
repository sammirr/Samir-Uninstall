using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using UpRoot.Services;
using UpRoot.Views;

namespace UpRoot;

public partial class App : Application
{
    private MonitorApp? _monitor;
    private static bool _monitorMode;

    protected override void OnStartup(StartupEventArgs e)
    {
        // UI-thread errors: log + show, keep running
        DispatcherUnhandledException += (_, args) =>
        {
            ReportCrash(args.Exception);
            args.Handled = true;
        };

        // Fatal errors on other threads: at least write a crash log
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) ReportCrash(ex);
        };

        try { UpdateService.CleanupOldVersion(); } catch { }

        // Moving up from the old name "Samir Uninstaller": settings, backups, traces (before settings are read)
        try { LegacyMigration.MigrateData(); } catch { }

        // Soft click on every button (except ones marked with Tag="nosound")
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is FrameworkElement fe && Equals(fe.Tag, "nosound")) return;
                SoundService.Play(SoundKind.Click);
            }));

        base.OnStartup(e);

        // Colour theme first: every window (also the splash and the monitor's tray menu) reads it
        try { ThemeService.ApplyFromSettings(animate: false); } catch (Exception ex) { Logger.Error("Theme: " + ex.Message); }
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) => { if (s is Window w) ThemeService.ApplyIcon(w); }));

        // Background monitor mode: tray icon + automatic install tracking, no window
        if (e.Args.Any(a => a.Equals(MonitorManager.Argument, StringComparison.OrdinalIgnoreCase)))
        {
            _monitorMode = true;
            Task.Run(LegacyMigration.RetireOldMonitor);
            try { RootGuard.RecoverSuspended(); } catch { }
            if (!AppSettings.Load().AutoTrack && !RootGuard.HasEntries && !RootGuard.HasSuspended)
            {
                Shutdown();   // turned off in Settings
                return;
            }
            _monitor = new MonitorApp();
            if (!_monitor.Start(this))
            {
                _monitor = null;
                Shutdown();   // another monitor already runs
            }
            return;
        }

        // Right-click "Unlock (who is using it?)": just that window, no main window
        var unlockPath = SingleInstance.ArgValue(e.Args, ExplorerMenuService.UnlockArg);
        if (unlockPath != null)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var lw = new LockWindow(unlockPath);
            lw.Closed += (_, _) => Shutdown();
            lw.Show();
            lw.Activate();
            return;
        }

        // One main window per session: a second start hands its request to the running UpRoot
        var uninstallPath = SingleInstance.ArgValue(e.Args, ExplorerMenuService.UninstallArg);
        bool isMain = SingleInstance.TryBecomeMain();
        if (!isMain)
        {
            bool handed = uninstallPath != null
                ? SingleInstance.Send(SingleInstance.UninstallPath, uninstallPath)
                : SingleInstance.Send(SingleInstance.Activate);
            if (handed)
            {
                Shutdown();
                return;
            }
            // The running UpRoot doesn't answer (hung or closing): open our own window after all
        }

        // Keep the background monitor and the Explorer menu in line with the settings
        Task.Run(() =>
        {
            LegacyMigration.RetireOldMonitor();
            try { RootGuard.RecoverSuspended(); } catch { }   // left behind by an UpRoot that was closed mid-uninstall
            MonitorManager.Sync();
            ExplorerMenuService.Sync();
        });

        // Splash → main window (no splash when animations are turned off or when started from the right-click menu)
        var main = new MainWindow { PendingUninstallPath = uninstallPath };
        // Only the main UpRoot of the session receives requests (a fallback window would fight it for the pipe)
        if (isMain) SingleInstance.Listen((cmd, arg) => main.Dispatcher.BeginInvoke(() => main.HandleRequest(cmd, arg)));
        if (!ThemeService.AnimationsEnabled || uninstallPath != null)
        {
            MainWindow = main;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            main.Show();
            main.Activate();
            return;
        }
        var splash = new SplashWindow();
        splash.Finished += () =>
        {
            MainWindow = main;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            main.Show();
            main.Activate();
            splash.Close();
        };
        splash.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _monitor?.Dispose();
        base.OnExit(e);
    }

    /// <summary>
    /// Shows and logs an error. Must never throw itself — it does not depend on
    /// localization or any other part of the app that might be the cause of the crash.
    /// </summary>
    private static void ReportCrash(Exception ex)
    {
        string logPath = "";
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UpRoot");
            Directory.CreateDirectory(dir);
            logPath = Path.Combine(dir, "crash.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }

        // The background monitor never shows dialogs or quits because of an error — it only logs
        if (_monitorMode) return;

        string title;
        try { title = Loc.T("UnexpectedError"); } catch { title = "Unexpected error"; }

        try
        {
            var root = ex;
            while (root.InnerException != null) root = root.InnerException;
            MessageBox.Show($"{root.Message}\n\n{logPath}", title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch { }

        // If the crash happened before any window was shown, don't leave an invisible process behind
        try
        {
            if (Current != null && Current.Windows.Count == 0) Current.Shutdown();
        }
        catch { }
    }
}

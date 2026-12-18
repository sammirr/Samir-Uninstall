using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using SamirUninstaller.Services;
using SamirUninstaller.Views;

namespace SamirUninstaller;

public partial class App : Application
{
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

        // Soft click on every button (except ones marked with Tag="nosound")
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is FrameworkElement fe && Equals(fe.Tag, "nosound")) return;
                SoundService.Play(SoundKind.Click);
            }));

        base.OnStartup(e);

        // Splash → main window
        var main = new MainWindow();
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

    /// <summary>
    /// Shows and logs an error. Must never throw itself — it does not depend on
    /// localization or any other part of the app that might be the cause of the crash.
    /// </summary>
    private static void ReportCrash(Exception ex)
    {
        string logPath = "";
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SamirUninstaller");
            Directory.CreateDirectory(dir);
            logPath = Path.Combine(dir, "crash.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch { }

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

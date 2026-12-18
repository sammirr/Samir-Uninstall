using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace UpRoot.Services;

/// <summary>
/// "--monitor" mode: no window, a tray icon and the <see cref="InstallMonitor"/>
/// (automatic install tracking and/or the "cut the root" guard).
/// One instance per session (named mutex); stops when the stop event is set (setting turned off).
/// </summary>
public sealed class MonitorApp : IDisposable
{
    private Mutex? _single;
    private EventWaitHandle? _stop;
    private RegisteredWaitHandle? _stopWait;
    private TrayIcon? _tray;
    private InstallMonitor? _monitor;
    private MenuItem? _pauseItem;

    /// <summary>Returns false if another monitor already runs (this process should exit).</summary>
    public bool Start(Application app)
    {
        _single = new Mutex(true, MonitorManager.RunningMutex, out bool created);
        if (!created)
        {
            _single.Dispose();
            _single = null;
            return false;
        }

        _stop = new EventWaitHandle(false, EventResetMode.ManualReset, MonitorManager.StopEvent);
        _stop.Reset();   // a stop request meant for an earlier monitor must not stop this one
        _stopWait = ThreadPool.RegisterWaitForSingleObject(_stop, (_, _) =>
            app.Dispatcher.BeginInvoke(() => app.Shutdown()), null, Timeout.Infinite, executeOnlyOnce: true);

        _tray = new TrayIcon(Loc.T(AppSettings.Load().AutoTrack ? "MonTip" : "MonTipGuard"));
        _tray.Menu = BuildMenu(app);
        _tray.DoubleClick += OpenMainApp;

        _monitor = new InstallMonitor();
        _monitor.Notify += (title, text) => app.Dispatcher.BeginInvoke(() => _tray?.ShowBalloon(title, text));
        // Tracking turned off and the "cut the root" list emptied → nothing left to do
        _monitor.NothingToDo += () => app.Dispatcher.BeginInvoke(() => app.Shutdown());
        _monitor.Start();
        return true;
    }

    private ContextMenu BuildMenu(Application app)
    {
        var menu = new ContextMenu();

        var open = new MenuItem { Header = Loc.T("MonOpen"), Tag = "\uE8A7" };
        open.Click += (_, _) => OpenMainApp();

        _pauseItem = new MenuItem { Header = Loc.T("MonPause"), Tag = "\uE769" };
        _pauseItem.Click += (_, _) =>
        {
            if (_monitor == null) return;
            _monitor.Paused = !_monitor.Paused;
            _pauseItem.Header = Loc.T(_monitor.Paused ? "MonResume" : "MonPause");
            _pauseItem.Tag = _monitor.Paused ? "\uE768" : "\uE769";
            _tray?.SetTip(Loc.T(_monitor.Paused ? "MonTipPaused" : "MonTip"));
        };

        var exit = new MenuItem { Header = Loc.T("MonExit"), Tag = "\uE711" };
        exit.Click += (_, _) => app.Shutdown();

        menu.Items.Add(open);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        return menu;
    }

    private static void OpenMainApp()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe)) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch (Exception ex) { Logger.Error("Open main app: " + ex.Message); }
    }

    public void Dispose()
    {
        _monitor?.Dispose();
        _tray?.Dispose();
        _stopWait?.Unregister(null);
        _stop?.Dispose();
        if (_single != null)
        {
            try { _single.ReleaseMutex(); } catch { }
            _single.Dispose();
        }
        Logger.Info("Install monitor stopped");
    }
}

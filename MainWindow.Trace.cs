using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>
/// Traced install page:
///   1) snapshot before → 2) the installer runs → user clicks "Finish tracking" → 3) snapshot after → diff saved.
/// </summary>
public partial class MainWindow
{
    private TraceService.Snapshot? _traceBefore;
    private string? _traceInstaller;
    private bool _tracing;
    private int _traceSession;   // invalidates a cancelled session's late callbacks
    private Mutex? _manualTraceMutex;   // tells the background monitor not to track this installation twice

    private void TraceRefresh_Click(object sender, RoutedEventArgs e)
    {
        LoadTraces();
        RefreshAutoTrackStatus();
    }

    private void LoadTraces()
    {
        if (TracesGrid == null) return;
        List<TraceRecord> list;
        try { list = TraceService.LoadAll(); } catch { list = new(); }
        TracesGrid.ItemsSource = list;
        TraceCountText.Text = Loc.F("TrCount", list.Count);
        TraceEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateTraceButtons();
    }

    private List<TraceRecord> TraceRows => TracesGrid.ItemsSource as List<TraceRecord> ?? new();

    private void UpdateTraceButtons()
    {
        if (TraceDeleteButton == null) return;
        int n = TraceRows.Count(r => r.IsChecked);
        TraceDeleteButton.Content = n > 0 ? Loc.F("TrDeleteN", n) : Loc.T("TrDelete");
        TraceDeleteButton.IsEnabled = n > 0 || TracesGrid.SelectedItem != null;
        CheckAllTraces.IsChecked = Checkable.AllState(TraceRows) == true;
    }

    private void TracesGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateTraceButtons();
    private void TraceCheck_Click(object sender, RoutedEventArgs e) => UpdateTraceButtons();

    private void CheckAllTraces_Click(object sender, RoutedEventArgs e)
    {
        bool on = CheckAllTraces.IsChecked == true;
        foreach (var r in TraceRows) r.IsChecked = on;
        UpdateTraceButtons();
    }

    private async void TraceInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_tracing)
        {
            MessageBox.Show(this, Loc.T("TrBusy"), Loc.T("NavTrace"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new OpenFileDialog { Filter = Loc.T("TrFilter"), CheckFileExists = true };
        if (dlg.ShowDialog(this) != true) return;

        int session = ++_traceSession;
        _tracing = true;
        try { _manualTraceMutex = new Mutex(true, InstallMonitor.ManualTraceMutex, out _); } catch { _manualTraceMutex = null; }
        _traceInstaller = dlg.FileName;
        SetTraceUi(running: true, finishVisible: false);
        TraceStatusText.Text = Loc.T("TrStep1");

        try
        {
            var progress = new Progress<string>(t => { if (session == _traceSession) TraceStatusText.Text = Loc.T("TrStep1") + "\n" + t; });
            var before = await Task.Run(() => TraceService.Take(progress));
            if (session != _traceSession) return;   // cancelled meanwhile
            _traceBefore = before;

            var proc = TraceService.StartInstaller(_traceInstaller);
            TraceStatusText.Text = Loc.T("TrStep2");
            SetTraceUi(running: true, finishVisible: true);

            // When the installer closes, remind the user (some installers start a second process and exit)
            _ = Task.Run(() =>
            {
                try { proc.WaitForExit(); } catch { }
                Dispatcher.Invoke(() =>
                {
                    if (session == _traceSession && _tracing && _traceBefore != null)
                        TraceStatusText.Text = Loc.T("TrInstallerClosed");
                });
            });
        }
        catch (Exception ex)
        {
            if (session != _traceSession) return;
            ResetTrace();
            TraceStatusText.Text = Loc.F("ErrorPrefix", ex.Message);
        }
    }

    private async void TraceFinish_Click(object sender, RoutedEventArgs e)
    {
        if (!_tracing || _traceBefore == null || _traceInstaller == null) return;
        int session = _traceSession;

        SetTraceUi(running: true, finishVisible: false);
        TraceStatusText.Text = Loc.T("TrStep3");
        try
        {
            var before = _traceBefore;
            var installer = _traceInstaller;
            var progress = new Progress<string>(t => { if (session == _traceSession) TraceStatusText.Text = Loc.T("TrStep3") + "\n" + t; });
            var rec = await Task.Run(() =>
            {
                var after = TraceService.Take(progress);
                var r = TraceService.Diff(before, after, installer);
                TraceService.Save(r);
                return r;
            });
            if (session != _traceSession) return;

            ResetTrace();
            SoundService.Play(SoundKind.Done);
            TraceStatusText.Text = Loc.F("TrDone", rec.Name, rec.FileCount, rec.RegistryCount);
            LoadTraces();
            await ReloadKeepStatusAsync();
        }
        catch (Exception ex)
        {
            ResetTrace();
            TraceStatusText.Text = Loc.F("ErrorPrefix", ex.Message);
        }
    }

    private void TraceCancel_Click(object sender, RoutedEventArgs e)
    {
        _traceSession++;
        ResetTrace();
        TraceStatusText.Text = Loc.T("TrCancelled");
    }

    private void ResetTrace()
    {
        if (_manualTraceMutex != null)
        {
            try { _manualTraceMutex.ReleaseMutex(); } catch { }
            _manualTraceMutex.Dispose();
            _manualTraceMutex = null;
        }
        _tracing = false;
        _traceBefore = null;
        _traceInstaller = null;
        SetTraceUi(running: false, finishVisible: false);
    }

    private void SetTraceUi(bool running, bool finishVisible)
    {
        TraceInstallButton.IsEnabled = !running;
        TraceFinishButton.Visibility = finishVisible ? Visibility.Visible : Visibility.Collapsed;
        TraceCancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        TraceProgress.Visibility = running && !finishVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TraceDelete_Click(object sender, RoutedEventArgs e)
    {
        var targets = Checkable.Targets(TraceRows, TracesGrid.SelectedItem as TraceRecord);
        if (targets.Count == 0) return;
        var text = targets.Count == 1
            ? Loc.F("TrDeleteConfirm", targets[0].Name)
            : Loc.F("TrDeleteConfirmN", targets.Count, Bullets(targets.Select(r => r.Name)));
        if (MessageBox.Show(this, text, Loc.T("ConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var errors = new List<string>();
        foreach (var rec in targets)
        {
            try { TraceService.Delete(rec); }
            catch (Exception ex) { errors.Add($"{rec.Name}: {ex.Message}"); }
        }
        if (errors.Count > 0)
            MessageBox.Show(this, Loc.F("BulkErrors", string.Join("\n", errors)), Loc.T("WarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        LoadTraces();
    }
}

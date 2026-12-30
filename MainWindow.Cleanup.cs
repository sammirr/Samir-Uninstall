using System.Windows;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>Cleanup page: old drivers in the driver store + Windows Update caches.</summary>
public partial class MainWindow
{
    private List<DriverPackage> _drivers = new();
    private bool _drBusy;
    private bool _wuBusy;

    private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024.0 / 1024 / 1024:0.00} GB"
        : $"{bytes / 1024.0 / 1024:0.0} MB";

    private void UpdateDriverButtons()
    {
        if (DrDeleteButton == null) return;
        var sel = _drivers.Where(d => d.IsChecked && d.CanDelete).ToList();
        DrDeleteButton.Content = Loc.F("DrDelete", sel.Count, FormatSize(sel.Sum(d => d.Size)));
        DrDeleteButton.IsEnabled = !_drBusy && sel.Count > 0;
        DrScanButton.IsEnabled = !_drBusy;
        if (CheckAllDrivers != null)
        {
            var deletable = _drivers.Where(d => d.CanDelete).ToList();
            CheckAllDrivers.IsChecked = deletable.Count > 0 && deletable.All(d => d.IsChecked);
        }
    }

    private void DriverCheck_Click(object sender, RoutedEventArgs e) => UpdateDriverButtons();

    /// <summary>Ticks every driver that may be deleted (the one in use never).</summary>
    private void CheckAllDrivers_Click(object sender, RoutedEventArgs e)
    {
        bool on = CheckAllDrivers.IsChecked == true;
        foreach (var d in DriversGrid.Items.OfType<DriverPackage>()) d.IsChecked = on && d.CanDelete;
        UpdateDriverButtons();
    }

    private async void DrScan_Click(object sender, RoutedEventArgs e) => await ScanDriversAsync();

    private async Task ScanDriversAsync()
    {
        if (_drBusy) return;
        _drBusy = true;
        UpdateDriverButtons();
        DrStatusText.Text = Loc.T("DrScanning");
        try
        {
            _drivers = await Task.Run(DriverService.Scan);
            DriversGrid.ItemsSource = _drivers;
            var old = _drivers.Where(d => d.Status == DriverStatus.Old).ToList();
            var unused = _drivers.Where(d => d.Status == DriverStatus.Unused).ToList();
            DrStatusText.Text = Loc.F("DrSummary", _drivers.Count, old.Count, FormatSize(old.Sum(d => d.Size)),
                unused.Count, FormatSize(unused.Sum(d => d.Size)));
        }
        catch (Exception ex)
        {
            DrStatusText.Text = Loc.F("ErrorPrefix", ex.Message);
        }
        finally
        {
            _drBusy = false;
            UpdateDriverButtons();
        }
    }

    private async void DrDelete_Click(object sender, RoutedEventArgs e)
    {
        var sel = _drivers.Where(d => d.IsChecked && d.CanDelete).ToList();
        if (sel.Count == 0 || _drBusy) return;

        var list = string.Join("\n", sel.Take(15).Select(d => $"• {d.OriginalName} {d.VersionText} ({d.Provider})")) +
                   (sel.Count > 15 ? $"\n… +{sel.Count - 15}" : "");
        var unusedSel = sel.Where(d => d.Status == DriverStatus.Unused).ToList();
        var message = Loc.F("DrConfirm", sel.Count, FormatSize(sel.Sum(d => d.Size)), list);
        if (unusedSel.Count > 0)
            message += "\n\n" + Loc.F("DrConfirmUnused", unusedSel.Count,
                string.Join(", ", unusedSel.Select(d => d.ClassName).Where(c => c != "").Distinct().Take(5)));
        if (MessageBox.Show(this, message, Loc.T("ConfirmTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        _drBusy = true;
        UpdateDriverButtons();
        int ok = 0, failed = 0;
        long freed = 0;
        var errors = new List<string>();
        try
        {
            if (DrRestoreCheck.IsChecked == true)
            {
                DrStatusText.Text = Loc.T("CreatingRestorePoint");
                var rp = await Task.Run(() => LeftoverRemover.CreateRestorePoint("Old drivers"));
                if (!rp && MessageBox.Show(this, Loc.T("RestorePointFailed"), Loc.T("RestorePointTitle"),
                        MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    DrStatusText.Text = Loc.T("Cancelled");
                    return;
                }
            }

            foreach (var d in sel)
            {
                DrStatusText.Text = Loc.F("DrDeleting", d.OriginalName, d.VersionText);
                var error = await Task.Run(() => DriverService.Delete(d));
                if (error == null) { ok++; freed += d.Size; }
                else { failed++; errors.Add($"{d.PublishedName} ({d.OriginalName}): {error}"); }
            }
        }
        finally
        {
            _drBusy = false;
            UpdateDriverButtons();
        }
        if (ok + failed == 0) return;   // cancelled before anything was deleted

        SoundService.Play(SoundKind.Done);
        var summary = Loc.F("DrDone", ok, failed, FormatSize(freed));
        MessageBox.Show(this, summary + (errors.Count > 0 ? Loc.T("ErrorsList") + string.Join("\n", errors.Take(10)) : ""),
            Loc.T("ResultTitle"), MessageBoxButton.OK, failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        await ScanDriversAsync();
        DrStatusText.Text = summary + "  •  " + DrStatusText.Text;
    }

    // ── Windows Update ──

    private void SetWuBusy(bool busy)
    {
        _wuBusy = busy;
        WuAnalyzeButton.IsEnabled = !busy;
        WuCleanButton.IsEnabled = !busy;
        WuProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void WuAnalyze_Click(object sender, RoutedEventArgs e) => await AnalyzeUpdatesAsync();

    private async Task AnalyzeUpdatesAsync()
    {
        if (_wuBusy) return;
        SetWuBusy(true);
        WuStatusText.Text = Loc.T("WuAnalyzing");
        try
        {
            var (dl, dopt) = await Task.Run(() => (UpdateCleanupService.DownloadCacheSize(), UpdateCleanupService.DeliveryOptimizationSize()));
            WuDownloadSize.Text = FormatSize(dl);
            WuDoSize.Text = FormatSize(dopt);
            WuStatusText.Text = Loc.F("WuAnalyzed", FormatSize(dl + dopt));
        }
        catch (Exception ex) { WuStatusText.Text = Loc.F("ErrorPrefix", ex.Message); }
        finally { SetWuBusy(false); }
    }

    private async void WuClean_Click(object sender, RoutedEventArgs e)
    {
        if (_wuBusy) return;
        bool dl = WuDownloadCheck.IsChecked == true, dopt = WuDoCheck.IsChecked == true, dism = WuDismCheck.IsChecked == true;
        if (!dl && !dopt && !dism) return;

        if (MessageBox.Show(this, Loc.T("WuConfirm") + (dism ? Loc.T("WuConfirmDism") : ""), Loc.T("ConfirmTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        SetWuBusy(true);
        long freed = 0;
        var errors = new List<string>();
        try
        {
            if (dl)
            {
                WuStatusText.Text = Loc.T("WuCleaningDownload");
                freed += await Task.Run(UpdateCleanupService.CleanDownloadCache);
            }
            if (dopt)
            {
                WuStatusText.Text = Loc.T("WuCleaningDo");
                var r = await Task.Run(UpdateCleanupService.CleanDeliveryOptimization);
                if (r < 0) errors.Add(Loc.T("WuDo")); else freed += r;
            }
            if (dism)
            {
                WuStatusText.Text = Loc.T("WuCleaningDism");
                var err = await Task.Run(UpdateCleanupService.CleanComponentStore);
                if (err != null) errors.Add("DISM: " + err);
            }
        }
        catch (Exception ex) { errors.Add(ex.Message); }
        finally { SetWuBusy(false); }

        SoundService.Play(SoundKind.Done);
        var summary = Loc.F("WuDone", FormatSize(freed));
        WuStatusText.Text = summary;
        MessageBox.Show(this, summary + (errors.Count > 0 ? Loc.T("ErrorsList") + string.Join("\n", errors) : ""),
            Loc.T("ResultTitle"), MessageBoxButton.OK, errors.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        await AnalyzeUpdatesAsync();
        WuStatusText.Text = summary;
    }
}

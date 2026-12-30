using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using UpRoot.Models;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>Store apps page: list, search, remove (single or checked).</summary>
public partial class MainWindow
{
    private List<StoreApp> _storeAll = new();
    private List<StoreApp> _storeView = new();
    private bool _storeLoaded;
    private bool _storeBusy;

    private StoreApp? SelectedStoreApp => StoreGrid.SelectedItem as StoreApp;

    private async Task LoadStoreAsync()
    {
        if (_storeBusy) return;
        _storeBusy = true;
        UpdateStoreButtons();
        StoreStatusText.Text = Loc.T("StoreLoading");
        try
        {
            _storeAll = await Task.Run(AppxService.GetApps);
            _storeLoaded = true;
            ApplyStoreFilter();
            StoreStatusText.Text = Loc.F("StoreCount", _storeAll.Count);
        }
        catch (Exception ex)
        {
            StoreStatusText.Text = Loc.F("ErrorPrefix", ex.Message);
        }
        finally
        {
            _storeBusy = false;
            UpdateStoreButtons();
        }
    }

    private void ApplyStoreFilter()
    {
        var q = StoreSearchBox.Text.Trim();
        StoreSearchPlaceholder.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _storeView = q.Length == 0
            ? _storeAll
            : _storeAll.Where(a => a.DisplayName.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                                   a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                                   a.PublisherDisplayName.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        StoreGrid.ItemsSource = _storeView;
        UpdateStoreButtons();
    }

    private void UpdateStoreButtons()
    {
        if (StoreRemoveButton == null) return;
        int chk = _storeAll.Count(a => a.IsChecked);
        StoreRemoveButton.Content = chk > 0 ? Loc.F("StoreRemoveN", chk) : Loc.T("StoreRemove");
        StoreRemoveButton.IsEnabled = !_storeBusy && (chk > 0 || SelectedStoreApp != null);
        StoreRefreshButton.IsEnabled = !_storeBusy;
        if (CheckAllStore != null)
        {
            var view = StoreGrid.Items.OfType<StoreApp>().Where(a => !a.NonRemovable).ToList();
            CheckAllStore.IsChecked = view.Count > 0 && view.All(a => a.IsChecked);
        }
    }

    private void StoreSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyStoreFilter();
    private void StoreGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateStoreButtons();
    private void StoreCheck_Click(object sender, RoutedEventArgs e) => UpdateStoreButtons();

    /// <summary>Ticks every app in the current (searched) view; system apps that can't be removed stay unticked.</summary>
    private void CheckAllStore_Click(object sender, RoutedEventArgs e)
    {
        bool on = CheckAllStore.IsChecked == true;
        foreach (var a in StoreGrid.Items.OfType<StoreApp>()) a.IsChecked = on && !a.NonRemovable;
        UpdateStoreButtons();
    }
    private async void StoreRefresh_Click(object sender, RoutedEventArgs e) => await LoadStoreAsync();

    private void StoreRemove_Click(object sender, RoutedEventArgs e)
    {
        var targets = _storeAll.Where(a => a.IsChecked).ToList();
        if (targets.Count == 0 && SelectedStoreApp != null) targets.Add(SelectedStoreApp);
        _ = RemoveStoreAppsAsync(targets);
    }

    private async Task RemoveStoreAppsAsync(List<StoreApp> targets)
    {
        if (_storeBusy || targets.Count == 0) return;

        // System apps can't be removed
        var locked = targets.Where(a => a.NonRemovable).ToList();
        foreach (var a in locked)
            MessageBox.Show(this, Loc.F("StoreNonRemovable", a.DisplayName), Loc.T("WarnTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
        targets = targets.Except(locked).ToList();
        if (targets.Count == 0) return;

        // Smart warning for apps Windows depends on — "No" is the default
        foreach (var a in targets.Where(a => a.IsCritical).ToList())
            if (AskWarning(Loc.F("WarnStore", a.DisplayName)) != MessageBoxResult.Yes)
                targets.Remove(a);
        if (targets.Count == 0) return;

        var names = string.Join("\n", targets.Take(20).Select(a => "• " + a.DisplayName)) +
                    (targets.Count > 20 ? $"\n… +{targets.Count - 20}" : "");
        if (MessageBox.Show(this, Loc.F("StoreConfirm", targets.Count, names), Loc.T("ConfirmTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        bool allUsers = StoreAllUsersCheck.IsChecked == true;
        int ok = 0, failed = 0;
        var errors = new List<string>();
        var leftovers = new List<LeftoverItem>();

        _storeBusy = true;
        UpdateStoreButtons();
        Cursor = System.Windows.Input.Cursors.Wait;
        try
        {
            foreach (var app in targets)
            {
                StoreStatusText.Text = Loc.F("StoreRemoving", app.DisplayName);
                var (success, error) = await Task.Run(() => AppxService.Remove(app, allUsers));
                if (success) ok++;
                else
                {
                    failed++;
                    if (!string.IsNullOrWhiteSpace(error)) errors.Add($"{app.DisplayName}: {FirstLine(error)}");
                }

                // The app's data folder normally goes away with it — offer it if it stayed
                var data = AppxService.LeftoverDataFolder(app);
                if (success && data != null && SafetyGuard.IsPathSafeToDelete(data))
                    leftovers.Add(new LeftoverItem
                    {
                        Kind = LeftoverKind.Folder, Path = data, Confidence = Confidence.High,
                        Reason = Loc.T("R_InstallDir"), ProgramName = app.DisplayName, IsSelected = true
                    });
            }
        }
        finally
        {
            _storeBusy = false;
            Cursor = null;
        }

        SoundService.Play(SoundKind.Done);
        var summary = Loc.F("StoreDone", ok, failed);
        StoreStatusText.Text = summary;
        MessageBox.Show(this, summary + (errors.Count > 0 ? Loc.T("ErrorsList") + string.Join("\n", errors.Take(10)) : ""),
            Loc.T("ResultTitle"), MessageBoxButton.OK, failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);

        if (leftovers.Count > 0)
            LeftoversWindow.ShowResult(this, Loc.T("NavStore"), leftovers, true, new List<string>());

        await LoadStoreAsync();
    }

    private static string FirstLine(string s) => s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? s;

    // ── Right-click menu ──
    private void StoreCmRemove_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedStoreApp != null) _ = RemoveStoreAppsAsync(new List<StoreApp> { SelectedStoreApp });
    }

    private void StoreCmOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = SelectedStoreApp?.InstallLocation;
        if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void StoreCmGoogle_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedStoreApp != null) SearchGoogle(SelectedStoreApp.DisplayName);
    }

    private void StoreCmCopy_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedStoreApp == null) return;
        try { Clipboard.SetText(SelectedStoreApp.DisplayName); } catch { }
    }
}

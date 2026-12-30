using System.Diagnostics;
using System.Windows;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>Backups page: list, restore registry, open folder, delete.</summary>
public partial class MainWindow
{
    private BackupInfo? SelectedBackup => BackupsGrid.SelectedItem as BackupInfo;

    private void BackupRefresh_Click(object sender, RoutedEventArgs e) => LoadBackups();

    private void LoadBackups()
    {
        List<BackupInfo> list;
        try { list = BackupService.GetBackups(); }
        catch { list = new(); }

        BackupsGrid.ItemsSource = list;
        BackupCountText.Text = Loc.F("BkCount", list.Count);
        BackupEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (list.Count > 0 && BackupsGrid.SelectedIndex < 0) BackupsGrid.SelectedIndex = 0;
        UpdateBackupButtons();
    }

    private List<BackupInfo> BackupRows => BackupsGrid.ItemsSource as List<BackupInfo> ?? new();

    private void UpdateBackupButtons()
    {
        if (BackupDeleteButton == null) return;
        int n = BackupRows.Count(b => b.IsChecked);
        BackupDeleteButton.Content = n > 0 ? Loc.F("BkDeleteN", n) : Loc.T("BkDelete");
        BackupDeleteButton.IsEnabled = n > 0 || SelectedBackup != null;
        CheckAllBackups.IsChecked = Checkable.AllState(BackupRows) == true;
    }

    private void BackupsGrid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateBackupButtons();
    private void BackupCheck_Click(object sender, RoutedEventArgs e) => UpdateBackupButtons();

    private void CheckAllBackups_Click(object sender, RoutedEventArgs e)
    {
        bool on = CheckAllBackups.IsChecked == true;
        foreach (var b in BackupRows) b.IsChecked = on;
        UpdateBackupButtons();
    }

    private void BackupOpen_Click(object sender, RoutedEventArgs e)
    {
        var folder = SelectedBackup?.Folder ?? LeftoverRemover.BackupRoot;
        System.IO.Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private async void BackupRestore_Click(object sender, RoutedEventArgs e)
    {
        var b = SelectedBackup;
        if (b == null) return;

        if (b.RegistryFileCount == 0)
        {
            MessageBox.Show(this, Loc.T("BkNoReg"), Loc.T("NavBackups"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show(this, Loc.F("BkRestoreConfirm", b.RegistryFileCount, b.ProgramName), Loc.T("ConfirmTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsEnabled = false;
        var (ok, failed) = await Task.Run(() => BackupService.RestoreRegistry(b));
        IsEnabled = true;

        MessageBox.Show(this, Loc.F("BkRestored", ok, failed), Loc.T("ResultTitle"), MessageBoxButton.OK,
            failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    private void BackupDelete_Click(object sender, RoutedEventArgs e)
    {
        var targets = Checkable.Targets(BackupRows, SelectedBackup);
        if (targets.Count == 0) return;

        var text = targets.Count == 1
            ? Loc.F("BkDeleteConfirm", targets[0].ProgramName)
            : Loc.F("BkDeleteConfirmN", targets.Count, Bullets(targets.Select(b => $"{b.ProgramName}  ({b.DateText})")));
        if (MessageBox.Show(this, text, Loc.T("ConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var errors = new List<string>();
        foreach (var b in targets)
        {
            try { BackupService.Delete(b); }
            catch (Exception ex) { errors.Add($"{b.ProgramName}: {ex.Message}"); }
        }
        if (errors.Count > 0)
            MessageBox.Show(this, Loc.F("BulkErrors", string.Join("\n", errors)), Loc.T("WarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        LoadBackups();
    }

    /// <summary>"• a\n• b …" for a confirmation, at most 15 lines.</summary>
    internal static string Bullets(IEnumerable<string> names)
    {
        var l = names.ToList();
        return string.Join("\n", l.Take(15).Select(n => "• " + n)) + (l.Count > 15 ? $"\n… +{l.Count - 15}" : "");
    }
}

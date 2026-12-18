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
        var b = SelectedBackup;
        if (b == null) return;

        if (MessageBox.Show(this, Loc.F("BkDeleteConfirm", b.ProgramName), Loc.T("ConfirmTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try { BackupService.Delete(b); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Loc.T("WarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        LoadBackups();
    }
}

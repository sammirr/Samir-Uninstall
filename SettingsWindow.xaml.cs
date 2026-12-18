using System.Windows;
using SamirUninstaller.Services;

namespace SamirUninstaller.Views;

public partial class SettingsWindow : Window
{
    private UpdateInfo? _update;
    private bool _loading = true;

    /// <param name="knownUpdate">An update already found at startup (optional).</param>
    public SettingsWindow(UpdateInfo? knownUpdate = null)
    {
        InitializeComponent();

        CurrentVersionText.Text = Loc.F("UpdCurrent", UpdateService.CurrentVersionText);
        SourceText.Text = UpdateService.Repo is { } repo ? Loc.F("UpdSource", repo) : Loc.T("UpdNoRepo");
        CheckButton.IsEnabled = UpdateService.Repo != null;
        AutoCheckBox.IsChecked = AppSettings.Load().AutoCheckUpdates;
        _loading = false;

        if (knownUpdate != null) ShowUpdate(knownUpdate);
    }

    private void AutoCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var s = AppSettings.Load();
        s.AutoCheckUpdates = AutoCheckBox.IsChecked == true;
        AppSettings.Save(s);
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        InstallButton.Visibility = Visibility.Collapsed;
        NotesText.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = Loc.T("UpdChecking");

        try
        {
            var info = await UpdateService.CheckAsync();
            if (info == null)
                UpdateStatusText.Text = Loc.F("UpdLatest", UpdateService.CurrentVersionText);
            else
                ShowUpdate(info);
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = Loc.F("UpdError", ex.Message);
        }
        finally
        {
            CheckButton.IsEnabled = true;
        }
    }

    private void ShowUpdate(UpdateInfo info)
    {
        _update = info;
        UpdateStatusText.Text = Loc.F("UpdAvailable", info.VersionText);
        InstallButton.Visibility = Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(info.Notes))
        {
            NotesText.Text = Loc.T("UpdWhatsNew") + "\n" + info.Notes.Trim();
            NotesText.Visibility = Visibility.Visible;
        }
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_update == null) return;

        CheckButton.IsEnabled = false;
        InstallButton.IsEnabled = false;
        DownloadProgress.Value = 0;
        DownloadProgress.Visibility = Visibility.Visible;

        var progress = new Progress<int>(p =>
        {
            DownloadProgress.Value = p;
            UpdateStatusText.Text = Loc.F("UpdDownloading", p);
        });

        try
        {
            UpdateStatusText.Text = Loc.F("UpdDownloading", 0);
            var installTask = UpdateService.DownloadAndInstallAsync(_update, progress);
            await installTask;
            UpdateStatusText.Text = Loc.T("UpdRestarting");
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = Loc.F("UpdError", ex.Message);
            DownloadProgress.Visibility = Visibility.Collapsed;
            CheckButton.IsEnabled = true;
            InstallButton.IsEnabled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

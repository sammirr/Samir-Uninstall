using System.Windows;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>Settings page: language, sound effects, updates, about.</summary>
public partial class MainWindow
{
    private UpdateInfo? _update;
    private bool _updateResultShown;   // a check result is on screen (don't overwrite it with the version line)
    private bool _settingsLoading = true;

    private void InitSettingsPage()
    {
        _settingsLoading = true;
        var s = AppSettings.Load();

        SoundCheck.IsChecked = s.SoundEffects;
        AutoCheckBox.IsChecked = s.AutoCheckUpdates;
        AutoTrackCheck.IsChecked = s.AutoTrack;
        ExplorerMenuCheck.IsChecked = s.ExplorerMenu;
        CheckButton.IsEnabled = UpdateService.Repo != null;
        RefreshSettingsTexts();
        InitThemeSection();

        _settingsLoading = false;
    }

    private void RefreshSettingsTexts()
    {
        LangButton.Content = LanguageName(Loc.Instance.Language);
        UpdateRow.ToolTip = UpdateService.Repo is { } repo ? Loc.F("UpdSource", repo) : Loc.T("UpdNoRepo");
        AboutVersionText.Text = $"UpRoot {UpdateService.CurrentVersionText}  ·  {Loc.T("CreatedBySamir")}";
        if (_update != null) ShowUpdate(_update);
        else if (!_updateResultShown) UpdateStatusText.Text = Loc.F("UpdCurrentShort", UpdateService.CurrentVersionText);
    }

    // ── Language (drop-down: a menu under the button; more languages = one more entry here) ──
    private static readonly (string code, string name)[] Languages = { ("az", "Azərbaycan"), ("en", "English") };

    private static string LanguageName(string code) =>
        Languages.FirstOrDefault(l => l.code == code).name ?? code;

    private void LangButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu
        {
            PlacementTarget = LangButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            MinWidth = LangButton.ActualWidth
        };
        foreach (var (code, name) in Languages)
        {
            var item = new System.Windows.Controls.MenuItem
            {
                Header = name,
                Tag = code == Loc.Instance.Language ? "\uE73E" : ""   // ✓ in the icon column
            };
            item.Click += (_, _) =>
            {
                if (code != Loc.Instance.Language) Loc.Instance.SetLanguage(code);
                LangButton.Content = LanguageName(code);
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    // ── Explorer right-click menu ──
    private async void ExplorerMenu_Changed(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading) return;
        var s = AppSettings.Load();
        s.ExplorerMenu = ExplorerMenuCheck.IsChecked == true;
        AppSettings.Save(s);
        ExplorerMenuCheck.IsEnabled = false;
        try { await Task.Run(ExplorerMenuService.Sync); }
        finally { ExplorerMenuCheck.IsEnabled = true; }
    }

    private void LogFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = System.IO.Path.Combine(Logger.DataRoot, "Logs");
            System.IO.Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Logger.Error("Open log folder: " + ex.Message); }
    }

    // ── Sound ──
    private void Sound_Changed(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading) return;
        var s = AppSettings.Load();
        s.SoundEffects = SoundCheck.IsChecked == true;
        AppSettings.Save(s);
        SoundService.Enabled = s.SoundEffects;
    }

    // ── Automatic tracking ──
    private async void AutoTrack_Changed(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading) return;
        bool on = AutoTrackCheck.IsChecked == true;
        var s = AppSettings.Load();
        s.AutoTrack = on;
        AppSettings.Save(s);

        AutoTrackCheck.IsEnabled = false;
        AutoTrackSettingsStatus.Text = Loc.T("AtWorking");
        try
        {
            // The monitor also guards the "cut the root" list — it keeps running while that list is not empty
            await Task.Run(MonitorManager.Apply);
            await Task.Delay(1500);   // give the monitor a moment to start / stop
        }
        finally
        {
            AutoTrackCheck.IsEnabled = true;
            RefreshAutoTrackStatus();
        }
    }

    private void RefreshAutoTrackStatus()
    {
        if (AutoTrackSettingsStatus == null || AutoTrackStatusText == null) return;
        bool on = AppSettings.Load().AutoTrack;
        bool running = MonitorManager.IsRunning;
        var text = !on ? Loc.T("AtStatusOff") : running ? Loc.T("AtStatusOn") : Loc.T("AtStatusStarting");
        AutoTrackStatusText.Text = text;
        // Settings row: a short coloured status next to the name
        AutoTrackSettingsStatus.Text = !on ? "" : running ? Loc.T("AtShortOn") : Loc.T("AtShortStarting");
        AutoTrackSettingsStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, running ? "SuccessBrush" : "MutedBrush");
        AutoTrackStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, on && running ? "SuccessBrush" : "MutedBrush");
    }

    private void GoToSettings_Click(object sender, RoutedEventArgs e) => ShowPage(NavSettings);

    // ── Updates ──
    private void AutoCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading) return;
        var s = AppSettings.Load();
        s.AutoCheckUpdates = AutoCheckBox.IsChecked == true;
        AppSettings.Save(s);
    }

    /// <summary>Quietly checks GitHub for a newer version at startup.</summary>
    private async Task AutoCheckForUpdateAsync()
    {
        if (!AppSettings.Load().AutoCheckUpdates || UpdateService.Repo == null) return;

        UpdateInfo? info;
        try { info = await UpdateService.CheckAsync(); }
        catch { return; } // no internet etc. — stay silent

        if (info == null || _busy) return;

        ShowUpdate(info);
        StatusRaw(Loc.F("UpdAvailable", info.VersionText));
        var answer = MessageBox.Show(this,
            Loc.F("UpdPrompt", info.VersionText, UpdateService.CurrentVersionText),
            Loc.T("UpdPromptTitle"), MessageBoxButton.YesNo, MessageBoxImage.Information);

        if (answer == MessageBoxResult.Yes)
        {
            ShowPage(NavSettings);
            Install_Click(this, new RoutedEventArgs());
        }
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        InstallButton.Visibility = Visibility.Collapsed;
        NotesText.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = Loc.T("UpdChecking");
        _updateResultShown = true;

        try
        {
            var info = await UpdateService.CheckAsync();
            if (info == null)
            {
                _update = null;
                UpdateStatusText.Text = Loc.F("UpdLatest", UpdateService.CurrentVersionText);
            }
            else ShowUpdate(info);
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
            await UpdateService.DownloadAndInstallAsync(_update, progress);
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
}

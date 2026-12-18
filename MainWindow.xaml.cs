using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SamirUninstaller.Models;
using SamirUninstaller.Services;

namespace SamirUninstaller.Views;

public partial class MainWindow : Window
{
    private List<InstalledProgram> _all = new();
    private bool _busy;

    // The status line is kept as key + args so it can be re-translated on language change
    private string _statusKey = "Ready";
    private object?[] _statusArgs = Array.Empty<object?>();
    private string? _statusRaw;

    public MainWindow()
    {
        InitializeComponent();

        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = v == null ? "" : $"v{v.Major}.{v.Minor}";

        LanguageBox.ItemsSource = Loc.Languages.Select(l => new LangItem(l.Code, l.Name)).ToList();
        LanguageBox.SelectedItem = ((List<LangItem>)LanguageBox.ItemsSource)
            .First(l => l.Code == Loc.Instance.Language);

        Loc.Instance.LanguageChanged += OnLanguageChanged;
        Loaded += async (_, _) =>
        {
            await LoadProgramsAsync();
            await AutoCheckForUpdateAsync();
        };
        Status("Ready");
    }

    private record LangItem(string Code, string Name);

    private InstalledProgram? Selected => ProgramsGrid.SelectedItem as InstalledProgram;

    // ───────────── Language ─────────────

    private void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageBox.SelectedItem is LangItem item)
            Loc.Instance.SetLanguage(item.Code);
    }

    private void OnLanguageChanged()
    {
        ApplyFilter();               // re-translates the counter
        ProgramsGrid.Items.Refresh(); // re-translates the "Scope" column
        RenderStatus();
    }

    // ───────────── Settings / updates ─────────────

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings(null);

    private void OpenSettings(UpdateInfo? knownUpdate)
    {
        new SettingsWindow(knownUpdate) { Owner = this }.ShowDialog();
    }

    /// <summary>Quietly checks GitHub for a newer version at startup.</summary>
    private async Task AutoCheckForUpdateAsync()
    {
        if (!AppSettings.Load().AutoCheckUpdates || UpdateService.Repo == null) return;

        UpdateInfo? info;
        try { info = await UpdateService.CheckAsync(); }
        catch { return; } // no internet etc. — stay silent

        if (info == null || _busy) return;

        StatusRaw(Loc.F("UpdAvailable", info.VersionText));
        var answer = MessageBox.Show(this,
            Loc.F("UpdPrompt", info.VersionText, UpdateService.CurrentVersionText),
            Loc.T("UpdPromptTitle"), MessageBoxButton.YesNo, MessageBoxImage.Information);

        if (answer == MessageBoxResult.Yes) OpenSettings(info);
    }

    // ───────────── Program list ─────────────

    private async Task LoadProgramsAsync()
    {
        SetBusy(true, "LoadingPrograms");
        try
        {
            _all = await Task.Run(ProgramScanner.GetInstalledPrograms);
            ApplyFilter();
            SetBusy(false, "Ready");
        }
        catch (Exception ex)
        {
            SetBusy(false, "ErrorPrefix", ex.Message);
        }
    }

    private void ApplyFilter()
    {
        var q = SearchBox.Text.Trim();
        SearchPlaceholder.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var view = q.Length == 0
            ? _all
            : _all.Where(p => p.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                              p.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();

        ProgramsGrid.ItemsSource = view;
        CountText.Text = Loc.F("CountAll", _all.Count) +
                         (view.Count != _all.Count ? Loc.F("CountShown", view.Count) : "");
        UpdateButtons();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadProgramsAsync();
    private void ProgramsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void ProgramsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Selected != null) Uninstall_Click(sender, e);
    }

    // ───────────── Uninstall flow ─────────────

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        var p = Selected;
        if (p == null || _busy) return;

        if (Ask(Loc.F("ConfirmUninstallText", p.Name), "ConfirmUninstallTitle", MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            if (RestorePointCheck.IsChecked == true)
            {
                SetBusy(true, "CreatingRestorePoint");
                var ok = await Task.Run(() => LeftoverRemover.CreateRestorePoint(p.Name));
                if (!ok && Ask(Loc.T("RestorePointFailed"), "RestorePointTitle", MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    Status("Cancelled");
                    return;
                }
            }

            SetBusy(true, "UninstallerRunning", p.Name);
            try
            {
                await UninstallRunner.RunAsync(p, quiet: false);
            }
            catch (Exception ex)
            {
                if (Ask(Loc.F("UninstallerFailed", ex.Message), "UninstallerTitle", MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    Status("Cancelled");
                    return;
                }
            }

            if (UninstallRunner.StillInstalled(p) &&
                Ask(Loc.T("StillInstalled"), "WarningTitle", MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                Status("Cancelled");
                return;
            }

            await ScanAndShowLeftoversAsync(p);
        }
        finally
        {
            _busy = false;
            UpdateButtons();
            Cursor = null;
            await ReloadKeepStatusAsync();
        }
    }

    private async void ScanOnly_Click(object sender, RoutedEventArgs e)
    {
        var p = Selected;
        if (p == null || _busy) return;

        MessageBox.Show(this, Loc.T("ScanOnlyInfo"), Loc.T("ScanOnlyTitle"), MessageBoxButton.OK, MessageBoxImage.Information);

        try { await ScanAndShowLeftoversAsync(p); }
        finally
        {
            _busy = false;
            UpdateButtons();
            Cursor = null;
            await ReloadKeepStatusAsync();
        }
    }

    private async Task ScanAndShowLeftoversAsync(InstalledProgram p)
    {
        var progress = new Progress<string>(StatusRaw);
        SetBusy(true, "ScanningLeftovers");

        var leftovers = await Task.Run(() => new LeftoverScanner(p).Scan(progress));
        SetBusy(false, "LeftoversFound", leftovers.Count);

        if (leftovers.Count == 0)
        {
            MessageBox.Show(this, Loc.T("NoLeftovers"), Loc.T("ResultTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var win = new LeftoversWindow(p, leftovers) { Owner = this };
        win.ShowDialog();

        if (win.ResultSummary != null) StatusRaw(win.ResultSummary);
        else Status("LeftoversNotRemoved");
    }

    /// <summary>Reloads the list but keeps the current status message.</summary>
    private async Task ReloadKeepStatusAsync()
    {
        var (key, args, raw) = (_statusKey, _statusArgs, _statusRaw);
        await LoadProgramsAsync();
        (_statusKey, _statusArgs, _statusRaw) = (key, args, raw);
        RenderStatus();
    }

    // ───────────── Helpers ─────────────

    private MessageBoxResult Ask(string text, string titleKey, MessageBoxImage icon) =>
        MessageBox.Show(this, text, Loc.T(titleKey), MessageBoxButton.YesNo, icon);

    private void Status(string key, params object?[] args)
    {
        _statusKey = key;
        _statusArgs = args;
        _statusRaw = null;
        RenderStatus();
    }

    private void StatusRaw(string text)
    {
        _statusRaw = text;
        RenderStatus();
    }

    private void RenderStatus() =>
        StatusText.Text = _statusRaw ?? Loc.F(_statusKey, _statusArgs);

    private void SetBusy(bool busy, string statusKey, params object?[] args)
    {
        _busy = busy;
        Status(statusKey, args);
        Cursor = busy ? Cursors.Wait : null;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool hasSel = Selected != null;
        UninstallButton.IsEnabled = hasSel && !_busy;
        ScanOnlyButton.IsEnabled = hasSel && !_busy;
        RefreshButton.IsEnabled = !_busy;
        SettingsButton.IsEnabled = !_busy;
        LanguageBox.IsEnabled = !_busy;
    }
}

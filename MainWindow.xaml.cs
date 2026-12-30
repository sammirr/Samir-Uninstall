using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using UpRoot.Models;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>
/// Main window: sidebar navigation + Programs page.
/// Other pages live in partial files: Store, Trace, Backups, Settings.
/// </summary>
public partial class MainWindow : Window
{
    private List<InstalledProgram> _all = new();
    private List<InstalledProgram> _view = new();
    private bool _busy;

    // The status line is kept as key + args so it can be re-translated on language change
    private string _statusKey = "Ready";
    private object?[] _statusArgs = Array.Empty<object?>();
    private string? _statusRaw;

    public MainWindow()
    {
        InitializeComponent();

        SidebarVersion.Text = "v" + UpdateService.CurrentVersionText;
        InitSettingsPage();
        InitProcessPage();
        UpdateDriverButtons();

        Loc.Instance.LanguageChanged += OnLanguageChanged;
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        Loaded += async (_, _) =>
        {
            await LoadProgramsAsync();
            _startupDone = true;   // from here on requests run directly (one arriving during the load waits in PendingUninstallPath)
            if (PendingUninstallPath is { } path)
            {
                PendingUninstallPath = null;
                _requestRunning = true;
                try { await UninstallFromPathAsync(path); }
                finally { _requestRunning = false; }
            }
            await AutoCheckForUpdateAsync();
        };
        Status("Ready");
        UpdateButtons();
    }

    private InstalledProgram? Selected => ProgramsGrid.SelectedItem as InstalledProgram;
    private List<InstalledProgram> Checked => _all.Where(p => p.IsChecked).ToList();

    // ───────────── Navigation ─────────────

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (ProgramsPage == null || StorePage == null || TracePage == null || BackupsPage == null || SettingsPage == null ||
            ProcessesPage == null || CleanupPage == null ||
            NavPrograms == null || NavStore == null || NavProcesses == null || NavCleanup == null ||
            NavTrace == null || NavBackups == null || NavSettings == null || NavBundles == null || BundlesPage == null)
            return; // during InitializeComponent (the dock is created after the pages)

        ProgramsPage.Visibility = Vis(NavPrograms);
        ProcessesPage.Visibility = Vis(NavProcesses);
        CleanupPage.Visibility = Vis(NavCleanup);
        StorePage.Visibility = Vis(NavStore);
        TracePage.Visibility = Vis(NavTrace);
        BackupsPage.Visibility = Vis(NavBackups);
        SettingsPage.Visibility = Vis(NavSettings);
        BundlesPage.Visibility = Vis(NavBundles);

        if (NavStore.IsChecked == true && !_storeLoaded) _ = LoadStoreAsync();
        if (NavTrace.IsChecked == true) { LoadTraces(); RefreshAutoTrackStatus(); }
        if (NavSettings.IsChecked == true) RefreshAutoTrackStatus();
        SetProcessPageActive(NavProcesses.IsChecked == true);
        if (NavBackups.IsChecked == true) LoadBackups();
        if (NavBundles.IsChecked == true) OnBundlesPageShown();

        // Soft slide-in of the page that just opened
        FrameworkElement? shown = NavPrograms.IsChecked == true ? ProgramsPage
            : NavProcesses.IsChecked == true ? ProcessesPage
            : NavCleanup.IsChecked == true ? CleanupPage
            : NavStore.IsChecked == true ? StorePage
            : NavTrace.IsChecked == true ? TracePage
            : NavBackups.IsChecked == true ? BackupsPage
            : NavBundles.IsChecked == true ? BundlesPage
            : SettingsPage;
        AnimatePageIn(shown);

        static Visibility Vis(RadioButton r) => r.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void AnimatePageIn(FrameworkElement page)
    {
        if (!ThemeService.AnimationsEnabled)
        {
            page.BeginAnimation(OpacityProperty, null);
            page.Opacity = 1;
            page.RenderTransform = null;
            return;
        }
        var shift = new System.Windows.Media.TranslateTransform(0, 14);
        page.RenderTransform = shift;
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        var time = TimeSpan.FromMilliseconds(260);
        page.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, time) { EasingFunction = ease });
        shift.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new System.Windows.Media.Animation.DoubleAnimation(14, 0, time) { EasingFunction = ease });
    }

    private void ShowPage(RadioButton nav) => nav.IsChecked = true;

    private void OnLanguageChanged()
    {
        Task.Run(ExplorerMenuService.Sync);   // the menu texts follow the language
        ApplyFilter();
        ProgramsGrid.Items.Refresh();
        RenderStatus();
        RefreshSettingsTexts();
        LoadBackups();
        LoadTraces();
        UpdateStoreButtons();
        UpdateDriverButtons();
        UpdateBnBulk();
        UpdateGuardBulk();
        RefreshAutoTrackStatus();
        if (_drivers.Count > 0) DriversGrid.Items.Refresh();
    }

    // ───────────── Program list ─────────────

    private async Task LoadProgramsAsync()
    {
        SetBusy(true, "LoadingPrograms");
        try
        {
            _all = await Task.Run(ProgramScanner.GetInstalledPrograms);
            ApplyFilter();
            if (_procOwnersLoaded) _ = LoadProcessOwnersAsync();   // keep process → program links current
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

        _view = q.Length == 0
            ? _all
            : _all.Where(p => p.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                              p.Publisher.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();

        ProgramsGrid.ItemsSource = _view;
        UpdateCounts();
        UpdateButtons();
    }

    private void UpdateCounts()
    {
        int chk = _all.Count(p => p.IsChecked);
        if (CheckAllPrograms != null)
            CheckAllPrograms.IsChecked = _view.Count > 0 && _view.All(p => p.IsChecked);
        CountText.Text = Loc.F("CountAll", _all.Count) +
                         (_view.Count != _all.Count ? Loc.F("CountShown", _view.Count) : "") +
                         (chk > 0 ? Loc.F("CheckedCount", chk) : "");
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadProgramsAsync();

    /// <summary>F5 refreshes whatever the current page shows (the same as its Refresh / Scan button).</summary>
    private async void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F5 || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        try
        {
            if (NavPrograms.IsChecked == true) { if (!_busy) await LoadProgramsAsync(); }
            else if (NavStore.IsChecked == true) { if (!_storeBusy) await LoadStoreAsync(); }
            else if (NavTrace.IsChecked == true) { LoadTraces(); RefreshAutoTrackStatus(); }
            else if (NavBackups.IsChecked == true) LoadBackups();
            else if (NavBundles.IsChecked == true) { LoadGuardList(); await ScanBundlesAsync(); }
            else if (NavCleanup.IsChecked == true) { if (!_drBusy) await ScanDriversAsync(); }
            else if (NavProcesses.IsChecked == true) await SampleProcessesAsync();
        }
        catch (Exception ex) { Logger.Error("F5: " + ex.Message); }
    }
    private void ProgramsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void ProgramCheck_Click(object sender, RoutedEventArgs e)
    {
        UpdateCounts();
        UpdateButtons();
    }

    private void CheckAllPrograms_Click(object sender, RoutedEventArgs e)
    {
        bool value = (sender as CheckBox)?.IsChecked == true;
        foreach (var p in _view) p.IsChecked = value;
        UpdateCounts();
        UpdateButtons();
    }

    private void ProgramsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Only a double click on a row (not on the header or the checkbox)
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null) return;
        if (FindParent<CheckBox>(e.OriginalSource as DependencyObject) != null) return;
        if (Selected != null) _ = RunUninstallAsync(new List<InstalledProgram> { Selected });
    }

    // ───────────── Uninstall (single + batch) ─────────────

    private void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        var targets = Checked;
        if (targets.Count == 0 && Selected != null) targets.Add(Selected);
        if (targets.Count > 0) _ = RunUninstallAsync(targets);
    }

    /// <param name="rootCut">"Cut the root": also remove what could bring it back and keep it off the PC (single program).</param>
    private async Task RunUninstallAsync(List<InstalledProgram> targets, bool rootCut = false)
    {
        if (_busy || targets.Count == 0) return;
        if (rootCut && targets.Count != 1) rootCut = false;

        // UpRoot can't remove itself while running
        var self = targets.Where(p => CriticalGuard.Check(p) == CriticalLevel.Self).ToList();
        if (self.Count > 0)
        {
            MessageBox.Show(this, Loc.T("WarnSelf"), Loc.T("WarnTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            targets = targets.Except(self).ToList();
            if (targets.Count == 0) return;
        }

        bool batch = targets.Count > 1;

        // One confirmation: warnings inside, restore point never ticked in advance
        var confirm = new ConfirmUninstallWindow(targets, rootCut) { Owner = this };
        if (confirm.ShowDialog() != true) return;
        bool restorePoint = confirm.CreateRestorePoint;

        // Busy from here on: no second uninstall can start while the guard is being suspended
        _busy = true;
        Cursor = Cursors.Wait;
        UpdateButtons();

        List<InstalledProgram>? followUp = null;
        LeftoversWindow? live = null;
        var suspendedGuard = new List<GuardEntry>();
        try
        {
            // Programs that came back after a root cut: lift their guard while their uninstallers run
            suspendedGuard = await Task.Run(() => RootGuard.SuspendFor(targets));
            _suspendedGuard = suspendedGuard;

            if (suspendedGuard.Count > 0)
            {
                SetBusy(true, "GuardPausing");
                await Task.Delay(4000);   // the monitor re-reads the list every 3 seconds
            }

            if (restorePoint)
            {
                SetBusy(true, "CreatingRestorePoint");
                var name = batch ? Loc.F("BatchLeftoversTitle", targets.Count) : targets[0].Name;
                var ok = await Task.Run(() => LeftoverRemover.CreateRestorePoint(name));
                if (!ok && Ask(Loc.T("RestorePointFailed"), "RestorePointTitle", MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    Status("Cancelled");
                    return;
                }
            }

            var others = _all.Where(o => !targets.Contains(o)).ToList();
            var skipped = new List<string>();
            var title = batch ? Loc.F("BatchLeftoversTitle", targets.Count) : targets[0].Name;

            for (int i = 0; i < targets.Count; i++)
            {
                var p = targets[i];
                var prefix = batch ? Loc.F("BatchProgress", i + 1, targets.Count, p.Name) + " — " : "";
                var progress = new Progress<string>(t => StatusRaw(prefix + t));
                live?.Waiting(Loc.F("BatchProgress", i + 1, targets.Count, p.Name) + " — " + Loc.F("UninstallerRunning", p.Name));

                // 1) Fingerprint while the program is complete
                SetBusyRaw(prefix + Loc.F("Fingerprint", p.Name));
                var session = new UninstallSession(p, others);
                await Task.Run(() => session.Fingerprint(progress));

                // Root cut: who signed its files — read now, they are gone after the uninstall
                GuardEntry? guardEntry = null;
                if (rootCut)
                {
                    var signer = await Task.Run(() => RootGuard.SignerOf(p));
                    guardEntry = RootGuard.EntryFor(p, signer);
                }

                // 2) The program's own uninstaller
                SetBusyRaw(prefix + Loc.F("UninstallerRunning", p.Name));
                try
                {
                    await UninstallRunner.RunAsync(p, quiet: false, session.InstallDir);
                }
                catch (Exception ex)
                {
                    Logger.Error($"Uninstaller of {p.Name} failed: {ex.Message}");
                    if (!batch &&
                        Ask(Loc.F("UninstallerFailed", ex.Message), "UninstallerTitle", MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    {
                        Status("Cancelled");
                        return;
                    }
                }

                // Cancelled uninstaller: its whole folder would look like a leftover — never assume
                if (UninstallRunner.StillInstalled(p))
                {
                    if (batch) { skipped.Add(p.Name); continue; }
                    if (Ask(Loc.T("StillInstalled"), "WarningTitle", MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    {
                        Status("Cancelled");
                        return;
                    }
                }

                // 3) Leftovers = fingerprint items still present + new findings — shown live
                SetBusyRaw(prefix + Loc.T("ScanningLeftovers"));
                if (live == null)
                {
                    // Behaves like a dialog: the main window waits until it is closed
                    live = new LeftoversWindow(title, batch) { Owner = this };
                    _live = live;
                    SetMainEnabled(false);
                    live.Show();
                }
                live.BeginProgram(p.Name, i + 1, targets.Count);
                var window = live;
                var scanProgress = new Progress<string>(t => { StatusRaw(prefix + t); window.Phase(t); });
                var found = await Task.Run(() => session.FindLeftovers(scanProgress));
                await live.AddItemsAsync(found);

                // 4) Root cut: updaters / services / tasks found by signature or name, and keep it off the PC
                if (guardEntry != null && !UninstallRunner.StillInstalled(p))
                {
                    SetBusyRaw(Loc.F("RootScanning", p.Name));
                    live.RootPhase(Loc.F("RootScanning", p.Name));
                    var entry = guardEntry;
                    List<InstalledProgram> related = new();
                    var sources = await Task.Run(() => RootGuard.FindReinstallSources(entry, others, out related));
                    var have = found.ToDictionary(x => x.Key, StringComparer.OrdinalIgnoreCase);
                    var extra = new List<LeftoverItem>();
                    foreach (var src in sources)
                    {
                        src.ProgramName = p.Name;
                        if (have.TryGetValue(src.Key, out var existing))
                        {
                            // Already listed: only raise its confidence (and tick it) — never lower
                            if (existing.Confidence < src.Confidence && existing.IsPending)
                            {
                                existing.Confidence = src.Confidence;
                                if (src.IsSelected) existing.IsSelected = true;
                            }
                        }
                        else extra.Add(src);
                    }
                    await live.AddItemsAsync(extra);
                    RootGuard.Add(entry);
                    await Task.Run(MonitorManager.Apply);   // the monitor guards the list from now on
                    if (related.Count > 0) followUp = related;
                }

                live.ProgramScanned();
            }

            // The uninstallers are done: the guard is needed again now, not only after the leftovers window closes
            await RestoreGuardAsync(suspendedGuard);

            // All done: let the user choose and delete in the same window, then continue
            if (live != null)
            {
                live.ScanDone(skipped);
                live.Activate();
                Cursor = null;
                Status("LeftoversFound", live.FoundCount);
                await live.ClosedTask;
                SetMainEnabled(true);
                if (live.ResultSummary != null) StatusRaw(live.ResultSummary);
                else Status("LeftoversNotRemoved");
            }
            else if (skipped.Count > 0)
            {
                // Every program of the batch is still installed: nothing was scanned
                MessageBox.Show(this, Loc.F("BatchSkipped", string.Join(", ", skipped)), Loc.T("BatchTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }

            if (followUp != null)
            {
                var names = string.Join("\n", followUp.Select(x => "• " + x.Name));
                if (Ask(Loc.F("RootRelated", targets[0].Name, names), "RootCutTitle", MessageBoxImage.Question) != MessageBoxResult.Yes)
                    followUp = null;
            }
        }
        finally
        {
            // Something went wrong while the live window was open: let it finish so it can be closed
            if (live != null && live.IsScanning)
            {
                live.ScanDone(new List<string>());
                live.Activate();
                await live.ClosedTask;
            }
            SetMainEnabled(true);
            _live = null;
            await RestoreGuardAsync(suspendedGuard);
            _busy = false;
            Cursor = null;
            UpdateButtons();
            await ReloadKeepStatusAsync();
            if (NavBundles.IsChecked == true)
            {
                LoadGuardList();
                _bnLoaded = false;
                _ = ScanBundlesAsync();
            }
        }

        if (followUp != null && followUp.Count > 0)
        {
            // Pick the freshly loaded objects of the same programs
            var ids = followUp.Select(BundleDetector.IdOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fresh = _all.Where(x => ids.Contains(BundleDetector.IdOf(x))).ToList();
            if (fresh.Count > 0) await RunUninstallAsync(fresh);
        }
    }

    private void ScanOnly_Click(object sender, RoutedEventArgs e)
    {
        if (Selected != null) _ = ScanOnlyAsync(Selected);
    }

    private async Task ScanOnlyAsync(InstalledProgram p)
    {
        if (_busy) return;
        MessageBox.Show(this, Loc.T("ScanOnlyInfo"), Loc.T("ScanOnlyTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
        try
        {
            SetBusy(true, "ScanningLeftovers");
            var progress = new Progress<string>(StatusRaw);
            var others = _all.Where(o => !ReferenceEquals(o, p)).ToList();
            var items = await Task.Run(() => new LeftoverScanner(p, others).Scan(progress));
            ShowLeftovers(p.Name, items, false, new List<string>());
        }
        finally
        {
            _busy = false;
            Cursor = null;
            UpdateButtons();
            await ReloadKeepStatusAsync();
        }
    }

    // ───────────── Forced uninstall ─────────────

    private async void Forced_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var dlg = new ForcedWindow(_all) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        if (dlg.MatchedProgram != null)
        {
            await RunUninstallAsync(new List<InstalledProgram> { dlg.MatchedProgram });
            return;
        }
        if (dlg.Result == null) return;
        await RunForcedAsync(dlg.Result);
    }

    /// <summary>Forced uninstall of a program that has no (working) uninstall entry: close it, scan, show leftovers.</summary>
    private async Task RunForcedAsync(InstalledProgram p)
    {
        if (_busy) return;
        try
        {
            SetBusy(true, "ScanningLeftovers");
            LeftoversWindow.CloseProcessesIn(this, new[] { p.InstallLocation });

            var progress = new Progress<string>(StatusRaw);
            var items = await Task.Run(() => new LeftoverScanner(p, _all).Scan(progress));
            ShowLeftovers(p.Name, items, false, new List<string>());
        }
        finally
        {
            _busy = false;
            Cursor = null;
            UpdateButtons();
            await ReloadKeepStatusAsync();
        }
    }

    // ───────────── Leftovers dialog ─────────────

    private List<GuardEntry> _suspendedGuard = new();
    private LeftoversWindow? _live;

    /// <summary>Puts suspended guard entries back once and makes sure the monitor runs for them.</summary>
    private async Task RestoreGuardAsync(List<GuardEntry> suspended)
    {
        if (suspended.Count == 0 || !ReferenceEquals(suspended, _suspendedGuard)) return;
        _suspendedGuard = new();
        try
        {
            await Task.Run(() =>
            {
                RootGuard.Restore(suspended);
                MonitorManager.Apply();
            });
        }
        catch (Exception ex) { Logger.Error("Guard restore: " + ex.Message); }
    }

    /// <summary>
    /// Closing UpRoot in the middle of an uninstall or a deletion would leave it half done.
    /// Deleting: refused. Uninstalling: asked (default No); if closed anyway, the guard is put back first.
    /// </summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_live != null && _live.IsDeleting)
        {
            MessageBox.Show(this, Loc.T("CloseWhileDeleting"), Loc.T("WarnTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Cancel = true;
            return;
        }
        if (_busy || _storeBusy)
        {
            if (MessageBox.Show(this, Loc.T("CloseWhileBusy"), Loc.T("WarnTitle"), MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            try
            {
                if (_suspendedGuard.Count > 0)
                {
                    RootGuard.Restore(_suspendedGuard);
                    _suspendedGuard = new();
                    MonitorManager.Apply();
                }
            }
            catch (Exception ex) { Logger.Error("Guard restore on close: " + ex.Message); }
            _live?.AllowClose();
        }
        base.OnClosing(e);
    }

    /// <summary>Blocks the main window while the (non-modal) live leftovers window is open.</summary>
    private void SetMainEnabled(bool enabled)
    {
        if (Content is UIElement root) root.IsEnabled = enabled;
    }

    private void ShowLeftovers(string title, List<LeftoverItem> items, bool batch, List<string> skipped)
    {
        // Still busy while the leftovers are shown and deleted; the caller's finally ends it
        Cursor = null;
        Status("LeftoversFound", items.Count);

        var win = LeftoversWindow.ShowResult(this, title, items, batch, skipped);

        if (win.ResultSummary != null) StatusRaw(win.ResultSummary);
        else if (items.Count > 0) Status("LeftoversNotRemoved");
    }

    /// <summary>Reloads the list but keeps the current status message.</summary>
    private async Task ReloadKeepStatusAsync()
    {
        var (key, args, raw) = (_statusKey, _statusArgs, _statusRaw);
        await LoadProgramsAsync();
        (_statusKey, _statusArgs, _statusRaw) = (key, args, raw);
        RenderStatus();
    }

    // ───────────── Right-click menu ─────────────

    /// <summary>Right click selects the row under the mouse first.</summary>
    private void Grid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var row = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
        if (row == null || sender is not DataGrid grid) return;
        grid.SelectedItem = row.Item;
        row.Focus();
    }

    private void ProgramsMenu_Opened(object sender, RoutedEventArgs e)
    {
        bool ok = Selected != null && !_busy;
        foreach (var item in ProgramsMenu.Items.OfType<MenuItem>()) item.IsEnabled = ok;
    }

    private void CmUninstall_Click(object sender, RoutedEventArgs e)
    {
        if (Selected != null) _ = RunUninstallAsync(new List<InstalledProgram> { Selected });
    }

    private void CmScan_Click(object sender, RoutedEventArgs e)
    {
        if (Selected != null) _ = ScanOnlyAsync(Selected);
    }

    private void CmCheck_Click(object sender, RoutedEventArgs e)
    {
        if (Selected == null) return;
        Selected.IsChecked = !Selected.IsChecked;
        UpdateCounts();
        UpdateButtons();
    }

    private void CmOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Selected == null) return;
        var dir = new LeftoverScanner(Selected).InstallDir;
        if (dir == "" || !System.IO.Directory.Exists(dir))
        {
            MessageBox.Show(this, Loc.T("CmNoFolder"), Selected.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void CmRegistry_Click(object sender, RoutedEventArgs e)
    {
        if (Selected == null) return;
        OpenInRegedit(LeftoverScanner.UninstallKeyPath(Selected));
    }

    public static void OpenInRegedit(string key)
    {
        var full = key.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase) ? @"HKEY_LOCAL_MACHINE\" + key[5..]
                 : key.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase) ? @"HKEY_CURRENT_USER\" + key[5..]
                 : key;
        try
        {
            using var applet = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit");
            applet.SetValue("LastKey", @"Computer\" + full);
            Process.Start(new ProcessStartInfo("regedit.exe", "-m") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Error("Regedit: " + ex.Message);
        }
    }

    private void CmGoogle_Click(object sender, RoutedEventArgs e)
    {
        if (Selected != null) SearchGoogle(Selected.Name);
    }

    public static void SearchGoogle(string text)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://www.google.com/search?q=" + Uri.EscapeDataString(text))
            { UseShellExecute = true });
        }
        catch { }
    }

    private void CmCopyName_Click(object sender, RoutedEventArgs e)
    {
        if (Selected == null) return;
        try { Clipboard.SetText(Selected.Name); } catch { }
    }

    // ───────────── Helpers ─────────────

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private MessageBoxResult Ask(string text, string titleKey, MessageBoxImage icon) =>
        MessageBox.Show(this, text, Loc.T(titleKey), MessageBoxButton.YesNo, icon);

    /// <summary>Warning question — "No" is the default button.</summary>
    private MessageBoxResult AskWarning(string text) =>
        MessageBox.Show(this, text, Loc.T("WarnTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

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

    private void SetBusyRaw(string text)
    {
        _busy = true;
        StatusRaw(text);
        Cursor = Cursors.Wait;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        int chk = _all.Count(p => p.IsChecked);
        UninstallButton.Content = chk > 0 ? Loc.F("UninstallN", chk) : Loc.T("Uninstall");
        UninstallButton.IsEnabled = (chk > 0 || Selected != null) && !_busy;
        ScanOnlyButton.IsEnabled = Selected != null && !_busy;
        RefreshButton.IsEnabled = !_busy;
        ForcedButton.IsEnabled = !_busy;
    }
}

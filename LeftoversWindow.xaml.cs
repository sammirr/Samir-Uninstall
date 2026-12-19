using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using UpRoot.Models;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>
/// Leftovers of one program (or of a batch), compact and live:
///  • while scanning: five chips show where UpRoot is looking (files, shortcuts, registry, firewall, startup)
///    and how much it found there; the found items appear grouped by place, each with why it belongs;
///  • deleting: every item gets ✓ / ⟳ (after restart) / ✗ in place, with a one-line result at the end.
/// The window can be opened before the scan (live) or with a finished list (<see cref="ShowResult"/>).
/// </summary>
public partial class LeftoversWindow : Window
{
    private readonly string _title;
    private readonly bool _batch;
    private readonly ObservableCollection<LeftoverItem> _items = new();
    private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);
    private readonly TaskCompletionSource _closed = new();

    // Chips
    private readonly Border[] _chips = new Border[5];
    private readonly TextBlock[] _chipCounts = new TextBlock[5];
    private readonly int[] _chipState = new int[5];   // 0 waiting, 1 looking, 2 done
    private readonly Dictionary<string, int> _phaseToChip = new(StringComparer.Ordinal);

    private bool _scanning = true;
    private bool _phasesOpen;   // the scanner of the current program is reporting
    private bool _deleting;
    private string? _backupFolder;
    private int _programIndex, _programCount = 1;

    /// <summary>Summary shown in the main window's status bar.</summary>
    public string? ResultSummary { get; private set; }

    public bool IsScanning => _scanning;
    public bool IsDeleting => _deleting;
    private bool _forceClose;

    /// <summary>The main window is closing (the user confirmed): don't hold it up while scanning.</summary>
    public void AllowClose() => _forceClose = true;
    public int FoundCount => _items.Count;

    /// <summary>Completes when the window closes.</summary>
    public Task ClosedTask => _closed.Task;

    /// <param name="title">Program name, or e.g. "3 programs" for a batch.</param>
    /// <param name="batch">Show which program each leftover belongs to.</param>
    public LeftoversWindow(string title, bool batch)
    {
        InitializeComponent();
        _title = title;
        _batch = batch;

        var view = (ListCollectionView)CollectionViewSource.GetDefaultView(_items);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(LeftoverItem.Category)));
        view.SortDescriptions.Add(new SortDescription(nameof(LeftoverItem.CategoryOrder), ListSortDirection.Ascending));
        view.SortDescriptions.Add(new SortDescription(nameof(LeftoverItem.Confidence), ListSortDirection.Descending));
        view.SortDescriptions.Add(new SortDescription(nameof(LeftoverItem.Path), ListSortDirection.Ascending));
        ItemsList.ItemsSource = view;

        BuildChips();
        MapPhases();

        TitleText.Text = Loc.F("LvScanningTitle", title);
        PhaseText.Text = Loc.T("ScanningLeftovers");
        ScanBar.IsIndeterminate = true;
        CountText.Text = "0";
        CountLabel.Text = Loc.T("LvFound");
        UpdateFooter();

        Closing += (_, e) =>
        {
            // Never close in the middle of scanning or deleting (the uninstall is still going on / files half done)
            if (_deleting || (_scanning && !_forceClose)) e.Cancel = true;
        };
        Closed += (_, _) => { _sizeCts.Cancel(); _closed.TrySetResult(); };
    }

    /// <summary>Opens the window for a list that is already complete (scan only, background programs, forced).</summary>
    public static LeftoversWindow ShowResult(Window owner, string title, List<LeftoverItem> items, bool batch, List<string> skipped)
    {
        var w = new LeftoversWindow(title, batch) { Owner = owner };
        w.Loaded += async (_, _) =>
        {
            await w.AddItemsAsync(items);
            w.ScanDone(skipped);
        };
        w.ShowDialog();
        return w;
    }

    // ───────────────────────── Scan phase (called by the main window) ─────────────────────────

    /// <summary>A new program of the batch starts being scanned.</summary>
    public void BeginProgram(string name, int index, int count)
    {
        _programIndex = index;
        _programCount = count;
        _phasesOpen = true;
        for (int i = 0; i < 5; i++) SetChip(i, 0);
        PhaseText.Text = count > 1 ? Loc.F("LvProgramOf", index, count, name) : Loc.T("ScanningLeftovers");
        ScanBar.IsIndeterminate = false;
        ScanBar.Value = 0;
    }

    /// <summary>Something else is happening (e.g. the next program's uninstaller is running).</summary>
    public void Waiting(string text)
    {
        _phasesOpen = false;
        PhaseText.Text = text;
        for (int i = 0; i < 5; i++) if (_chipState[i] == 1) SetChip(i, 2);
        ScanBar.IsIndeterminate = true;
    }

    /// <summary>A progress message of the scanner: lights up the matching chip.</summary>
    public void Phase(string text)
    {
        if (!_scanning || !_phasesOpen) return;
        var prefix = _programCount > 1 ? $"{_programIndex}/{_programCount} · " : "";
        PhaseText.Text = prefix + text;
        if (!_phaseToChip.TryGetValue(text, out int chip)) return;
        for (int i = 0; i < 5; i++)
            if (_chipState[i] == 1 && i != chip) SetChip(i, 2);
        SetChip(chip, 1);
        ScanBar.IsIndeterminate = false;
        ScanBar.Value = _chipState.Count(s => s == 2) + 0.5;
    }

    /// <summary>
    /// Adds found leftovers (duplicates are ignored). The first ones appear one by one so the eye can follow,
    /// the rest at once. Folder and file sizes are measured in the background.
    /// </summary>
    public async Task AddItemsAsync(IEnumerable<LeftoverItem> found)
    {
        var fresh = new List<LeftoverItem>();
        foreach (var item in found)
        {
            if (!_keys.Add(item.Key)) continue;
            item.PropertyChanged += Item_PropertyChanged;
            item.ProgramLabel = _batch ? item.ProgramName : "";
            fresh.Add(item);
        }

        int staggered = 0;
        foreach (var item in fresh)
        {
            _items.Add(item);
            if (++staggered <= 25 && ThemeService.AnimationsEnabled)
            {
                UpdateCounts();
                await Task.Delay(35);
            }
        }
        UpdateCounts();
        UpdateFooter();
        _ = MeasureSizesAsync(fresh);
    }

    private readonly HashSet<LeftoverItem> _appeared = new();

    /// <summary>Soft appear of a new row (skipped when animations are off).</summary>
    private void Row_Loaded(object sender, RoutedEventArgs e)
    {
        if (!ThemeService.AnimationsEnabled || sender is not FrameworkElement { DataContext: LeftoverItem item } row) return;
        if (!_appeared.Add(item)) return;   // scrolled out and back in: no second flash
        var shift = new TranslateTransform(0, 6);
        row.RenderTransform = shift;
        var time = TimeSpan.FromMilliseconds(220);
        row.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, time));
        shift.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(6, 0, time));
    }

    private readonly CancellationTokenSource _sizeCts = new();

    private async Task MeasureSizesAsync(List<LeftoverItem> items)
    {
        var token = _sizeCts.Token;
        foreach (var item in items.Where(i => i.Kind is LeftoverKind.Folder or LeftoverKind.File))
        {
            if (token.IsCancellationRequested) return;
            long size;
            try { size = await Task.Run(() => MeasurePath(item.Path, token), token); }
            catch { continue; }
            if (size >= 0) item.Size = size;
            UpdateCounts();
        }
    }

    /// <summary>Size of a file or folder; links (junctions, symlinks) are not followed. Stops after 300 000 files.</summary>
    private static long MeasurePath(string path, CancellationToken token)
    {
        try
        {
            if (File.Exists(path)) return new FileInfo(path).Length;
            if (!Directory.Exists(path)) return -1;
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            };
            long total = 0;
            int n = 0;
            foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", opts))
            {
                if (++n > 300_000 || token.IsCancellationRequested) break;
                try { total += f.Length; } catch { }
            }
            return total;
        }
        catch { return -1; }
    }

    /// <summary>A program's scan is complete (its chips turn done).</summary>
    public void ProgramScanned()
    {
        _phasesOpen = false;
        for (int i = 0; i < 5; i++) SetChip(i, 2);
        ScanBar.Value = 5;
    }

    /// <summary>The whole scan is complete: the user can choose and delete.</summary>
    public void ScanDone(List<string> skipped)
    {
        _scanning = false;
        ProgramScanned();
        ScanBar.IsIndeterminate = false;
        ScanBar.Value = 5;

        TitleText.Text = _items.Count == 0 ? Loc.F("LvCleanTitle", _title) : Loc.F("LeftoversHeader", _title, _items.Count);
        var notes = new List<string>();
        if (_items.Count > 0) notes.Add(Loc.T("LvHint"));
        if (skipped.Count > 0) notes.Add(Loc.F("BatchSkipped", string.Join(", ", skipped)));
        PhaseText.Text = string.Join("  ", notes);

        EmptyText.Text = _items.Count == 0 ? Loc.T("NoLeftovers") : "";
        SoundService.Play(SoundKind.Done);
        UpdateFooter();
    }

    // ───────────────────────── Chips ─────────────────────────

    private void BuildChips()
    {
        string[] glyphs = { "\uE8B7", "\uE71B", "\uE943", "\uEA18", "\uE7E8" };
        for (int i = 0; i < 5; i++)
        {
            var count = new TextBlock { FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new TextBlock
            {
                FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = glyphs[i], FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
            });
            panel.Children.Add(new TextBlock { Text = Loc.T(LeftoverItem.CategoryKeys[i]), VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(count);
            var chip = new Border { Style = (Style)FindResource("Chip"), Child = panel };
            _chips[i] = chip;
            _chipCounts[i] = count;
            ChipsPanel.Children.Add(chip);
            SetChip(i, 0);
        }
    }

    /// <summary>The scanner's progress messages → chip (0 files, 1 shortcuts, 2 registry, 3 firewall, 4 startup).</summary>
    private void MapPhases()
    {
        void Map(string key, int chip) => _phaseToChip[Loc.T(key)] = chip;
        Map("ScanInstallDir", 0);
        Map("ScanFiles", 0);
        Map("ScanShortcuts", 1);
        Map("ScanRegistry", 2);
        Map("ScanClasses", 2);
        Map("ScanValues", 2);
        Map("ScanMsi", 2);
        Map("ScanFirewall", 3);
        Map("ScanStartup", 4);
        Map("ScanServices", 4);
        Map("ScanTasks", 4);
    }

    /// <summary>Marks the "cut the root" search as part of the startup / services chip.</summary>
    public void RootPhase(string text)
    {
        _phasesOpen = false;
        PhaseText.Text = text;
        for (int i = 0; i < 5; i++) if (_chipState[i] == 1 && i != 4) SetChip(i, 2);
        SetChip(4, 1);
    }

    private void SetChip(int i, int state)
    {
        _chipState[i] = state;
        var chip = _chips[i];
        var panel = (StackPanel)chip.Child;
        Brush fg = state switch
        {
            1 => (Brush)FindResource("TextBrush"),
            2 => (Brush)FindResource("BrandBrush"),
            _ => (Brush)FindResource("MutedBrush")
        };
        foreach (var t in panel.Children.OfType<TextBlock>()) t.Foreground = fg;
        chip.Background = state == 2 ? (Brush)FindResource("BrandSoftBrush") : (Brush)FindResource("PanelBrush");
        chip.BorderBrush = (Brush)FindResource("BrandBrush");
        chip.BorderThickness = new Thickness(state == 1 ? 1 : 0);
    }

    private void UpdateCounts()
    {
        var byCat = new int[5];
        foreach (var i in _items) byCat[i.CategoryOrder]++;
        for (int c = 0; c < 5; c++) _chipCounts[c].Text = byCat[c] > 0 ? byCat[c].ToString() : "";
        // After a deletion the big number is what is LEFT, before it what was FOUND
        CountText.Text = (ResultSummary != null ? _items.Count(i => i.IsPending) : _items.Count).ToString();
        long bytes = _items.Where(i => i.Size > 0 && i.IsPending).Sum(i => i.Size);
        CountLabel.Text = ResultSummary != null ? Loc.T("LvLeft")
                        : bytes > 0 ? Loc.F("LvFoundSize", LeftoverItem.FormatSize(bytes)) : Loc.T("LvFound");
    }

    // ───────────────────────── Footer / selection ─────────────────────────

    private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LeftoverItem.IsSelected)) UpdateFooter();
    }

    private void UpdateFooter()
    {
        var pending = _items.Where(i => i.IsPending).ToList();
        int selected = pending.Count(i => i.IsSelected);
        DeleteButton.IsEnabled = !_scanning && !_deleting && selected > 0;
        SelAllButton.IsEnabled = SelNoneButton.IsEnabled = !_deleting && pending.Count > 0;
        CloseButton.IsEnabled = !_deleting && !_scanning;
        if (_deleting) return;
        if (_scanning) StatusText.Text = Loc.T("LvStillScanning");
        else if (ResultSummary == null) StatusText.Text = Loc.F("SelectedCount", selected, pending.Count);
    }

    private void SelectAll_Click(object s, RoutedEventArgs e) { foreach (var i in _items.Where(i => i.IsPending)) i.IsSelected = true; }
    private void SelectNone_Click(object s, RoutedEventArgs e) { foreach (var i in _items.Where(i => i.IsPending)) i.IsSelected = false; }

    private void Close_Click(object s, RoutedEventArgs e) => Close();

    /// <summary>A leftover that couldn't be deleted: show who holds it, free it, and delete it now.</summary>
    private void WhoLocks_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LeftoverItem item || _deleting) return;
        var win = new LockWindow(item.Path) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        win.ShowDialog();
        if (!File.Exists(item.Path) && !Directory.Exists(item.Path))
        {
            item.Error = "";
            item.State = LeftoverState.Removed;
            UpdateCounts();
        }
    }

    private void OpenBackup_Click(object s, RoutedEventArgs e)
    {
        if (_backupFolder != null && Directory.Exists(_backupFolder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_backupFolder}\"") { UseShellExecute = true });
    }

    // ───────────────────────── Delete ─────────────────────────

    private async void Delete_Click(object s, RoutedEventArgs e)
    {
        var selected = _items.Where(i => i.IsPending && i.IsSelected).ToList();
        if (selected.Count == 0) return;

        int low = selected.Count(i => i.Confidence == Confidence.Low);
        var msg = Loc.F("ConfirmDelete", selected.Count);
        if (low > 0) msg += Loc.F("LowWarning", low);
        msg += Loc.T("ContinueQ");

        if (MessageBox.Show(this, msg, Loc.T("ConfirmTitle"), MessageBoxButton.YesNo,
                low > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question,
                low > 0 ? MessageBoxResult.No : MessageBoxResult.Yes) != MessageBoxResult.Yes)
            return;

        // Programs still running from these folders would lock their files
        CloseProcessesIn(this, selected.Where(i => i.Kind == LeftoverKind.Folder).Select(i => i.Path));

        _deleting = true;
        UpdateFooter();
        TitleText.Text = Loc.F("LvDeletingTitle", _title);
        ScanBar.IsIndeterminate = false;
        ScanBar.Maximum = selected.Count;
        ScanBar.Value = 0;

        int done = 0;
        var progress = new Progress<string>(t => StatusText.Text = t);
        var itemDone = new Progress<(LeftoverItem item, LeftoverState state, string error)>(r =>
        {
            r.item.Error = r.error;
            r.item.IsSelected = false;
            r.item.State = r.state;
            ScanBar.Value = ++done;
            ItemsList.ScrollIntoView(r.item);
        });

        RemoveResult result;
        try
        {
            result = await Task.Run(() => LeftoverRemover.Remove(_title, selected, progress, itemDone));
        }
        catch (Exception ex)
        {
            _deleting = false;
            Logger.Error("Leftover removal: " + ex);
            MessageBox.Show(this, Loc.F("ErrorPrefix", ex.Message), Loc.T("WarnTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            UpdateFooter();
            return;
        }

        // Let the last per-item updates arrive before summing up
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        _deleting = false;
        _backupFolder = result.BackupFolder;
        SoundService.Play(SoundKind.Done);

        ResultSummary = Loc.F("ResultRemoved", _title, result.Removed) +
                        (result.ScheduledForReboot > 0 ? Loc.F("ResultReboot", result.ScheduledForReboot) : "") +
                        (result.Failed > 0 ? Loc.F("ResultFailed", result.Failed) : "") + ".";

        int remaining = _items.Count(i => i.IsPending);
        TitleText.Text = result.Failed == 0 && remaining == 0 ? Loc.F("LvAllRemovedTitle", _title) : Loc.F("LvRemovedTitle", _title);
        PhaseText.Text = Loc.T("LvBackupNote");
        StatusText.Text = ResultSummary;
        OpenBackupButton.Visibility = Visibility.Visible;
        UpdateCounts();
        UpdateFooter();

        if (result.Errors.Count > 0)
            MessageBox.Show(this, ResultSummary + Loc.T("ErrorsList") + string.Join("\n", result.Errors.Take(10)),
                Loc.T("ResultTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>
    /// Finds processes running from the folders and offers to close them.
    /// Locked files that remain are deleted on restart by the remover.
    /// </summary>
    public static void CloseProcessesIn(Window owner, IEnumerable<string> folders)
    {
        var all = new List<(Process proc, string path)>();
        var seen = new HashSet<int>();
        foreach (var f in folders.Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f)))
            foreach (var t in ProcessHelper.FindInFolder(f))
            {
                if (seen.Add(t.proc.Id)) all.Add(t);
                else t.proc.Dispose();
            }

        if (all.Count == 0) return;

        var names = string.Join("\n", all.Select(t => "• " + Path.GetFileName(t.path)).Distinct().Take(15));
        if (MessageBox.Show(owner, Loc.F("CloseRunning", names), Loc.T("WarnTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            foreach (var t in all) t.proc.Dispose();
            return;
        }

        int alive = ProcessHelper.Kill(all);
        if (alive > 0)
            MessageBox.Show(owner, Loc.F("StillRunning", alive), Loc.T("WarnTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
    }
}

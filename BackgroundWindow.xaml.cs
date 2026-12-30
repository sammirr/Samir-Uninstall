using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>Results of the background analysis: end, turn off autostart, or remove deeply.</summary>
public partial class BackgroundWindow : Window
{
    private List<BackgroundFinding> _findings = new();
    private readonly Func<IProgress<string>, Task<List<BackgroundFinding>>>? _reanalyze;
    private bool _refreshing;

    /// <summary>Set when the user chose "Remove deeply" — the main window runs the removal (one or several programs).</summary>
    public List<BackgroundFinding> RemoveRequests { get; } = new();

    /// <param name="reanalyze">Runs the analysis again (Refresh / F5, and after ending or turning off a program).</param>
    public BackgroundWindow(List<BackgroundFinding> findings,
                            Func<IProgress<string>, Task<List<BackgroundFinding>>>? reanalyze = null)
    {
        InitializeComponent();
        _reanalyze = reanalyze;
        RefreshButton.Visibility = reanalyze == null ? Visibility.Collapsed : Visibility.Visible;
        ShowFindings(findings);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.F5) { e.Handled = true; _ = RefreshAsync(); }
        };
    }

    private void ShowFindings(List<BackgroundFinding> findings)
    {
        var keep = Selected?.Path;
        // Ticks survive a refresh (same exe = same program)
        var ticked = _findings.Where(f => f.IsChecked).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in findings) f.IsChecked = ticked.Contains(f.Path);
        _findings = findings;
        FindingsGrid.ItemsSource = _findings;

        long mem = findings.Sum(f => f.Memory);
        double cpu = findings.Sum(f => f.Cpu);
        int suspicious = findings.Count(f => f.IsSuspicious);
        HeaderText.Text = findings.Count == 0
            ? Loc.T("BgTitle")
            : Loc.F("BgHeader", findings.Count, FormatSize(mem), cpu.ToString("0.0")) +
              (suspicious > 0 ? Loc.F("BgHeaderSuspicious", suspicious) : "");
        EmptyText.Visibility = findings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Keep the same program selected after a refresh if it is still there
        var again = keep == null ? null : findings.FirstOrDefault(f => f.Path.Equals(keep, StringComparison.OrdinalIgnoreCase));
        if (again != null) { FindingsGrid.SelectedItem = again; FindingsGrid.ScrollIntoView(again); }
        else if (findings.Count > 0) FindingsGrid.SelectedIndex = 0;
        UpdateButtons();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    /// <summary>Measures and classifies everything again.</summary>
    private async Task RefreshAsync(string? note = null)
    {
        if (_reanalyze == null || _refreshing) return;
        _refreshing = true;
        RefreshButton.IsEnabled = false;
        FindingsGrid.IsEnabled = false;
        var oldCursor = Cursor;
        Cursor = System.Windows.Input.Cursors.Wait;
        try
        {
            var progress = new Progress<string>(t => HeaderText.Text = t);
            var findings = await _reanalyze(progress);
            ShowFindings(findings);
            SetNote(note);
        }
        catch (Exception ex)
        {
            SetNote(Loc.F("ErrorPrefix", ex.Message));
        }
        finally
        {
            _refreshing = false;
            RefreshButton.IsEnabled = true;
            FindingsGrid.IsEnabled = true;
            Cursor = oldCursor;
            UpdateButtons();
        }
    }

    /// <summary>Result of the last action; stays visible across the refresh that follows it.</summary>
    private void SetNote(string? text)
    {
        ActionText.Text = text ?? "";
        ActionText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private BackgroundFinding? Selected => FindingsGrid.SelectedItem as BackgroundFinding;

    private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024.0 / 1024 / 1024:0.00} GB" : $"{bytes / 1024.0 / 1024:0.0} MB";

    private void FindingsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    /// <summary>The ticked programs, or the selected one when none is ticked.</summary>
    private List<BackgroundFinding> Targets => Checkable.Targets(_findings, Selected);

    private void UpdateButtons()
    {
        var f = Selected;
        int n = _findings.Count(x => x.IsChecked);
        foreach (var b in new[] { GoogleButton, LocationButton }) b.IsEnabled = f != null && !_refreshing;
        EndButton.IsEnabled = RemoveButton.IsEnabled = (n > 0 || f != null) && !_refreshing;
        DisableButton.IsEnabled = Targets.Any(x => x.Startup.Count > 0) && !_refreshing;
        EndButton.Content = n > 0 ? Loc.F("BgEndN", n) : Loc.T("PmEnd");
        DisableButton.Content = n > 0 ? Loc.F("BgDisableN", n) : Loc.T("BgDisable");
        RemoveButton.Content = n > 0 ? Loc.F("BgRemoveN", n) : Loc.T("BgRemove");
        CheckAll.IsChecked = _findings.Count > 0 && n == _findings.Count;
        StatusText.Text = f == null ? "" : $"{f.Company}  • " + (f.Signer == "" ? Loc.T("BgUnsigned")
            : f.SignatureValid ? Loc.F("BgSignedValid", f.Signer) : Loc.F("BgSignedInvalid", f.Signer));
    }

    private void Google_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } f) MainWindow.SearchGoogle($"{f.Name}.exe {f.Company}".Trim());
    }

    private void Location_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } f || !System.IO.File.Exists(f.Path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{f.Path}\"") { UseShellExecute = true });
    }

    private void RowCheck_Click(object sender, RoutedEventArgs e) => UpdateButtons();

    private void CheckAll_Click(object sender, RoutedEventArgs e)
    {
        bool on = CheckAll.IsChecked == true;
        foreach (var f in _findings) f.IsChecked = on;
        UpdateButtons();
    }

    private void End_Click(object sender, RoutedEventArgs e)
    {
        var list = Targets;
        if (list.Count == 0) return;
        var text = list.Count == 1
            ? Loc.F("BgEndConfirm", list[0].Title, list[0].Pids.Count)
            : Loc.F("BgEndConfirmN", list.Count, list.Sum(f => f.Pids.Count), MainWindow.Bullets(list.Select(f => f.Title)));
        if (MessageBox.Show(this, text, Loc.T("ConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        int failed = list.Sum(EndAll);
        var note = failed > 0 ? Loc.F("StillRunning", failed)
                 : list.Count == 1 ? Loc.F("BgEnded", list[0].Title) : Loc.F("BgEndedN", list.Count);
        foreach (var f in list) f.IsChecked = false;
        SetNote(note);
        _ = RefreshAsync(note);   // the ended programs leave the list (unless something restarts them)
    }

    /// <summary>Ends every process of the finding. Returns how many could not be ended.</summary>
    public static int EndAll(BackgroundFinding f)
    {
        int failed = 0;
        foreach (var pid in f.Pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                // The PID must still belong to the same exe (PIDs are reused)
                var path = ProcessHelper.GetPath(p);
                if (path == null || !path.Equals(f.Path, StringComparison.OrdinalIgnoreCase)) continue;
                p.Kill(entireProcessTree: true);
                if (!p.WaitForExit(5000)) failed++;
            }
            catch (ArgumentException) { }   // already gone
            catch { failed++; }
        }
        Logger.Info($"Background analysis: ended {f.Path} ({f.Pids.Count} processes, {failed} failed)");
        return failed;
    }

    private void Disable_Click(object sender, RoutedEventArgs e)
    {
        var targets = Targets.Where(x => x.Startup.Count > 0).ToList();
        if (targets.Count == 0) return;
        string text;
        if (targets.Count == 1)
        {
            var f0 = targets[0];
            text = Loc.F("BgDisableConfirm", f0.Title, string.Join("\n", f0.Startup.Select(s => $"• {s.KindText}: {s.ValueName ?? s.Location}")));
        }
        else text = Loc.F("BgDisableConfirmN", targets.Count,
            MainWindow.Bullets(targets.Select(f => $"{f.Title} — {string.Join(", ", f.Startup.Select(s => s.KindText).Distinct())}")));
        if (MessageBox.Show(this, text, Loc.T("ConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        var errors = new List<string>();
        foreach (var f in targets)
        {
            var backup = StartupService.NewBackupFolder(f.Title);   // one backup per program: restorable one by one
            var errs = f.Startup.Select(s => StartupService.Disable(s, backup)).Where(err => err != null).ToList();
            if (errs.Count == 0) f.Startup.Clear();
            else errors.Add($"{f.Title}: {errs[0]}");
            f.IsChecked = false;
        }
        var note = errors.Count > 0 ? Loc.F("ErrorPrefix", string.Join("; ", errors))
                 : targets.Count == 1 ? Loc.F("BgDisabled", targets[0].Title) : Loc.F("BgDisabledN", targets.Count);
        SetNote(note);
        FindingsGrid.Items.Refresh();
        UpdateButtons();
        _ = RefreshAsync(note);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var list = Targets;
        if (list.Count == 0) return;
        string text;
        if (list.Count == 1)
        {
            var f = list[0];
            var how = f.Owner != null ? Loc.F("BgRemoveOwner", f.Owner.Name) : Loc.T("BgRemoveOrphan");
            text = Loc.F("BgRemoveConfirm", f.Title, how);
        }
        else text = Loc.F("BgRemoveConfirmN", list.Count,
            MainWindow.Bullets(list.Select(f => f.Owner != null ? $"{f.Title} → {f.Owner.Name}" : f.Title)));
        if (MessageBox.Show(this, text, Loc.T("ConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;

        RemoveRequests.AddRange(list);
        DialogResult = true;
    }
}

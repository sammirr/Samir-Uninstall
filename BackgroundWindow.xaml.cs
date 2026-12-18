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

    /// <summary>Set when the user chose "Remove deeply" — the main window runs the removal.</summary>
    public BackgroundFinding? RemoveRequest { get; private set; }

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

    private void UpdateButtons()
    {
        var f = Selected;
        foreach (var b in new[] { GoogleButton, LocationButton, EndButton, RemoveButton }) b.IsEnabled = f != null && !_refreshing;
        DisableButton.IsEnabled = f is { Startup.Count: > 0 } && !_refreshing;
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

    private void End_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } f) return;
        if (MessageBox.Show(this, Loc.F("BgEndConfirm", f.Title, f.Pids.Count), Loc.T("ConfirmTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        int failed = EndAll(f);
        var note = failed == 0 ? Loc.F("BgEnded", f.Title) : Loc.F("StillRunning", failed);
        SetNote(note);
        _ = RefreshAsync(note);   // the ended program leaves the list (unless something restarts it)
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
        if (Selected is not { } f || f.Startup.Count == 0) return;
        var list = string.Join("\n", f.Startup.Select(s => $"• {s.KindText}: {s.ValueName ?? s.Location}"));
        if (MessageBox.Show(this, Loc.F("BgDisableConfirm", f.Title, list), Loc.T("ConfirmTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        var backup = StartupService.NewBackupFolder(f.Title);
        var errors = f.Startup.Select(s => StartupService.Disable(s, backup)).Where(err => err != null).ToList();
        var note = errors.Count == 0 ? Loc.F("BgDisabled", f.Title) : Loc.F("ErrorPrefix", errors[0]);
        SetNote(note);
        if (errors.Count == 0) f.Startup.Clear();
        FindingsGrid.Items.Refresh();
        UpdateButtons();
        _ = RefreshAsync(note);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } f) return;
        var how = f.Owner != null ? Loc.F("BgRemoveOwner", f.Owner.Name) : Loc.T("BgRemoveOrphan");
        if (MessageBox.Show(this, Loc.F("BgRemoveConfirm", f.Title, how), Loc.T("ConfirmTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        RemoveRequest = f;
        DialogResult = true;
    }
}

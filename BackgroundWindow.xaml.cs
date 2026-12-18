using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using SamirUninstaller.Services;

namespace SamirUninstaller.Views;

/// <summary>Results of the background analysis: end, turn off autostart, or remove deeply.</summary>
public partial class BackgroundWindow : Window
{
    private readonly List<BackgroundFinding> _findings;

    /// <summary>Set when the user chose "Remove deeply" — the main window runs the removal.</summary>
    public BackgroundFinding? RemoveRequest { get; private set; }

    public BackgroundWindow(List<BackgroundFinding> findings)
    {
        InitializeComponent();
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
        if (findings.Count > 0) FindingsGrid.SelectedIndex = 0;
        UpdateButtons();
    }

    private BackgroundFinding? Selected => FindingsGrid.SelectedItem as BackgroundFinding;

    private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / 1024.0 / 1024 / 1024:0.00} GB" : $"{bytes / 1024.0 / 1024:0.0} MB";

    private void FindingsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        var f = Selected;
        foreach (var b in new[] { GoogleButton, LocationButton, EndButton, RemoveButton }) b.IsEnabled = f != null;
        DisableButton.IsEnabled = f is { Startup.Count: > 0 };
        StatusText.Text = f == null ? "" : $"{f.Company}  {(f.Signer != "" ? "• " + Loc.F("BgSigned", f.Signer) : "• " + Loc.T("BgUnsigned"))}";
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
        StatusText.Text = failed == 0 ? Loc.F("BgEnded", f.Title) : Loc.F("StillRunning", failed);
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
        StatusText.Text = errors.Count == 0 ? Loc.F("BgDisabled", f.Title) : Loc.F("ErrorPrefix", errors[0]);
        if (errors.Count == 0) f.Startup.Clear();
        FindingsGrid.Items.Refresh();
        UpdateButtons();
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

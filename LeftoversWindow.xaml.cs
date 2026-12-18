using System.Diagnostics;
using System.IO;
using System.Windows;
using SamirUninstaller.Models;
using SamirUninstaller.Services;

namespace SamirUninstaller.Views;

public partial class LeftoversWindow : Window
{
    private readonly string _title;
    private readonly List<LeftoverItem> _items;

    /// <summary>Summary shown in the main window's status bar.</summary>
    public string? ResultSummary { get; private set; }

    /// <param name="title">Program name, or e.g. "3 programs" for a batch.</param>
    /// <param name="showProgramColumn">Show which program each leftover belongs to (batch).</param>
    public LeftoversWindow(string title, List<LeftoverItem> items, bool showProgramColumn)
    {
        InitializeComponent();
        _title = title;
        _items = items;
        TitleText.Text = Loc.F("LeftoversHeader", title, items.Count);
        ProgramColumn.Visibility = showProgramColumn ? Visibility.Visible : Visibility.Collapsed;
        LeftoverGrid.ItemsSource = _items;
        foreach (var i in _items) i.PropertyChanged += (_, _) => UpdateStatus();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        int n = _items.Count(i => i.IsSelected);
        StatusText.Text = Loc.F("SelectedCount", n, _items.Count);
        DeleteButton.IsEnabled = n > 0;
    }

    private void SelectAll_Click(object s, RoutedEventArgs e) { foreach (var i in _items) i.IsSelected = true; }
    private void SelectNone_Click(object s, RoutedEventArgs e) { foreach (var i in _items) i.IsSelected = false; }
    private void SelectHigh_Click(object s, RoutedEventArgs e)
    {
        foreach (var i in _items) i.IsSelected = i.Confidence == Confidence.High;
    }

    private void Close_Click(object s, RoutedEventArgs e) => Close();

    private async void Delete_Click(object s, RoutedEventArgs e)
    {
        var selected = _items.Where(i => i.IsSelected).ToList();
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

        IsEnabled = false;
        var progress = new Progress<string>(t => StatusText.Text = t);
        RemoveResult result;
        try
        {
            result = await Task.Run(() => LeftoverRemover.Remove(_title, selected, progress));
        }
        finally
        {
            IsEnabled = true;
        }
        SoundService.Play(SoundKind.Done);

        foreach (var item in selected) _items.Remove(item);
        LeftoverGrid.Items.Refresh();
        UpdateStatus();

        ResultSummary = Loc.F("ResultRemoved", _title, result.Removed) +
                        (result.ScheduledForReboot > 0 ? Loc.F("ResultReboot", result.ScheduledForReboot) : "") +
                        (result.Failed > 0 ? Loc.F("ResultFailed", result.Failed) : "") + ".";

        var details = ResultSummary + Loc.F("BackupFolder", result.BackupFolder);
        if (result.Errors.Count > 0)
            details += Loc.T("ErrorsList") + string.Join("\n", result.Errors.Take(10));

        var open = MessageBox.Show(this, details + Loc.T("OpenBackupQ"), Loc.T("ResultTitle"),
            MessageBoxButton.YesNo, result.Failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information,
            MessageBoxResult.No);
        if (open == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{result.BackupFolder}\"") { UseShellExecute = true });

        if (_items.Count == 0) Close();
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

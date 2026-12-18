using System.Diagnostics;
using System.Windows;
using SamirUninstaller.Models;
using SamirUninstaller.Services;

namespace SamirUninstaller.Views;

public partial class LeftoversWindow : Window
{
    private readonly InstalledProgram _program;
    private readonly List<LeftoverItem> _items;

    /// <summary>Summary shown in the main window's status bar.</summary>
    public string? ResultSummary { get; private set; }

    public LeftoversWindow(InstalledProgram program, List<LeftoverItem> items)
    {
        InitializeComponent();
        _program = program;
        _items = items;
        TitleText.Text = Loc.F("LeftoversHeader", program.Name, items.Count);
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
                low > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        IsEnabled = false;
        var progress = new Progress<string>(t => StatusText.Text = t);
        var result = await Task.Run(() => LeftoverRemover.Remove(_program.Name, selected, progress));
        IsEnabled = true;
        SoundService.Play(SoundKind.Done);

        foreach (var item in selected) _items.Remove(item);
        LeftoverGrid.Items.Refresh();
        UpdateStatus();

        ResultSummary = Loc.F("ResultRemoved", _program.Name, result.Removed) +
                        (result.ScheduledForReboot > 0 ? Loc.F("ResultReboot", result.ScheduledForReboot) : "") +
                        (result.Failed > 0 ? Loc.F("ResultFailed", result.Failed) : "") + ".";

        var details = ResultSummary + Loc.F("BackupFolder", result.BackupFolder);
        if (result.Errors.Count > 0)
            details += Loc.T("ErrorsList") + string.Join("\n", result.Errors.Take(10));

        var open = MessageBox.Show(this, details + Loc.T("OpenBackupQ"), Loc.T("ResultTitle"),
            MessageBoxButton.YesNo, result.Failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        if (open == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{result.BackupFolder}\"") { UseShellExecute = true });

        if (_items.Count == 0) Close();
    }
}

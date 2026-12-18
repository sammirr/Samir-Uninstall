using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using SamirUninstaller.Models;
using SamirUninstaller.Services;

namespace SamirUninstaller.Views;

/// <summary>Process manager page: live CPU / memory, end process, open location, uninstall the owning program.</summary>
public partial class MainWindow
{
    private readonly ProcessService _procService = new();
    private readonly ObservableCollection<ProcessRow> _procRows = new();
    private ListCollectionView? _procView;
    private DispatcherTimer? _procTimer;
    private bool _procSampling;
    private bool _procOwnersLoaded;

    private ProcessRow? SelectedProcess => ProcessGrid.SelectedItem as ProcessRow;

    private void InitProcessPage()
    {
        _procView = new ListCollectionView(_procRows)
        {
            IsLiveSorting = true,
            Filter = o => ProcessFilter(o as ProcessRow)
        };
        _procView.LiveSortingProperties.Add(nameof(ProcessRow.Cpu));
        _procView.LiveSortingProperties.Add(nameof(ProcessRow.Memory));
        _procView.SortDescriptions.Add(new SortDescription(nameof(ProcessRow.Memory), ListSortDirection.Descending));
        ProcessGrid.ItemsSource = _procView;

        _procTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _procTimer.Tick += async (_, _) => await SampleProcessesAsync();
        UpdateProcessButtons();
    }

    /// <summary>Called when the page is shown or hidden — sampling only runs while it is visible.</summary>
    private void SetProcessPageActive(bool active)
    {
        if (_procTimer == null) return;
        if (active)
        {
            _ = SampleProcessesAsync();
            _procTimer.Start();
            if (!_procOwnersLoaded) _ = LoadProcessOwnersAsync();
        }
        else _procTimer.Stop();
    }

    private async Task LoadProcessOwnersAsync()
    {
        var programs = _all.ToList();
        if (programs.Count == 0) return;
        _procOwnersLoaded = true;
        var owners = await Task.Run(() => ProcessService.BuildOwnerList(programs));
        _procService.ApplyOwners(owners);
        UpdateProcessButtons();
    }

    private async Task SampleProcessesAsync()
    {
        if (_procSampling) return;
        _procSampling = true;
        try
        {
            var (added, removed, all, totalCpu) = await Task.Run(_procService.Sample);

            foreach (var r in removed) _procRows.Remove(r);
            foreach (var r in all) r.Commit();
            foreach (var r in added) _procRows.Add(r);

            var (used, total, load) = ProcessService.GetMemoryStatus();
            PmStatusText.Text = Loc.F("PmStatus", _procRows.Count, totalCpu.ToString("0"),
                (used / 1024.0 / 1024 / 1024).ToString("0.0"), (total / 1024.0 / 1024 / 1024).ToString("0.0"), load);
        }
        catch (Exception ex)
        {
            PmStatusText.Text = Loc.F("ErrorPrefix", ex.Message);
        }
        finally
        {
            _procSampling = false;
            UpdateProcessButtons();
        }
    }

    private bool ProcessFilter(ProcessRow? r)
    {
        if (r == null) return false;
        var q = PmSearchBox?.Text.Trim() ?? "";
        if (q.Length == 0) return true;
        return r.Description.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
               r.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
               r.OwnerName.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
               r.Pid.ToString() == q;
    }

    private void PmSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        PmSearchPlaceholder.Visibility = PmSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _procView?.Refresh();
    }

    private void ProcessGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateProcessButtons();

    private void UpdateProcessButtons()
    {
        if (PmEndButton == null) return;
        var r = SelectedProcess;
        PmEndButton.IsEnabled = r != null && ProcessService.PolicyFor(r) != KillPolicy.Blocked;
        PmOpenButton.IsEnabled = r != null && r.Path != "";
        PmUninstallButton.IsEnabled = r?.Owner != null && !_busy;
    }

    private void ProcessMenu_Opened(object sender, RoutedEventArgs e)
    {
        var r = SelectedProcess;
        foreach (var item in ProcessMenu.Items.OfType<MenuItem>()) item.IsEnabled = r != null;
        PmMenuUninstall.IsEnabled = r?.Owner != null && !_busy;
    }

    // ── Actions ──

    private void PmEnd_Click(object sender, RoutedEventArgs e) => EndSelectedProcess(tree: false);
    private void PmEndTree_Click(object sender, RoutedEventArgs e) => EndSelectedProcess(tree: true);

    private void EndSelectedProcess(bool tree)
    {
        var r = SelectedProcess;
        if (r == null) return;

        switch (ProcessService.PolicyFor(r))
        {
            case KillPolicy.Blocked:
                MessageBox.Show(this, Loc.F("PmBlocked", r.Name), Loc.T("WarnTitle"), MessageBoxButton.OK, MessageBoxImage.Stop);
                return;
            case KillPolicy.Warn:
                if (AskWarning(Loc.F("PmWarn", r.Name)) != MessageBoxResult.Yes) return;
                break;
            default:
                if (tree && MessageBox.Show(this, Loc.F("PmTreeConfirm", r.Description), Loc.T("ConfirmTitle"),
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                break;
        }

        var error = ProcessService.End(r, tree);
        if (error != null)
            MessageBox.Show(this, Loc.F("PmEndFailed", r.Name, error), Loc.T("WarnTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        _ = SampleProcessesAsync();
    }

    private void PmOpenLocation_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectedProcess?.Path;
        if (string.IsNullOrEmpty(path) || !System.IO.File.Exists(path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private void PmUninstall_Click(object sender, RoutedEventArgs e)
    {
        var owner = SelectedProcess?.Owner;
        if (owner == null || _busy) return;

        // Use the current list entry (the list may have been reloaded since)
        var target = _all.FirstOrDefault(p => p.SubKeyName == owner.SubKeyName && p.Hive == owner.Hive && p.View == owner.View) ?? owner;
        ShowPage(NavPrograms);
        ProgramsGrid.SelectedItem = target;
        ProgramsGrid.ScrollIntoView(target);
        _ = RunUninstallAsync(new List<InstalledProgram> { target });
    }

    private void PmGoogle_Click(object sender, RoutedEventArgs e)
    {
        var r = SelectedProcess;
        if (r != null) SearchGoogle($"{r.Name}.exe {r.Description}".Trim());
    }

    private void PmCopyPath_Click(object sender, RoutedEventArgs e)
    {
        var r = SelectedProcess;
        if (r == null) return;
        try { Clipboard.SetText(r.Path != "" ? r.Path : r.Name); } catch { }
    }
}

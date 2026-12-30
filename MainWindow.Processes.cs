using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using UpRoot.Models;
using UpRoot.Services;

namespace UpRoot.Views;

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
        PmAnalyzeButton.IsEnabled = !_busy;
    }

    private void ProcessMenu_Opened(object sender, RoutedEventArgs e)
    {
        var r = SelectedProcess;
        foreach (var item in ProcessMenu.Items.OfType<MenuItem>()) item.IsEnabled = r != null;
        PmMenuUninstall.IsEnabled = r?.Owner != null && !_busy;
    }

    // ── Background analysis ──

    private async void PmAnalyze_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        PmAnalyzeButton.IsEnabled = false;
        var oldCursor = Cursor;
        Cursor = System.Windows.Input.Cursors.Wait;
        List<BackgroundFinding> findings;
        try
        {
            var programs = _all.ToList();
            var progress = new Progress<string>(t => PmStatusText.Text = t);
            findings = await Task.Run(() =>
                BackgroundAnalyzer.Analyze(ProcessService.BuildOwnerList(programs), progress));
        }
        catch (Exception ex)
        {
            PmStatusText.Text = Loc.F("ErrorPrefix", ex.Message);
            return;
        }
        finally
        {
            Cursor = oldCursor;
            PmAnalyzeButton.IsEnabled = true;
        }

        var win = new BackgroundWindow(findings, async prog =>
        {
            var programs = _all.ToList();
            return await Task.Run(() => BackgroundAnalyzer.Analyze(ProcessService.BuildOwnerList(programs), prog));
        }) { Owner = this };
        win.ShowDialog();
        if (win.RemoveRequests.Count > 0) await DeepRemoveManyAsync(win.RemoveRequests);
        _ = SampleProcessesAsync();
    }

    /// <summary>
    /// "Remove deeply" from the background analysis:
    ///  • program in the list → its normal (fingerprint + uninstaller + leftovers) removal
    ///  • program not in the list, in its own folder → forced uninstall of that folder
    ///  • exe directly in a shared/user folder (e.g. Downloads) → only the exe and its autostart entries
    /// </summary>
    /// <summary>
    /// Several programs from the background analysis: those in the program list go in one batch uninstall
    /// (one confirmation), the others one after another as below.
    /// </summary>
    private async Task DeepRemoveManyAsync(List<BackgroundFinding> list)
    {
        if (list.Count == 1) { await DeepRemoveAsync(list[0]); return; }

        foreach (var f in list) BackgroundWindow.EndAll(f);   // running processes would block the removal

        var owners = list.Where(f => f.Owner != null)
            .Select(f => _all.FirstOrDefault(p => p.SubKeyName == f.Owner!.SubKeyName && p.Hive == f.Owner.Hive && p.View == f.Owner.View) ?? f.Owner!)
            .Distinct()
            .ToList();
        if (owners.Count > 0)
        {
            ShowPage(NavPrograms);
            await RunUninstallAsync(owners);
        }
        foreach (var f in list.Where(f => f.Owner == null))
        {
            if (_busy) break;   // e.g. the user closed UpRoot's dialogs halfway; never overlap two removals
            await DeepRemoveAsync(f);
        }
    }

    private async Task DeepRemoveAsync(BackgroundFinding f)
    {
        BackgroundWindow.EndAll(f);   // running processes would block the removal

        if (f.Owner != null)
        {
            var target = _all.FirstOrDefault(p => p.SubKeyName == f.Owner.SubKeyName && p.Hive == f.Owner.Hive && p.View == f.Owner.View)
                         ?? f.Owner;
            ShowPage(NavPrograms);
            await RunUninstallAsync(new List<InstalledProgram> { target });
            return;
        }

        string folder;
        try { folder = SafetyGuard.Norm(System.IO.Path.GetDirectoryName(f.Path) ?? ""); } catch { folder = ""; }

        if (folder != "" && SafetyGuard.IsPathSafeToDelete(folder))
        {
            ShowPage(NavPrograms);
            await RunForcedAsync(new InstalledProgram
            {
                Name = f.Title, Publisher = f.Company, InstallLocation = folder, IsForced = true,
                Hive = Microsoft.Win32.RegistryHive.LocalMachine, View = Microsoft.Win32.RegistryView.Registry64
            });
            return;
        }

        // The exe sits in a folder that must not be removed — offer the file and its autostart entries only
        var items = new List<LeftoverItem>();
        if (SafetyGuard.IsPathSafeToDelete(f.Path) && System.IO.File.Exists(f.Path))
            items.Add(new LeftoverItem { Kind = LeftoverKind.File, Path = f.Path, Confidence = Confidence.High, Reason = Loc.T("BgR_Exe") });
        foreach (var s in f.Startup)
        {
            var item = s.Kind switch
            {
                StartupKind.RunKey => new LeftoverItem { Kind = LeftoverKind.StartupEntry, Path = s.Location, ValueName = s.ValueName, Confidence = Confidence.High, Reason = Loc.F("R_Startup", s.Command) },
                StartupKind.StartupFolder => new LeftoverItem { Kind = LeftoverKind.Shortcut, Path = s.Location, Confidence = Confidence.High, Reason = Loc.T("R_StartupFolder") },
                StartupKind.Task => new LeftoverItem { Kind = LeftoverKind.ScheduledTask, Path = s.Location, Confidence = Confidence.High, Reason = Loc.T("R_TaskRuns") },
                _ => new LeftoverItem { Kind = LeftoverKind.Service, Path = s.Location, Confidence = Confidence.High, Reason = Loc.F("R_Service", s.Command) }
            };
            items.Add(item);
        }
        foreach (var i in items) { i.ProgramName = f.Title; i.IsSelected = true; }
        ShowLeftovers(f.Title, items, false, new List<string>());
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

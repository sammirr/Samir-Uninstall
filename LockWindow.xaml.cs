using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>
/// "Who is locking this file?": lists the programs that keep a file / folder locked and frees it —
/// end the program, close just its handles to the file, delete now or at the next restart.
/// </summary>
public partial class LockWindow : Window
{
    private readonly string _target;
    private readonly bool _isFolder;
    private CancellationTokenSource _cts = new();
    private List<Locker> _lockers = new();
    private bool _working;   // scanning or acting
    private bool _acting;    // ending / unlocking / deleting: the window must not close in the middle

    /// <summary>True when the file / folder is gone (deleted here).</summary>
    public bool Deleted { get; private set; }

    /// <summary>A row of the list (display text for one locker).</summary>
    public sealed class Row
    {
        public required Locker L { get; init; }
        public required bool Folder { get; init; }
        public string Title => L.Name == "" ? "PID " + L.Pid : L.Name;
        public ImageSource? Icon => L.ExePath == "" ? null : IconHelper.GetFileIcon(L.ExePath);
        public string Detail
        {
            get
            {
                var why = L.Kind switch
                {
                    LockerKind.Critical => Loc.T("LkWhyCritical"),
                    LockerKind.RunningFromHere => Loc.T(Folder ? "LkWhyRunsFromFolder" : "LkWhyRunsFromFile"),
                    LockerKind.Explorer => Loc.T("LkWhyExplorer"),
                    _ when L.Handles.Count > 0 && Folder => Loc.F("LkWhyFolderFiles", L.Paths.Count),
                    _ when L.Handles.Count > 0 => Loc.T("LkWhyOpen"),
                    _ => Loc.T("LkWhyUses")
                };
                var parts = new List<string> { why };
                if (!string.IsNullOrEmpty(L.Service)) parts.Add(Loc.F("LkService", L.Service));
                parts.Add("PID " + L.Pid);
                return string.Join("  ·  ", parts);
            }
        }
        public string Tip => L.ExePath + (L.Paths.Count > 0 ? "\n" + string.Join("\n", L.Paths.Take(8)) : "");
        public string KillText => Loc.T(L.Kind == LockerKind.Service && !string.IsNullOrEmpty(L.Service) ? "LkStopService"
                                       : "LkEnd");
        public string UnlockText => Loc.T("LkUnlock");
        public Visibility KillVisibility => L.CanKill ? Visibility.Visible : Visibility.Collapsed;
        public Visibility UnlockVisibility => L.CanUnlock ? Visibility.Visible : Visibility.Collapsed;
    }

    public LockWindow(string target)
    {
        InitializeComponent();
        _target = Path.GetFullPath(target).TrimEnd('\\');
        _isFolder = Directory.Exists(_target);
        PathText.Text = _target;
        PathText.ToolTip = _target;
        Loaded += async (_, _) => await ScanAsync();
        Closing += (_, e) => { if (_acting) e.Cancel = true; else _cts.Cancel(); };
    }

    // ───────────────────────── Scan ─────────────────────────

    private async Task ScanAsync()
    {
        if (!File.Exists(_target) && !Directory.Exists(_target))
        {
            Deleted = true;
            ShowList(new List<Locker>(), Loc.T("LkGone"));
            return;
        }

        _cts.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetWorking(true, acting: false);
        try
        {
            var progress = new Progress<string>(t => StatusText.Text = t);
            var found = await Task.Run(() => LockService.Find(_target, progress, ct), ct);
            ShowList(found, null);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Error("Lock scan: " + ex);
            StatusText.Text = Loc.F("ErrorPrefix", ex.Message);
        }
        finally { SetWorking(false); }
    }

    private void ShowList(List<Locker> lockers, string? emptyText)
    {
        _lockers = lockers;
        LockerList.ItemsSource = lockers.Select(l => new Row { L = l, Folder = _isFolder }).ToList();
        bool none = lockers.Count == 0;
        EmptyText.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = emptyText ?? Loc.T("LkNone");
        StatusText.Text = none ? "" : Loc.F("LkFound", lockers.Count);
        UpdateButtons();
    }

    private void SetWorking(bool on, bool acting = true)
    {
        _working = on;
        _acting = on && acting;
        Busy.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        LockerList.IsEnabled = !on;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool exists = !Deleted;
        RescanButton.IsEnabled = !_working;
        RestartButton.IsEnabled = !_working && exists;
        UnlockAllButton.IsEnabled = !_working && _lockers.Any(l => l.CanUnlock || l.CanKill);
        DeleteButton.IsEnabled = !_working && exists;
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    // ───────────────────────── One program ─────────────────────────

    private static Locker? LockerOf(object sender) => (sender as FrameworkElement)?.DataContext is Row r ? r.L : null;

    private async void Kill_Click(object sender, RoutedEventArgs e)
    {
        if (LockerOf(sender) is not { } l || _working) return;
        var text = l.Warned ? Loc.F("LkEndWarnSystem", l.Name) : Loc.F("LkEndConfirm", l.Name);
        if (MessageBox.Show(this, text, Loc.T("ConfirmTitle"), MessageBoxButton.YesNo,
                l.Warned ? MessageBoxImage.Warning : MessageBoxImage.Question,
                l.Warned ? MessageBoxResult.No : MessageBoxResult.Yes) != MessageBoxResult.Yes) return;

        SetWorking(true);
        string? error;
        try { error = await Task.Run(() => LockService.End(l)); }
        finally { SetWorking(false); }
        if (error != null) MessageBox.Show(this, Loc.F("LkEndFailed", l.Name, error), Loc.T("WarnTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        await ScanAsync();
    }

    private async void UnlockOne_Click(object sender, RoutedEventArgs e)
    {
        if (LockerOf(sender) is not { } l || _working) return;
        if (!ConfirmUnlock(new[] { l })) return;
        await UnlockAsync(new List<Locker> { l });
        await ScanAsync();
    }

    /// <summary>Closing a program's handles: it keeps running, but unsaved work in that file may be lost.</summary>
    private bool ConfirmUnlock(IEnumerable<Locker> list)
    {
        var names = string.Join("\n", list.Select(l => "• " + l.Name));
        bool warned = list.Any(l => l.Warned);
        return MessageBox.Show(this, Loc.F("LkUnlockConfirm", names) + (warned ? Loc.T("LkUnlockWarnSystem") : ""),
                   Loc.T("ConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private async Task<int> UnlockAsync(List<Locker> list)
    {
        SetWorking(true);
        try
        {
            int closed = 0;
            foreach (var l in list)
            {
                StatusText.Text = Loc.F("LkUnlocking", l.Name);
                closed += await Task.Run(() => LockService.Unlock(l, _target));
            }
            return closed;
        }
        finally { SetWorking(false); }
    }

    // ───────────────────────── Everything ─────────────────────────

    private async void UnlockAll_Click(object sender, RoutedEventArgs e) => await FreeAsync(delete: false);
    private async void UnlockDelete_Click(object sender, RoutedEventArgs e) => await FreeAsync(delete: true);

    /// <summary>
    /// Frees the target: closes handles where that is enough, then (asked) ends the programs that still hold it
    /// (a running exe / loaded DLL can't be unlocked otherwise). With <paramref name="delete"/>, sends it to the Recycle Bin.
    /// </summary>
    private async Task FreeAsync(bool delete)
    {
        if (_working) return;
        if (delete && MessageBox.Show(this, Loc.F("LkDeleteConfirm", _target), Loc.T("ConfirmTitle"), MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        // 1) Close handles
        var unlockable = _lockers.Where(l => l.CanUnlock).ToList();
        if (unlockable.Count > 0)
        {
            if (!ConfirmUnlock(unlockable)) return;
            await UnlockAsync(unlockable);
        }
        await ScanAsync();

        // 2) Programs that still hold it: only ending them helps
        var stillThere = _lockers.Where(l => l.CanKill).ToList();
        if (stillThere.Count > 0)
        {
            var names = string.Join("\n", stillThere.Select(l => "• " + l.Name));
            if (MessageBox.Show(this, Loc.F("LkStillHeld", names), Loc.T("ConfirmTitle"), MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                SetWorking(true);
                var errors = new List<string>();
                try
                {
                    foreach (var l in stillThere)
                    {
                        StatusText.Text = Loc.F("LkEnding", l.Name);
                        var err = await Task.Run(() => LockService.End(l));
                        if (err != null) errors.Add($"{l.Name}: {err}");
                    }
                }
                finally { SetWorking(false); }
                if (errors.Count > 0)
                    MessageBox.Show(this, string.Join("\n", errors), Loc.T("WarnTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                await ScanAsync();
            }
        }

        if (!delete)
        {
            if (_lockers.Count == 0) StatusText.Text = Loc.T("LkFreed");
            else if (_lockers.Any(l => l.Kind == LockerKind.Critical)) StatusText.Text = Loc.T("LkCriticalLeft");
            return;
        }

        // 3) Delete
        if (_lockers.Any(l => l.Kind == LockerKind.Critical) || _lockers.Count > 0)
        {
            // Still locked: offer the restart way
            if (MessageBox.Show(this, Loc.T("LkStillLockedRestart"), Loc.T("ConfirmTitle"), MessageBoxButton.YesNo,
                    MessageBoxImage.Question) == MessageBoxResult.Yes)
                ScheduleAtRestart();
            return;
        }

        SetWorking(true);
        string? error;
        try { error = await Task.Run(() => LockService.Delete(_target)); }
        finally { SetWorking(false); }

        if (error == null && !File.Exists(_target) && !Directory.Exists(_target))
        {
            Deleted = true;
            SoundService.Play(SoundKind.Done);
            ShowList(new List<Locker>(), Loc.T("LkDeleted"));
        }
        else
        {
            if (MessageBox.Show(this, Loc.F("LkDeleteFailed", error ?? Loc.T("LkStillExists")), Loc.T("WarnTitle"),
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                ScheduleAtRestart();
            await ScanAsync();
        }
    }

    private void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (_working) return;
        if (MessageBox.Show(this, Loc.F("LkRestartConfirm", _target), Loc.T("ConfirmTitle"), MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        ScheduleAtRestart();
    }

    private void ScheduleAtRestart()
    {
        var error = LockService.DeleteAtRestart(_target);
        if (error == null) StatusText.Text = Loc.T("LkScheduled");
        else MessageBox.Show(this, error, Loc.T("WarnTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}

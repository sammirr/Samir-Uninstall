using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using UpRoot.Models;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>
/// Requests from outside the window: a second start of UpRoot, and "Remove with UpRoot" from the
/// Explorer right-click menu (a program, its shortcut, or a folder).
/// </summary>
public partial class MainWindow
{
    /// <summary>Set by App when this window was started from the right-click menu.</summary>
    public string? PendingUninstallPath { get; set; }

    /// <summary>The first program list is loaded and the start-up request (if any) was taken.</summary>
    private bool _startupDone;
    /// <summary>A right-click request is being handled (its own dialogs are open).</summary>
    private bool _requestRunning;

    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hWnd);

    /// <summary>
    /// A dialog of this window is open (a confirmation, the forced-uninstall window, a message box …).
    /// Requests arrive through the pipe while such a dialog runs its own message loop, so they would start a
    /// second uninstall in the middle of the first one.
    /// </summary>
    private bool DialogOpen()
    {
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) return true;
        var hwnd = new WindowInteropHelper(this).Handle;
        return hwnd != IntPtr.Zero && !IsWindowEnabled(hwnd);   // also Win32 message boxes disable their owner
    }

    private static bool SameDir(string a, string b)
    {
        try { return SafetyGuard.Norm(a).Equals(SafetyGuard.Norm(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    public async void HandleRequest(string command, string argument)
    {
        try
        {
            // Still starting (splash, first program list): the request runs as soon as the list is loaded
            if (!IsLoaded || !_startupDone)
            {
                if (command == SingleInstance.UninstallPath && argument != "") PendingUninstallPath = argument;
                return;
            }
            BringToFront();
            if (command == SingleInstance.UninstallPath && argument != "")
            {
                if (_busy || _storeBusy || _requestRunning || DialogOpen())
                {
                    // Shown over whatever window of UpRoot is in front (a dialog may be open)
                    var front = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? this;
                    MessageBox.Show(front, Loc.T("CtxBusy"), "UpRoot", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                _requestRunning = true;
                try { await UninstallFromPathAsync(argument); }
                finally { _requestRunning = false; }
            }
        }
        catch (Exception ex) { Logger.Error("Request: " + ex); }
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // Windows doesn't let a background process take the focus; a moment on top makes the window seen
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>
    /// What program does this file / shortcut / folder belong to? Installed program → its normal uninstall
    /// (confirmation, uninstaller, leftovers). Otherwise a program folder that is safe to remove → forced uninstall
    /// (the window is filled in, the user confirms). Windows and protected folders: only a message.
    /// </summary>
    public async Task UninstallFromPathAsync(string path)
    {
        if (_busy) return;
        var resolved = ResolveTarget(path);
        if (resolved.error != null)
        {
            MessageBox.Show(this, resolved.error, "UpRoot", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var full = resolved.path!;

        // Files: only programs (the shortcut was already turned into its target)
        if (File.Exists(full) && !full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, Loc.T("CtxNotProgramFile"), "UpRoot", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_all.Count == 0) await LoadProgramsAsync();
        var programs = _all.ToList();
        var owners = await Task.Run(() => ProcessService.BuildOwnerList(programs));   // longest folder first
        var owner = FindOwnerOf(full, owners);

        ShowPage(NavPrograms);
        if (owner != null)
        {
            // Deeper than the program's own folder (e.g. a game folder inside Steam): say clearly what will go
            var dir = owners.First(o => ReferenceEquals(o.program, owner)).dir;
            bool deeper = !SameDir(full, dir) && !(File.Exists(full) && SameDir(Path.GetDirectoryName(full) ?? "", dir));
            if (deeper && MessageBox.Show(this, Loc.F("CtxInsideProgram", owner.Name, full), "UpRoot", MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            SearchBox.Text = "";
            ProgramsGrid.SelectedItem = owner;
            ProgramsGrid.ScrollIntoView(owner);
            await RunUninstallAsync(new List<InstalledProgram> { owner });
            return;
        }

        if (full.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, Loc.T("CtxStoreApp"), "UpRoot", MessageBoxButton.OK, MessageBoxImage.Information);
            ShowPage(NavStore);
            return;
        }

        // Not in the list: its folder (a folder, or the folder of the exe) — only if that folder may be removed
        bool isDir = Directory.Exists(full);
        var folder = isDir ? full : Path.GetDirectoryName(full) ?? "";
        if (folder == "" || !SafetyGuard.IsPathSafeToDelete(folder) || !HasExe(folder))
        {
            MessageBox.Show(this, Loc.F("CtxNotProgram", full), "UpRoot", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new ForcedWindow(_all) { Owner = this };
        dlg.Prefill(folder, isDir ? null : full);
        if (dlg.ShowDialog() != true) return;
        if (dlg.MatchedProgram != null) await RunUninstallAsync(new List<InstalledProgram> { dlg.MatchedProgram });
        else if (dlg.Result != null) await RunForcedAsync(dlg.Result);
    }

    private static bool HasExe(string folder)
    {
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
                                                AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = 4 };
            return Directory.EnumerateFiles(folder, "*.exe", opts).Any();
        }
        catch { return false; }
    }

    /// <summary>A shortcut becomes its target; the path must exist. (path, null) or (null, message).</summary>
    public static (string? path, string? error) ResolveTarget(string path)
    {
        try
        {
            path = path.Trim().Trim('"');
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            {
                var target = ShortcutHelper.GetTarget(path);
                if (string.IsNullOrWhiteSpace(target)) return (null, Loc.T("CtxNoTarget"));
                path = target;
            }
            var full = Path.GetFullPath(path).TrimEnd('\\');
            if (!File.Exists(full) && !Directory.Exists(full)) return (null, Loc.F("CtxMissing", full));
            return (full, null);
        }
        catch (Exception ex) { return (null, Loc.F("ErrorPrefix", ex.Message)); }
    }

    /// <summary>The installed program whose folder holds the path (most specific folder wins), or null.</summary>
    public static InstalledProgram? FindOwnerOf(string full, List<(string dir, InstalledProgram program)> ownersLongestFirst)
    {
        string norm;
        try { norm = SafetyGuard.Norm(full); } catch { return null; }
        foreach (var (dir, program) in ownersLongestFirst)
        {
            // A shared root (e.g. "C:\Program Files") is never a program's own folder
            if (!SafetyGuard.IsPathSafeToDelete(dir)) continue;
            if (SafetyGuard.IsSameOrInside(norm, SafetyGuard.Norm(dir))) return program;
        }
        return null;
    }
}

using System.Diagnostics;
using System.IO;

namespace UpRoot.Services;

/// <summary>
/// Background automatic tracking (runs in the "--monitor" process).
///
///  1) Every ~0.7 s new processes are checked with <see cref="InstallerDetector"/>.
///  2) When an installer starts, it is SUSPENDED for a moment while a "before" snapshot is taken,
///     then resumed — so nothing it writes is missed.
///  3) The session lasts while the installer, its Temp helpers or a Windows Installer (MSI) transaction run.
///  4) After 10 quiet seconds an "after" snapshot is taken; if a new program was registered in Windows,
///     the difference is saved as a trace (same format as a manual traced install).
///  5) Root guard ("cut the root" list): new processes that belong to a removed program — matched by name AND
///     digital signature — are stopped, and a program of the list that gets registered again is reported.
///  Tracking (1-4) follows the "Automatic tracking" setting; the guard (5) works whenever the list is not empty.
/// </summary>
public sealed class InstallMonitor : IDisposable
{
    public const string ManualTraceMutex = @"Global\UpRoot.ManualTrace";

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan QuietToFinish = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaxSuspend = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MaxSession = TimeSpan.FromHours(3);

    private readonly HashSet<int> _known = new();
    private readonly List<string> _excluded = InstallerDetector.DefaultExcludedFolders();
    private readonly string _temp = Path.GetTempPath();
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    // Current session
    private TraceService.Snapshot? _before;
    private string _installerPath = "";
    private DateTime _sessionStart;
    private DateTime _lastActivity;
    private readonly HashSet<int> _members = new();

    // Settings / guard list, refreshed every few seconds
    private bool _track = true;
    private List<GuardEntry> _guard = new();
    private DateTime _guardStamp = DateTime.MinValue;
    private DateTime _nextRefresh = DateTime.MinValue;
    private DateTime _nextKeyCheck = DateTime.MinValue;
    private HashSet<string>? _uninstallKeys;
    private readonly Dictionary<string, DateTime> _lastNotify = new();
    private static readonly System.Text.RegularExpressions.Regex SetupWord =
        new(@"setup|install", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private volatile bool _paused;
    public bool Paused { get => _paused; set => _paused = value; }
    public bool InSession => _before != null;

    /// <summary>Raised on a background thread: (title, text).</summary>
    public event Action<string, string>? Notify;

    public void Start()
    {
        // Processes that already run are not new installers
        foreach (var p in Process.GetProcesses())
            using (p) _known.Add(p.Id);

        RefreshConfig(force: true);
        _uninstallKeys = ReadUninstallKeys().Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        _loop = Task.Run(LoopAsync);
        Logger.Info("Install monitor started");
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { Tick(); }
            catch (Exception ex) { Logger.Error("Monitor tick: " + ex.Message); }
            try { await Task.Delay(PollInterval, _cts.Token); } catch { break; }
        }
    }

    /// <summary>True when there is nothing to do (tracking off and the guard list empty).</summary>
    // While an uninstall has the guard suspended, the monitor must stay: the entries come back afterwards
    public bool Idle => !_track && _guard.Count == 0 && !InSession && !_suspended;
    private bool _suspended;

    /// <summary>Raised when the monitor has nothing left to do.</summary>
    public event Action? NothingToDo;

    private void RefreshConfig(bool force = false)
    {
        if (!force && DateTime.Now < _nextRefresh) return;
        _nextRefresh = DateTime.Now.AddSeconds(3);
        try { _track = AppSettings.Load().AutoTrack; } catch { }
        try
        {
            // Entries suspended by an UpRoot that crashed or was closed mid-uninstall come back here
            RootGuard.RecoverSuspended();
            _suspended = RootGuard.HasSuspended;
        }
        catch { }
        try
        {
            var stamp = File.Exists(RootGuard.GuardFile) ? File.GetLastWriteTimeUtc(RootGuard.GuardFile) : DateTime.MinValue;
            if (force || stamp != _guardStamp)
            {
                _guardStamp = stamp;
                _guard = RootGuard.Load();
            }
        }
        catch { }
        if (Idle) NothingToDo?.Invoke();
    }

    private void Tick()
    {
        RefreshConfig();

        // Only PIDs are compared each tick (cheap); exited PIDs are forgotten so a reused PID counts as new
        var alive = new HashSet<int>();
        var newOnes = new List<Process>();

        foreach (var p in Process.GetProcesses())
        {
            alive.Add(p.Id);
            if (_known.Add(p.Id)) newOnes.Add(p);
            else p.Dispose();
        }
        _known.IntersectWith(alive);

        foreach (var p in newOnes)
        {
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                var facts = GetFacts(p);
                if (facts == null) continue;

                if (_guard.Count > 0 && GuardBlocks(p, facts)) continue;
                if (!_track && !InSession) continue;

                if (InSession)
                {
                    if (InstallerDetector.IsInstaller(facts, _excluded, _temp) || InstallerDetector.IsSessionHelper(facts, _temp))
                    {
                        _members.Add(p.Id);
                        _lastActivity = DateTime.Now;
                    }
                }
                else if (!Paused && !ManualTraceRunning() && InstallerDetector.IsInstaller(facts, _excluded, _temp))
                {
                    BeginSession(p.Id, facts.Path);
                }
            }
        }

        if (InSession) CheckSessionEnd();
        if (_guard.Count > 0) CheckReinstalledPrograms();
    }

    // ───────────────────────── Root guard ─────────────────────────

    /// <summary>Stops a new process that belongs to a program on the "cut the root" list. True if it was stopped.</summary>
    private bool GuardBlocks(Process p, ProcessFacts f)
    {
        if (RootGuard.IsWindowsFile(f.Path) && !IsMsiexec(f.Path)) return false;
        var self = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(self) && f.Path.Equals(self, StringComparison.OrdinalIgnoreCase)) return false;

        var text = string.Join(' ', Path.GetFileName(f.Path), f.OriginalFileName, f.ProductName, f.Description,
                               IsMsiexec(f.Path) ? f.CommandLine : null);

        // Cheap name pre-check before the (slower) signature check
        var tokens = RootGuard.Tokens(text);
        var candidates = _guard.Where(e =>
        {
            var kw = RootGuard.PlainTokens(e.Keyword);
            return kw.Count > 0 && (kw.Count > 1 || tokens.Any(t => t.StartsWith(kw[0], StringComparison.Ordinal)));
        }).ToList();
        if (candidates.Count == 0) return false;

        bool msi = IsMsiexec(f.Path);
        bool installerLike = msi || InstallerDetector.IsInstaller(f, Array.Empty<string>(), _temp) ||
                             SetupWord.IsMatch(Path.GetFileName(f.Path));
        // For msiexec the package in its command line counts, not Microsoft's signature on msiexec.exe
        var signer = msi ? "" : SignerCache.Get(f.Path);
        var candidate = new GuardCandidate(text, msi ? "" : f.Company ?? "", signer, installerLike);

        var entry = RootGuard.FindMatch(candidates, candidate);
        if (entry == null) return false;

        // Never stop an uninstaller — removing a program that came back must always work
        var cmdLine = msi ? f.CommandLine : NativeProcess.GetCommandLine(p.Id);
        if (RootGuard.LooksLikeUninstaller(Path.GetFileName(f.Path), cmdLine))
        {
            Logger.Info($"Guard: let uninstaller run: {f.Path}");
            return false;
        }

        try
        {
            NativeProcess.Suspend(p.Id);
            p.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            Logger.Error($"Guard: could not stop {f.Path}: {ex.Message}");
            return false;
        }

        Logger.Info($"Guard: stopped {f.Path} (entry '{entry.Name}')");
        RootGuard.LogEvent(entry, "blocked", Path.GetFileName(f.Path));
        NotifyOnce(entry, Loc.F("GuardBlocked", entry.Name, Path.GetFileName(f.Path)));
        return true;
    }

    /// <summary>Every ~5 s: a program of the list that got registered again (e.g. by an MSI package) is reported.</summary>
    private void CheckReinstalledPrograms()
    {
        if (DateTime.Now < _nextKeyCheck) return;
        _nextKeyCheck = DateTime.Now.AddSeconds(5);

        var now = ReadUninstallKeys();
        var known = _uninstallKeys ??= now.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, info) in now)
        {
            if (known.Contains(key)) continue;
            var candidate = new GuardCandidate(info.name, info.publisher, "", InstallerLike: true);
            var entry = RootGuard.FindMatch(_guard, candidate);
            if (entry == null) continue;
            Logger.Info($"Guard: '{info.name}' was registered again ({key})");
            RootGuard.LogEvent(entry, "reinstalled", info.name);
            NotifyOnce(entry, Loc.F("GuardReinstalled", info.name), force: true);
        }
        _uninstallKeys = now.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void NotifyOnce(GuardEntry e, string text, bool force = false)
    {
        if (!force && _lastNotify.TryGetValue(e.Id, out var last) && DateTime.Now - last < TimeSpan.FromMinutes(1)) return;
        _lastNotify[e.Id] = DateTime.Now;
        Notify?.Invoke(Loc.T("MonTitle"), text);
    }

    private static bool IsMsiexec(string path) =>
        Path.GetFileName(path).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>All uninstall entries: key path → (display name, publisher).</summary>
    private static Dictionary<string, (string name, string publisher)> ReadUninstallKeys()
    {
        var map = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view, label) in new[]
                 {
                     (Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64, "HKLM64"),
                     (Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry32, "HKLM32"),
                     (Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Registry64, "HKCU")
                 })
        {
            try
            {
                using var b = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, view);
                using var u = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (u == null) continue;
                foreach (var sub in u.GetSubKeyNames())
                {
                    try
                    {
                        using var k = u.OpenSubKey(sub);
                        var name = (k?.GetValue("DisplayName") as string ?? "").Trim();
                        if (name == "") continue;
                        map[label + "\\" + sub] = (name, (k?.GetValue("Publisher") as string ?? "").Trim());
                    }
                    catch { }
                }
            }
            catch { }
        }
        return map;
    }

    // ───────────────────────── Session ─────────────────────────

    private void BeginSession(int pid, string path)
    {
        _installerPath = path;
        _members.Clear();
        _members.Add(pid);
        var name = Path.GetFileName(path);
        Logger.Info($"Auto-trace: installer detected {path} (PID {pid})");
        Notify?.Invoke(Loc.T("MonTitle"), Loc.F("MonPreparing", name));

        // Freeze the installer while the "before" picture is taken; it is resumed exactly once —
        // after the snapshot, or by the safety timer if the snapshot takes too long.
        bool suspended = NativeProcess.Suspend(pid);
        int resumed = 0;
        void ResumeOnce()
        {
            if (suspended && Interlocked.Exchange(ref resumed, 1) == 0) NativeProcess.Resume(pid);
        }
        using var safety = new Timer(_ => ResumeOnce(), null, MaxSuspend, Timeout.InfiniteTimeSpan);
        try
        {
            _before = TraceService.Take();
        }
        catch (Exception ex)
        {
            Logger.Error("Auto-trace snapshot failed: " + ex.Message);
            _before = null;
        }
        finally
        {
            ResumeOnce();
        }

        if (_before == null)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            return;
        }
        _sessionStart = DateTime.Now;
        _lastActivity = DateTime.Now;
        Notify?.Invoke(Loc.T("MonTitle"), Loc.F("MonTracking", name));
    }

    private void CheckSessionEnd()
    {
        // Still busy: a member process runs, or Windows Installer executes a transaction
        _members.RemoveWhere(pid => !IsAlive(pid));
        if (_members.Count > 0 || MsiBusy()) _lastActivity = DateTime.Now;

        bool quiet = DateTime.Now - _lastActivity >= QuietToFinish;
        bool tooLong = DateTime.Now - _sessionStart >= MaxSession;
        if (quiet || tooLong) FinishSession();
    }

    private void FinishSession()
    {
        var before = _before!;
        var installer = _installerPath;
        _before = null;
        _members.Clear();

        try
        {
            var after = TraceService.Take();
            var rec = TraceService.Diff(before, after, installer);
            if (rec.UninstallKeys.Count == 0)
            {
                Logger.Info($"Auto-trace: {installer} registered no program — nothing saved");
                return;
            }
            rec.Auto = true;
            TraceService.Save(rec);
            Notify?.Invoke(Loc.T("MonTitle"), Loc.F("MonRecorded", rec.Name));
        }
        catch (Exception ex)
        {
            Logger.Error("Auto-trace failed: " + ex.Message);
        }
        finally
        {
            // Snapshots can be large — give the memory back right away (this process stays in the background)
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        }
    }

    // ───────────────────────── Helpers ─────────────────────────

    private static ProcessFacts? GetFacts(Process p)
    {
        string? path;
        try { path = ProcessHelper.GetPath(p); } catch { return null; }
        if (string.IsNullOrEmpty(path)) return null;

        string? desc = null, product = null, comments = null, original = null, company = null;
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(path);
            desc = vi.FileDescription; product = vi.ProductName; comments = vi.Comments; original = vi.OriginalFilename;
            company = vi.CompanyName;
        }
        catch { }

        string? cmd = null;
        if (Path.GetFileName(path).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
            cmd = NativeProcess.GetCommandLine(p.Id);

        bool signature = !Path.GetFileName(path).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) &&
                         path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                         PeInspector.IsInstallerBinary(path);

        return new ProcessFacts(path, cmd, desc, product, comments, original, signature, company);
    }

    private static bool IsAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    /// <summary>Windows Installer holds this mutex while it installs something.</summary>
    private static bool MsiBusy()
    {
        try
        {
            if (Mutex.TryOpenExisting(@"Global\_MSIExecute", out var m)) { m.Dispose(); return true; }
        }
        catch (UnauthorizedAccessException) { return true; }   // exists but not accessible
        catch { }
        return false;
    }

    private static bool ManualTraceRunning()
    {
        try
        {
            if (Mutex.TryOpenExisting(ManualTraceMutex, out var m)) { m.Dispose(); return true; }
        }
        catch (UnauthorizedAccessException) { return true; }
        catch { }
        return false;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(3000); } catch { }
        _cts.Dispose();
    }
}

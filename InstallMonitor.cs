using System.Diagnostics;
using System.IO;

namespace SamirUninstaller.Services;

/// <summary>
/// Background automatic tracking (runs in the "--monitor" process).
///
///  1) Every ~0.7 s new processes are checked with <see cref="InstallerDetector"/>.
///  2) When an installer starts, it is SUSPENDED for a moment while a "before" snapshot is taken,
///     then resumed — so nothing it writes is missed.
///  3) The session lasts while the installer, its Temp helpers or a Windows Installer (MSI) transaction run.
///  4) After 10 quiet seconds an "after" snapshot is taken; if a new program was registered in Windows,
///     the difference is saved as a trace (same format as a manual traced install).
/// </summary>
public sealed class InstallMonitor : IDisposable
{
    public const string ManualTraceMutex = @"Global\SamirUninstaller.ManualTrace";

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

    private void Tick()
    {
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

        string? desc = null, product = null, comments = null, original = null;
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(path);
            desc = vi.FileDescription; product = vi.ProductName; comments = vi.Comments; original = vi.OriginalFilename;
        }
        catch { }

        string? cmd = null;
        if (Path.GetFileName(path).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
            cmd = NativeProcess.GetCommandLine(p.Id);

        bool signature = !Path.GetFileName(path).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) &&
                         path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                         PeInspector.IsInstallerBinary(path);

        return new ProcessFacts(path, cmd, desc, product, comments, original, signature);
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

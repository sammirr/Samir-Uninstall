using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace UpRoot.Services;

public enum LockerKind { App, Service, Explorer, Critical, RunningFromHere }

/// <summary>A process that keeps the file / folder locked.</summary>
public sealed class Locker
{
    public int Pid { get; init; }
    public DateTime? StartTime { get; init; }
    public string Name { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string? Service { get; set; }
    public LockerKind Kind { get; set; }
    /// <summary>Handle values (in that process) that point at the target.</summary>
    public List<ulong> Handles { get; } = new();
    /// <summary>The locked paths (a file of the folder, or the folder itself).</summary>
    public HashSet<string> Paths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool FoundByRestartManager { get; set; }
    /// <summary>A Windows process that may be ended / unlocked only after a warning.</summary>
    public bool Warned { get; set; }

    /// <summary>A shared host process (svchost …) without a known service: ending it would stop other services too.</summary>
    public bool NoKill { get; set; }

    public bool CanKill => Kind != LockerKind.Critical && !NoKill;
    /// <summary>Handles can be closed (a running exe / loaded DLL is not a handle: only closing the program helps).</summary>
    public bool CanUnlock => Kind != LockerKind.Critical && Handles.Count > 0;
}

/// <summary>
/// "Who is locking this file?" and unlocking it.
///  1. Windows Restart Manager (the official API Windows Installer uses) names the programs using the files;
///  2. a scan of every open file handle in the system finds the exact handles (also folder handles, which the
///     Restart Manager doesn't report) — each handle is queried on a worker thread with a time limit, because a
///     few kinds of handles (synchronous pipes) can block any query forever;
///  3. programs running from the folder (their exe or DLLs are mapped, not opened as handles).
/// Unlocking closes those handles inside the other program (DuplicateHandle + DUPLICATE_CLOSE_SOURCE) after
/// checking again that each handle still points at the target.
/// </summary>
public static class LockService
{
    public const int MaxFolderFiles = 2000;   // files of a folder given to the Restart Manager

    // ───────────────────────── Find ─────────────────────────

    public static List<Locker> Find(string target, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        target = Path.GetFullPath(target).TrimEnd('\\');
        bool isFolder = Directory.Exists(target);
        var forms = TargetForms(target);
        var byPid = new Dictionary<int, Locker>();

        Locker Get(int pid)
        {
            if (byPid.TryGetValue(pid, out var l)) return l;
            l = Describe(pid);
            byPid[pid] = l;
            return l;
        }

        // 1) Restart Manager
        progress?.Report(Loc.T("LkStepRm"));
        try
        {
            foreach (var info in RestartManagerList(isFolder ? FolderFiles(target) : new List<string> { target }))
            {
                var l = Get(info.pid);
                l.FoundByRestartManager = true;
                if (!string.IsNullOrWhiteSpace(info.appName) && l.Name == "") l.Name = info.appName;
                if (!string.IsNullOrWhiteSpace(info.service)) { l.Service = info.service; if (l.Kind == LockerKind.App) l.Kind = LockerKind.Service; }
                if (info.type == RM_APP_TYPE.RmCritical) l.Kind = LockerKind.Critical;
                if (info.type == RM_APP_TYPE.RmExplorer && l.Kind != LockerKind.Critical) l.Kind = LockerKind.Explorer;
            }
        }
        catch (Exception ex) { Logger.Error("Restart Manager: " + ex.Message); }

        ct.ThrowIfCancellationRequested();

        // 2) Every open file handle
        progress?.Report(Loc.T("LkStepHandles"));
        try
        {
            foreach (var (pid, handle, path) in ScanHandles(forms, isFolder, ct))
            {
                var l = Get(pid);
                l.Handles.Add(handle);
                l.Paths.Add(path);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { Logger.Error("Handle scan: " + ex.Message); }

        // 3) Programs running from the file / folder
        progress?.Report(Loc.T("LkStepRunning"));
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id <= 4 || p.Id == Environment.ProcessId) continue;
                string? exe;
                try { exe = ProcessHelper.GetPath(p); } catch { continue; }
                if (exe == null || !LockMath.LocksAny(exe, forms, isFolder)) continue;
                var l = Get(p.Id);
                l.Paths.Add(exe);
                if (l.Handles.Count == 0 && l.Kind == LockerKind.App) l.Kind = LockerKind.RunningFromHere;
            }
        }

        // Our own process (e.g. its working folder) is never listed
        byPid.Remove(Environment.ProcessId);
        foreach (var l in byPid.Values)
        {
            var policy = ProcessService.PolicyForName(l.Pid, Path.GetFileNameWithoutExtension(l.ExePath));
            if (l.Pid <= 4 || policy == KillPolicy.Blocked) l.Kind = LockerKind.Critical;
            else if (policy == KillPolicy.Warn && l.Kind != LockerKind.Service) l.NoKill = true;   // svchost, explorer, dwm …: unlock only
            l.Warned = policy == KillPolicy.Warn;
        }

        return byPid.Values
            .OrderBy(l => l.Kind == LockerKind.Critical)
            .ThenBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static Locker Describe(int pid)
    {
        var l = new Locker { Pid = pid, Name = pid == 4 ? "Windows (System)" : "" , StartTime = StartTimeOf(pid) };
        try
        {
            using var p = Process.GetProcessById(pid);
            l.ExePath = ProcessHelper.GetPath(p) ?? "";
            string desc = "";
            try { if (l.ExePath != "") desc = FileVersionInfo.GetVersionInfo(l.ExePath).FileDescription?.Trim() ?? ""; } catch { }
            l.Name = desc != "" ? desc : p.ProcessName;
            if (p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) l.Kind = LockerKind.Explorer;
        }
        catch { if (l.Name == "") l.Name = "PID " + pid; }
        return l;
    }

    private static DateTime? StartTimeOf(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.StartTime; } catch { return null; }
    }

    /// <summary>Same process as when it was found (PIDs are reused).</summary>
    private static bool SameProcess(Process p, Locker l)
    {
        try { return l.StartTime == null || p.StartTime == l.StartTime; } catch { return false; }
    }

    private static List<string> FolderFiles(string folder)
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try { return Directory.EnumerateFiles(folder, "*", opts).Take(MaxFolderFiles).ToList(); }
        catch { return new List<string>(); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

    private const uint FILE_SHARE_ALL = 0x7, OPEN_EXISTING = 3, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private static readonly IntPtr INVALID_HANDLE = new(-1);

    /// <summary>
    /// The target as given and as Windows reports it for open handles (GetFinalPathNameByHandle): a mapped or
    /// SUBST drive, a junction or an 8.3 short name is spelled differently there. Opened with no access rights,
    /// which works even while another program holds the file exclusively.
    /// </summary>
    public static IReadOnlyList<string> TargetForms(string target)
    {
        var forms = new List<string> { target };
        try
        {
            IntPtr h = CreateFile(@"\\?\" + (target.StartsWith(@"\\", StringComparison.Ordinal) ? "UNC" + target[1..] : target),
                0, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (h != INVALID_HANDLE && h != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(1024);
                    uint n = GetFinalPathNameByHandle(h, sb, (uint)sb.Capacity, 0);
                    if (n > 0 && n < sb.Capacity)
                    {
                        var final = LockMath.CleanFinalPath(sb.ToString()).TrimEnd('\\');
                        if (!final.Equals(target, StringComparison.OrdinalIgnoreCase)) forms.Add(final);
                    }
                }
                finally { CloseHandle(h); }
            }
        }
        catch (Exception ex) { Logger.Error("Lock target path: " + ex.Message); }
        return forms;
    }

    // ───────────────────────── Restart Manager ─────────────────────────

    private enum RM_APP_TYPE { RmUnknownApp = 0, RmMainWindow = 1, RmOtherWindow = 2, RmService = 3, RmExplorer = 4, RmConsole = 5, RmCritical = 1000 }

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string strServiceShortName;
        public RM_APP_TYPE ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint pSessionHandle, uint nFiles, string[] rgsFilenames,
        uint nApplications, RM_UNIQUE_PROCESS[]? rgApplications, uint nServices, string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint dwSessionHandle, out uint pnProcInfoNeeded, ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps, ref uint lpdwRebootReasons);

    private const int ERROR_MORE_DATA = 234;

    private static List<(int pid, string appName, string service, RM_APP_TYPE type)> RestartManagerList(List<string> files)
    {
        var result = new List<(int, string, string, RM_APP_TYPE)>();
        if (files.Count == 0) return result;
        var key = new StringBuilder(64);
        if (RmStartSession(out uint session, 0, key) != 0) return result;
        try
        {
            if (RmRegisterResources(session, (uint)files.Count, files.ToArray(), 0, null, 0, null) != 0) return result;
            uint needed = 0, count = 0, reasons = 0;
            RM_PROCESS_INFO[]? infos = null;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                int rc = RmGetList(session, out needed, ref count, infos, ref reasons);
                if (rc == 0) break;
                if (rc != ERROR_MORE_DATA) return result;
                infos = new RM_PROCESS_INFO[needed + 4];
                count = (uint)infos.Length;
            }
            if (infos == null) return result;
            for (int i = 0; i < count && i < infos.Length; i++)
                result.Add((infos[i].Process.dwProcessId, infos[i].strAppName ?? "", infos[i].strServiceShortName ?? "", infos[i].ApplicationType));
        }
        finally { RmEndSession(session); }
        return result;
    }

    // ───────────────────────── Handle scan ─────────────────────────

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int size, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(IntPtr srcProcess, IntPtr srcHandle, IntPtr dstProcess, out IntPtr dstHandle,
        uint access, bool inherit, uint options);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(IntPtr h, StringBuilder buf, uint size, uint flags);

    private const int SystemExtendedHandleInformation = 64;
    private const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);
    private const uint PROCESS_DUP_HANDLE = 0x0040, DUPLICATE_SAME_ACCESS = 0x2, DUPLICATE_CLOSE_SOURCE = 0x1;
    private const uint FILE_TYPE_DISK = 1;

    private static List<HandleEntry> HandleTable()
    {
        int size = 1 << 20;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                int st = NtQuerySystemInformation(SystemExtendedHandleInformation, buf, size, out int needed);
                if (st == STATUS_INFO_LENGTH_MISMATCH) { size = Math.Max(size * 2, needed + (1 << 16)); continue; }
                if (st != 0) throw new InvalidOperationException($"NtQuerySystemInformation 0x{st:X8}");
                int len = needed > 0 && needed <= size ? needed : size;
                var bytes = new byte[len];
                Marshal.Copy(buf, bytes, 0, len);
                return LockMath.ParseHandleTable(bytes, len);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        throw new InvalidOperationException("Handle table too large");
    }

    /// <summary>The object-type number of "File" handles, learned from a file this process opens itself.</summary>
    private static ushort FileTypeIndex()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"uproot-{Environment.ProcessId}.tmp");
        using var fs = new FileStream(tmp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        ulong own = (ulong)fs.SafeFileHandle.DangerousGetHandle().ToInt64();
        var table = HandleTable();   // must include the handle opened above
        foreach (var e in table)
            if (e.Pid == Environment.ProcessId && e.Handle == own) return e.TypeIndex;
        throw new InvalidOperationException("File type index not found");
    }

    private static IEnumerable<(int pid, ulong handle, string path)> ScanHandles(IReadOnlyList<string> forms, bool isFolder, CancellationToken ct)
    {
        if (IntPtr.Size != 8) yield break;   // the table layout above is the 64-bit one
        ushort fileType = FileTypeIndex();
        var table = HandleTable();
        var me = GetCurrentProcess();
        int self = Environment.ProcessId;

        // After many stuck handles give up (the results so far still count)
        var querier = new TimedQuerier();
        var byObject = new Dictionary<ulong, string?>();
        try
        {
            foreach (var group in table.Where(e => e.TypeIndex == fileType && e.Pid > 4 && e.Pid != self && !LockMath.CannotLock(e.Access))
                                       .GroupBy(e => e.Pid))
            {
                ct.ThrowIfCancellationRequested();
                IntPtr proc = OpenProcess(PROCESS_DUP_HANDLE, false, group.Key);
                if (proc == IntPtr.Zero) continue;
                try
                {
                    foreach (var e in group)
                    {
                        // Several handles can point at one file object: ask once per object
                        if (!byObject.TryGetValue(e.Object, out var path))
                        {
                            if (!DuplicateHandle(proc, (IntPtr)(long)e.Handle, me, out IntPtr dup, 0, false, DUPLICATE_SAME_ACCESS)) continue;
                            path = querier.Query(dup);   // the querier closes the duplicate (also a stuck one, once it returns)
                            byObject[e.Object] = path;
                        }
                        if (path != null && LockMath.LocksAny(path, forms, isFolder)) yield return (group.Key, e.Handle, path);
                        if (querier.Stuck > TimedQuerier.MaxStuck) yield break;
                    }
                }
                finally { CloseHandle(proc); }
            }
        }
        finally { querier.Dispose(); }
    }

    /// <summary>
    /// Runs the path query of one handle on a worker thread and waits at most <see cref="TimeoutMs"/>.
    /// A query that doesn't return in time (a synchronous pipe with a pending read blocks every query) leaves its
    /// worker behind: that background thread closes the handle and ends when the query finally returns.
    /// The querier owns every handle it is given and closes it.
    /// </summary>
    private sealed class TimedQuerier : IDisposable
    {
        public const int TimeoutMs = 200;
        public const int MaxStuck = 150;

        private sealed class Worker
        {
            public readonly AutoResetEvent Go = new(false), Done = new(false);
            public readonly object Gate = new();
            public IntPtr Handle;
            public string? Result;
            public bool Finished, Abandoned;   // guarded by Gate
            public volatile bool Quit;
        }

        private Worker? _w;
        public int Stuck { get; private set; }

        private static Worker StartWorker()
        {
            var w = new Worker();
            var t = new Thread(() =>
            {
                var sb = new StringBuilder(1024);
                while (true)
                {
                    w.Go.WaitOne();
                    if (w.Quit) return;
                    string? r = null;
                    try
                    {
                        if (GetFileType(w.Handle) == FILE_TYPE_DISK)
                        {
                            sb.Clear();
                            uint n = GetFinalPathNameByHandle(w.Handle, sb, (uint)sb.Capacity, 0);
                            if (n > 0 && n < sb.Capacity) r = LockMath.CleanFinalPath(sb.ToString());
                        }
                    }
                    catch { }
                    CloseHandle(w.Handle);
                    lock (w.Gate)
                    {
                        w.Result = r;
                        w.Finished = true;
                        if (w.Abandoned) return;   // its caller gave up long ago
                    }
                    w.Done.Set();
                }
            }) { IsBackground = true, Name = "UpRoot handle query" };
            t.Start();
            return w;
        }

        public string? Query(IntPtr h)
        {
            var w = _w ??= StartWorker();
            lock (w.Gate) { w.Handle = h; w.Result = null; w.Finished = false; }
            w.Go.Set();
            if (w.Done.WaitOne(TimeoutMs)) return w.Result;
            lock (w.Gate)
            {
                if (!w.Finished)
                {
                    w.Abandoned = true;   // the worker closes the handle and ends when the query returns
                    Stuck++;
                    _w = null;
                    return null;
                }
            }
            w.Done.WaitOne();   // finished right at the limit: its signal is on the way
            return w.Result;
        }

        public void Dispose()
        {
            if (_w == null) return;
            _w.Quit = true;
            _w.Go.Set();
        }
    }

    // ───────────────────────── Unlock / end / delete ─────────────────────────

    /// <summary>
    /// Closes the locker's handles to the target inside its process. Each handle is checked again first
    /// (the program may have closed it and got the same number for something else). Returns how many were closed.
    /// </summary>
    public static int Unlock(Locker l, string target)
    {
        if (!l.CanUnlock) return 0;
        target = Path.GetFullPath(target).TrimEnd('\\');
        bool isFolder = Directory.Exists(target);
        var forms = TargetForms(target);
        IntPtr proc = OpenProcess(PROCESS_DUP_HANDLE, false, l.Pid);
        if (proc == IntPtr.Zero) return 0;
        int closed = 0;
        var me = GetCurrentProcess();
        var querier = new TimedQuerier();
        try
        {
            if (l.StartTime != null && StartTimeOf(l.Pid) != l.StartTime) return 0;   // another process now has this PID
            foreach (var h in l.Handles.ToList())
            {
                if (!DuplicateHandle(proc, (IntPtr)(long)h, me, out IntPtr dup, 0, false, DUPLICATE_SAME_ACCESS)) continue;
                var path = querier.Query(dup);   // closes the duplicate
                if (path == null || !LockMath.LocksAny(path, forms, isFolder)) continue;

                if (DuplicateHandle(proc, (IntPtr)(long)h, IntPtr.Zero, out _, 0, false, DUPLICATE_CLOSE_SOURCE))
                {
                    closed++;
                    l.Handles.Remove(h);
                    Logger.Info($"Unlock: closed handle 0x{h:X} of {l.Name} (PID {l.Pid}) to {path}");
                }
            }
        }
        finally
        {
            querier.Dispose();
            CloseHandle(proc);
        }
        return closed;
    }

    /// <summary>Ends the program (services are stopped through the service manager). Explorer is started again.</summary>
    public static string? End(Locker l)
    {
        if (!l.CanKill) return Loc.T("LkProtected");
        try
        {
            if (l.Kind == LockerKind.Service && !string.IsNullOrEmpty(l.Service))
            {
                var (code, output) = PowerShellRunner.RunProgram("sc.exe", $"stop \"{l.Service}\"", 30_000);
                Logger.Info($"Unlock: stop service {l.Service} → {code}");
                if (code != 0 && code != 1062) return output;   // 1062 = not running
                return null;
            }

            using var p = Process.GetProcessById(l.Pid);
            if (!SameProcess(p, l)) return null;   // already gone; the PID belongs to another program now
            p.Kill(entireProcessTree: false);
            if (!p.WaitForExit(5000)) return Loc.T("LkStillRunning");
            Logger.Info($"Unlock: ended {l.Name} (PID {l.Pid})");
            return null;
        }
        catch (ArgumentException) { return null; }   // already gone
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Sends the file / folder to the Recycle Bin. Returns an error text or null.</summary>
    public static string? Delete(string target)
    {
        if (!SafetyGuard.IsPathSafeToDelete(target)) return Loc.T("E_ProtectedPath");
        try
        {
            if (Directory.Exists(target))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(target,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else if (File.Exists(target))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(target,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            Logger.Info("Unlock: deleted " + target);
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Deletes at the next restart. Returns an error text or null.</summary>
    public static string? DeleteAtRestart(string target)
    {
        if (!SafetyGuard.IsPathSafeToDelete(target)) return Loc.T("E_ProtectedPath");
        return LeftoverRemover.ScheduleDeleteOnReboot(target) ? null : Loc.T("LkScheduleFailed");
    }
}

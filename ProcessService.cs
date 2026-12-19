using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using UpRoot.Models;

namespace UpRoot.Services;

/// <summary>One row in the process manager (updated in place every refresh).</summary>
public class ProcessRow : INotifyPropertyChanged
{
    public int Pid { get; init; }
    public DateTime? StartTime { get; init; }
    public string Name { get; init; } = "";          // exe name without .exe
    public string Description { get; set; } = "";    // FileDescription, or the name
    public string Path { get; set; } = "";
    public ImageSource? Icon { get; set; }
    private InstalledProgram? _owner;
    public InstalledProgram? Owner
    {
        get => _owner;
        set { if (ReferenceEquals(_owner, value)) return; _owner = value; Changed(nameof(Owner)); Changed(nameof(OwnerName)); }
    }
    public string OwnerName => Owner?.Name ?? "";

    private double _cpu;
    private long _memory;

    public double Cpu
    {
        get => _cpu;
        set { if (Math.Abs(_cpu - value) < 0.05) return; _cpu = value; Changed(nameof(Cpu)); Changed(nameof(CpuText)); }
    }

    /// <summary>Working set in bytes.</summary>
    public long Memory
    {
        get => _memory;
        set { if (_memory == value) return; _memory = value; Changed(nameof(Memory)); Changed(nameof(MemoryText)); }
    }

    public string CpuText => Cpu < 0.1 ? "0" : Cpu.ToString("0.0");
    public string MemoryText => Memory >= 1024L * 1024 * 1024
        ? $"{Memory / 1024.0 / 1024 / 1024:0.00} GB"
        : $"{Memory / 1024.0 / 1024:0.0} MB";

    // Used to compute CPU % between two samples
    internal TimeSpan LastCpuTime;
    internal DateTime LastSample;

    // Values measured on the background thread; Commit() publishes them on the UI thread
    internal double PendingCpu;
    internal long PendingMemory;

    /// <summary>Call on the UI thread.</summary>
    public void Commit()
    {
        Cpu = PendingCpu;
        Memory = PendingMemory;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public enum KillPolicy { Allowed, Warn, Blocked }

/// <summary>Samples running processes (CPU / memory), maps them to installed programs, and ends them safely.</summary>
public class ProcessService
{
    // Ending these crashes or logs off Windows — never allowed
    private static readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "lsaiso",
        "Memory Compression", "MemCompression", "Secure System", "MsMpEng", "NisSrv", "SecurityHealthService",
        "wudfhost", "fontdrvhost", "LsaIso"
    };

    // Ending these disturbs the desktop or many apps — allowed after a warning
    private static readonly HashSet<string> Warned = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost", "dwm", "explorer", "sihost", "ctfmon", "RuntimeBroker", "spoolsv", "SearchHost",
        "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost", "taskhostw", "dllhost",
        "audiodg", "conhost", "SearchIndexer", "WmiPrvSE", "smartscreen", "SystemSettings", "ApplicationFrameHost"
    };

    public static KillPolicy PolicyFor(ProcessRow row) => PolicyForName(row.Pid, row.Name);

    /// <summary>The same rule for a process known by PID and name (exe name without ".exe").</summary>
    public static KillPolicy PolicyForName(int pid, string name)
    {
        if (pid <= 4 || Blocked.Contains(name)) return KillPolicy.Blocked;
        if (pid == Environment.ProcessId) return KillPolicy.Blocked;
        if (Warned.Contains(name)) return KillPolicy.Warn;
        return KillPolicy.Allowed;
    }

    private readonly Dictionary<(int pid, DateTime? start), ProcessRow> _rows = new();
    private readonly Dictionary<string, (string desc, ImageSource? icon)> _fileInfo = new(StringComparer.OrdinalIgnoreCase);
    private List<(string dir, InstalledProgram program)> _owners = new();

    /// <summary>Program folders (longest first). Slow (reads the disk) — call off the UI thread.</summary>
    public static List<(string dir, InstalledProgram program)> BuildOwnerList(IEnumerable<InstalledProgram> programs)
    {
        var list = new List<(string, InstalledProgram)>();
        foreach (var p in programs)
        {
            string dir;
            try { dir = new LeftoverScanner(p).InstallDir; } catch { continue; }
            if (dir != "") list.Add((dir, p));
        }
        return list.OrderByDescending(t => t.Item1.Length).ToList();
    }

    /// <summary>Call on the UI thread.</summary>
    public void ApplyOwners(List<(string dir, InstalledProgram program)> owners)
    {
        List<ProcessRow> rows;
        lock (_rows)
        {
            _owners = owners;
            rows = _rows.Values.ToList();
        }
        foreach (var r in rows) r.Owner = FindOwner(r.Path);
    }

    private InstalledProgram? FindOwner(string path)
    {
        if (path == "") return null;
        string full;
        try { full = SafetyGuard.Norm(path); } catch { return null; }
        foreach (var (dir, program) in _owners)
            if (SafetyGuard.IsSameOrInside(full, dir)) return program;
        return null;
    }

    /// <summary>
    /// Takes a sample. Returns (rows that are new, rows that are gone). Existing rows are updated in place —
    /// call this off the UI thread, then apply added/removed on the UI thread.
    /// </summary>
    public (List<ProcessRow> added, List<ProcessRow> removed, List<ProcessRow> all, double totalCpu) Sample()
    {
        var now = DateTime.UtcNow;
        var seen = new HashSet<(int, DateTime?)>();
        var added = new List<ProcessRow>();
        double totalCpu = 0;
        int cores = Environment.ProcessorCount;

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                DateTime? start = null;
                try { start = p.StartTime; } catch { }
                var key = (p.Id, start);
                seen.Add(key);

                ProcessRow? row;
                lock (_rows) _rows.TryGetValue(key, out row);
                if (row == null)
                {
                    var path = "";
                    try { path = ProcessHelper.GetPath(p) ?? ""; } catch { }
                    var name = SafeName(p, path);
                    var (desc, icon) = GetFileInfo(path, name);
                    row = new ProcessRow
                    {
                        Pid = p.Id, StartTime = start, Name = name, Path = path,
                        Description = desc, Icon = icon
                    };
                    lock (_rows)
                    {
                        row.Owner = FindOwner(path);
                        _rows[key] = row;
                    }
                    try { row.LastCpuTime = p.TotalProcessorTime; } catch { }
                    row.LastSample = now;
                    added.Add(row);
                }
                else
                {
                    try
                    {
                        var cpu = p.TotalProcessorTime;
                        var elapsed = (now - row.LastSample).TotalMilliseconds;
                        if (elapsed > 0)
                            row.PendingCpu = Math.Clamp((cpu - row.LastCpuTime).TotalMilliseconds / elapsed / cores * 100.0, 0, 100);
                        row.LastCpuTime = cpu;
                        row.LastSample = now;
                    }
                    catch { row.PendingCpu = 0; }
                }

                try { row.PendingMemory = p.WorkingSet64; } catch { }
                totalCpu += row.PendingCpu;
            }
        }

        List<ProcessRow> removed, all;
        lock (_rows)
        {
            removed = _rows.Where(kv => !seen.Contains(kv.Key)).Select(kv => kv.Value).ToList();
            foreach (var r in removed) _rows.Remove((r.Pid, r.StartTime));
            all = _rows.Values.ToList();
        }
        return (added, removed, all, Math.Min(totalCpu, 100));
    }

    private static string SafeName(Process p, string path)
    {
        try { return p.ProcessName; }
        catch { return path != "" ? System.IO.Path.GetFileNameWithoutExtension(path) : $"PID {p.Id}"; }
    }

    private (string desc, ImageSource? icon) GetFileInfo(string path, string name)
    {
        if (path == "") return (name, IconHelper.GetFileIcon(null));
        lock (_fileInfo)
            if (_fileInfo.TryGetValue(path, out var cached)) return cached;

        string desc = name;
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(vi.FileDescription)) desc = vi.FileDescription.Trim();
        }
        catch { }
        var info = (desc, IconHelper.GetFileIcon(path));
        lock (_fileInfo) _fileInfo[path] = info;
        return info;
    }

    // ── Totals for the status bar ──

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    /// <summary>(used bytes, total bytes, load %)</summary>
    public static (ulong used, ulong total, uint load) GetMemoryStatus()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return (0, 0, 0);
        return (m.ullTotalPhys - m.ullAvailPhys, m.ullTotalPhys, m.dwMemoryLoad);
    }

    // ── Ending processes ──

    /// <summary>Ends a process (optionally its whole tree). Returns an error message or null.</summary>
    public static string? End(ProcessRow row, bool tree)
    {
        if (PolicyFor(row) == KillPolicy.Blocked) return Loc.F("PmBlocked", row.Name);
        try
        {
            using var p = Process.GetProcessById(row.Pid);
            // Make sure it is still the same process (PIDs are reused)
            DateTime? start = null;
            try { start = p.StartTime; } catch { }
            if (row.StartTime != null && start != null && start != row.StartTime) return null;

            p.Kill(entireProcessTree: tree);
            p.WaitForExit(5000);
            Logger.Info($"Process ended: {row.Name} ({row.Pid}) tree={tree}");
            return null;
        }
        catch (ArgumentException) { return null; }   // already exited
        catch (Exception ex) { return ex.Message; }
    }
}

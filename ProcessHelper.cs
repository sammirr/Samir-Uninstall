using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SamirUninstaller.Services;

/// <summary>Finds and closes processes that run from a folder (needed before files can be deleted).</summary>
public static class ProcessHelper
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    public static string? GetPath(Process p)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Processes whose exe is inside the folder (never this app itself).</summary>
    public static List<(Process proc, string path)> FindInFolder(string folder)
    {
        var result = new List<(Process, string)>();
        if (string.IsNullOrWhiteSpace(folder)) return result;
        var dir = SafetyGuard.Norm(folder);
        int self = Environment.ProcessId;

        foreach (var p in Process.GetProcesses())
        {
            if (p.Id == self || p.Id <= 4) { p.Dispose(); continue; }
            try
            {
                var path = GetPath(p);
                if (path != null && SafetyGuard.IsSameOrInside(SafetyGuard.Norm(path), dir))
                {
                    result.Add((p, path));
                    continue;
                }
            }
            catch { }
            p.Dispose();
        }
        return result;
    }

    /// <summary>Closes the processes (whole tree). Returns how many are still running.</summary>
    public static int Kill(List<(Process proc, string path)> list)
    {
        int alive = 0;
        foreach (var (p, path) in list)
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(entireProcessTree: true);
                    if (!p.WaitForExit(5000)) alive++;
                }
                Logger.Info($"Closed process {p.Id} {path}");
            }
            catch { alive++; }
            finally { p.Dispose(); }
        }
        return alive;
    }
}

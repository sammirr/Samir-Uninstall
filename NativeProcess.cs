using System.Runtime.InteropServices;

namespace SamirUninstaller.Services;

/// <summary>Native process calls: suspend / resume and command line.</summary>
public static class NativeProcess
{
    private const uint PROCESS_SUSPEND_RESUME = 0x0800;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const int ProcessCommandLineInformation = 60;
    private const uint STATUS_INFO_LENGTH_MISMATCH = 0xC0000004;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("ntdll.dll")]
    private static extern uint NtSuspendProcess(IntPtr h);

    [DllImport("ntdll.dll")]
    private static extern uint NtResumeProcess(IntPtr h);

    [DllImport("ntdll.dll")]
    private static extern uint NtQueryInformationProcess(IntPtr h, int infoClass, IntPtr buffer, int length, out int returnLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    public static bool Suspend(int pid) => Call(pid, NtSuspendProcess);
    public static bool Resume(int pid) => Call(pid, NtResumeProcess);

    private static bool Call(int pid, Func<IntPtr, uint> fn)
    {
        var h = OpenProcess(PROCESS_SUSPEND_RESUME, false, pid);
        if (h == IntPtr.Zero) return false;
        try { return fn(h) == 0; }
        finally { CloseHandle(h); }
    }

    /// <summary>The command line of a process (Windows 8.1+), or null.</summary>
    public static string? GetCommandLine(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            NtQueryInformationProcess(h, ProcessCommandLineInformation, IntPtr.Zero, 0, out int needed);
            if (needed <= 0 || needed > 1 << 20) return null;

            var buf = Marshal.AllocHGlobal(needed);
            try
            {
                if (NtQueryInformationProcess(h, ProcessCommandLineInformation, buf, needed, out _) != 0) return null;
                var us = Marshal.PtrToStructure<UNICODE_STRING>(buf);
                if (us.Buffer == IntPtr.Zero || us.Length == 0) return "";
                return Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
        finally { CloseHandle(h); }
    }
}

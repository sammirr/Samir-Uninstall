using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using SamirUninstaller.Models;

namespace SamirUninstaller.Services;

/// <summary>Runs the program's own uninstaller and waits for it to finish.</summary>
public static class UninstallRunner
{
    /// <param name="installDir">The program folder — processes running from it count as "uninstaller still working".</param>
    public static async Task<int> RunAsync(InstalledProgram p, bool quiet, string installDir = "")
    {
        string fileName, args;

        if (p.IsMsi && !string.IsNullOrEmpty(p.MsiProductCode))
        {
            fileName = "msiexec.exe";
            args = $"/x {p.MsiProductCode}" + (quiet ? " /qn /norestart" : "");
        }
        else
        {
            var cmd = quiet && !string.IsNullOrWhiteSpace(p.QuietUninstallString)
                ? p.QuietUninstallString
                : p.UninstallString;
            (fileName, args) = SplitCommandLine(cmd);

            // MsiExec /I{GUID} means "install/modify" — switch to /X for uninstall
            if (fileName.EndsWith("msiexec.exe", StringComparison.OrdinalIgnoreCase) ||
                fileName.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
            {
                args = args.Replace("/I{", "/X{", StringComparison.OrdinalIgnoreCase)
                           .Replace("/I {", "/X {", StringComparison.OrdinalIgnoreCase);
            }
        }

        Logger.Info($"Starting uninstaller: {p.Name} → {fileName} {args}");

        var psi = new ProcessStartInfo(fileName, args)
        {
            UseShellExecute = true,
            WorkingDirectory = Environment.SystemDirectory
        };

        var since = DateTime.Now.AddSeconds(-5);   // processes started after this belong to the uninstall
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException(Loc.T("E_ProcessNotStarted"));
        await proc.WaitForExitAsync();

        // Some uninstallers (NSIS, Inno, Squirrel) copy themselves to Temp and start a new process,
        // then the first process exits at once. Keep waiting while such a helper is still running,
        // and stop when the program's registry entry is gone (or no helper has run for a few seconds).
        int idleSeconds = 0;
        var started = DateTime.Now;
        while (StillInstalled(p) && (DateTime.Now - started) < TimeSpan.FromMinutes(30))
        {
            await Task.Delay(1000);
            if (await Task.Run(() => IsUninstallerActive(installDir, since))) idleSeconds = 0;
            else if (++idleSeconds >= 4) break;
        }

        Logger.Info($"Uninstaller finished: {p.Name}, exit code {proc.ExitCode}");
        return proc.ExitCode;
    }

    // NSIS: Au_.exe / Un_A.exe, Inno: _iuXXXX.tmp / unins000.tmp, others: uninstall*.exe
    private static readonly Regex TempHelperName = new(
        @"^(au_|un_a|un_|unins|uninst).*\.(exe|tmp)$|^.*\.tmp$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AnyHelperName = new(
        @"^(unins\d+|uninstall|uninst|au_|un_a)\.(exe|tmp)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Is an uninstaller helper process still running?</summary>
    private static bool IsUninstallerActive(string installDir, DateTime since)
    {
        var temp = SafetyGuard.Norm(Path.GetTempPath());
        var dir = string.IsNullOrWhiteSpace(installDir) ? "" : SafetyGuard.Norm(installDir);
        int self = Environment.ProcessId;

        foreach (var proc in Process.GetProcesses())
        {
            using (proc)
            {
                if (proc.Id == self || proc.Id <= 4) continue;
                string? path;
                try { path = ProcessHelper.GetPath(proc); } catch { continue; }
                if (string.IsNullOrEmpty(path)) continue;

                var full = SafetyGuard.Norm(path);
                var name = Path.GetFileName(full);
                if (AnyHelperName.IsMatch(name)) return true;                                       // a known uninstaller
                if (SafetyGuard.IsSameOrInside(full, temp) && TempHelperName.IsMatch(name)) return true; // NSIS/Inno helper in Temp

                // A process started from the program folder AFTER the uninstall began (e.g. Squirrel's Update.exe).
                // The program's own processes that were already running don't count.
                if (dir != "" && SafetyGuard.IsSameOrInside(full, dir))
                {
                    try { if (proc.StartTime >= since) return true; } catch { }
                }
            }
        }
        return false;
    }

    public static bool StillInstalled(InstalledProgram p)
    {
        try
        {
            using var b = Microsoft.Win32.RegistryKey.OpenBaseKey(p.Hive, p.View);
            using var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + p.SubKeyName);
            return k != null;
        }
        catch { return false; }
    }

    /// <summary>"C:\Program Files\X\unins000.exe" /SILENT → (exe, args)</summary>
    public static (string file, string args) SplitCommandLine(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());

        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0)
                return (cmd[1..end], cmd[(end + 1)..].Trim());
        }

        // Unquoted paths may contain spaces: cut at the first ".exe"
        int idx = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (idx > 0)
        {
            var exe = cmd[..(idx + 4)];
            return (exe, cmd[(idx + 4)..].Trim());
        }

        var argv = CommandLineToArgs(cmd);
        return argv.Length == 0 ? (cmd, "") : (argv[0], string.Join(' ', argv.Skip(1)));
    }

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string lpCmdLine, out int pNumArgs);

    private static string[] CommandLineToArgs(string commandLine)
    {
        var argv = CommandLineToArgvW(commandLine, out int argc);
        if (argv == IntPtr.Zero) return Array.Empty<string>();
        try
        {
            var args = new string[argc];
            for (int i = 0; i < argc; i++)
                args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
            return args;
        }
        finally { Marshal.FreeHGlobal(argv); }
    }
}

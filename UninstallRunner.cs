using System.Diagnostics;
using System.Runtime.InteropServices;
using SamirUninstaller.Models;

namespace SamirUninstaller.Services;

/// <summary>Runs the program's own uninstaller and waits for it to finish.</summary>
public static class UninstallRunner
{
    public static async Task<int> RunAsync(InstalledProgram p, bool quiet)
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

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException(Loc.T("E_ProcessNotStarted"));
        await proc.WaitForExitAsync();

        // Some uninstallers (NSIS, Inno) copy themselves to Temp and start a new process,
        // so we keep waiting until the program's registry entry disappears.
        for (int i = 0; i < 60 && StillInstalled(p); i++)
            await Task.Delay(1000);

        Logger.Info($"Uninstaller finished: {p.Name}, exit code {proc.ExitCode}");
        return proc.ExitCode;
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

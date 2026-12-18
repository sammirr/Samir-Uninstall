using System.Diagnostics;
using System.Text;

namespace SamirUninstaller.Services;

/// <summary>Runs a PowerShell script hidden and returns (exit code, stdout, stderr).</summary>
public static class PowerShellRunner
{
    public static (int code, string output, string error) Run(string script, int timeoutMs)
    {
        script = "$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo("powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            return (-1, "", "Timeout");
        }
        p.WaitForExit();
        return (p.ExitCode, outTask.Result.Trim().TrimStart('\uFEFF'), errTask.Result.Trim());
    }

    /// <summary>Runs a program hidden and returns (exit code, combined output).</summary>
    public static (int code, string output) RunProgram(string file, string args, int timeoutMs)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            return (-1, "Timeout");
        }
        p.WaitForExit();
        return (p.ExitCode, (outTask.Result + "\n" + errTask.Result).Trim());
    }
}

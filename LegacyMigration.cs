using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Rasura.Services;

/// <summary>
/// One-time move from the old product name "Samir Uninstaller" (versions 1.0 - 1.6) to "Rasura".
/// Keeps the user's settings, backups and traced installs, and stops the old background monitor.
/// Every step is best-effort and safe to run again on every start.
/// </summary>
public static class LegacyMigration
{
    public const string OldFolderName = "SamirUninstaller";
    public const string OldTaskName = "Samir Uninstaller Monitor";
    public const string OldStopEvent = @"Global\SamirUninstaller.MonitorStop";
    public const string OldExeName = "SamirUninstaller";

    public static string OldDataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), OldFolderName);

    private static string OldSettingsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), OldFolderName, "settings.json");

    private static string NewSettingsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rasura", "settings.json");

    /// <summary>Fast part (file moves). Must run before the settings are read for the first time.</summary>
    public static void MigrateData()
    {
        // 1) Settings (per user)
        try
        {
            if (File.Exists(OldSettingsFile) && !File.Exists(NewSettingsFile))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(NewSettingsFile)!);
                File.Copy(OldSettingsFile, NewSettingsFile);
            }
        }
        catch { }

        // 2) Backups and traced installs (machine-wide). Logs stay where they are.
        foreach (var sub in new[] { "Backups", "Traces" })
        {
            try { MoveFolderContents(Path.Combine(OldDataRoot, sub), Path.Combine(Logger.DataRoot, sub)); }
            catch (Exception ex) { Logger.Error($"Migrate {sub}: {ex.Message}"); }
        }
    }

    /// <summary>Slow part: stops the old monitor and removes its logon task. Run off the UI thread.</summary>
    public static void RetireOldMonitor()
    {
        // Ask the old monitor to exit cleanly (it waits on this event)
        try
        {
            if (EventWaitHandle.TryOpenExisting(OldStopEvent, out var ev))
            {
                using (ev) ev.Set();
            }
        }
        catch { }

        // Remove the old logon task (only if it is there)
        try
        {
            var (code, _) = PowerShellRunner.RunProgram("schtasks.exe", $"/Query /TN \"{OldTaskName}\"", 15_000);
            if (code == 0)
            {
                PowerShellRunner.RunProgram("schtasks.exe", $"/Delete /TN \"{OldTaskName}\" /F", 15_000);
                Logger.Info("Removed the old monitor task: " + OldTaskName);
            }
        }
        catch { }

        // Anything of the old name that is still running (e.g. the monitor of an old portable copy)
        try
        {
            foreach (var p in Process.GetProcessesByName(OldExeName))
            {
                using (p)
                {
                    try
                    {
                        if (p.Id != Environment.ProcessId && !p.WaitForExit(3000)) p.Kill();
                    }
                    catch { }
                }
            }
        }
        catch { }
    }

    /// <summary>Moves every entry of "from" into "to"; entries that already exist in "to" are left alone.</summary>
    public static void MoveFolderContents(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        Directory.CreateDirectory(to);

        foreach (var dir in Directory.GetDirectories(from))
        {
            var target = Path.Combine(to, Path.GetFileName(dir));
            if (!Directory.Exists(target) && !File.Exists(target)) Directory.Move(dir, target);
        }
        foreach (var file in Directory.GetFiles(from))
        {
            var target = Path.Combine(to, Path.GetFileName(file));
            if (!File.Exists(target) && !Directory.Exists(target)) File.Move(file, target);
        }

        // Remove the old folder only if it is empty now
        try
        {
            if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from);
        }
        catch { }
    }
}

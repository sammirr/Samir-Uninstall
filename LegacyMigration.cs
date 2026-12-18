using System.Diagnostics;
using System.IO;
using System.Threading;

namespace UpRoot.Services;

/// <summary>
/// Moving up from the earlier product names:
///   "Samir Uninstaller" (1.0 - 1.6) and "Rasura" (1.7 - 1.8).
/// Keeps the user's settings, backups and traced installs, and stops the old background monitors.
/// Every step is best-effort and safe to run again on every start.
/// </summary>
public static class LegacyMigration
{
    /// <summary>One earlier name: data folder name, logon task, monitor stop event and exe name.</summary>
    public sealed record OldName(string Folder, string TaskName, string StopEvent, string ExeName);

    /// <summary>Newest first: when both exist, the newer data wins.</summary>
    public static readonly OldName[] OldNames =
    {
        new("Rasura", "Rasura Monitor", @"Global\Rasura.MonitorStop", "Rasura"),
        new("SamirUninstaller", "Samir Uninstaller Monitor", @"Global\SamirUninstaller.MonitorStop", "SamirUninstaller"),
    };

    /// <summary>%ProgramData%\&lt;old name&gt; of every earlier name (backups, traces, logs).</summary>
    public static IReadOnlyList<string> OldDataRoots { get; } = OldNames
        .Select(n => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), n.Folder))
        .ToList();

    /// <summary>Folder names of every earlier name (for %LocalAppData% exclusions).</summary>
    public static IEnumerable<string> OldFolderNames => OldNames.Select(n => n.Folder);

    private static string SettingsFile(string folder) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), folder, "settings.json");

    /// <summary>Fast part (file moves). Must run before the settings are read for the first time.</summary>
    public static void MigrateData()
    {
        // 1) Settings (per user): take the newest old one that exists
        try
        {
            var target = SettingsFile("UpRoot");
            if (!File.Exists(target))
            {
                var source = OldNames.Select(n => SettingsFile(n.Folder)).FirstOrDefault(File.Exists);
                if (source != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(source, target);
                }
            }
        }
        catch { }

        // 2) Backups and traced installs (machine-wide). Logs stay where they are.
        foreach (var oldRoot in OldDataRoots)
        {
            foreach (var sub in new[] { "Backups", "Traces" })
            {
                try { MoveFolderContents(Path.Combine(oldRoot, sub), Path.Combine(Logger.DataRoot, sub)); }
                catch (Exception ex) { Logger.Error($"Migrate {oldRoot}\\{sub}: {ex.Message}"); }
            }
        }
    }

    /// <summary>Slow part: stops the old monitors and removes their logon tasks. Run off the UI thread.</summary>
    public static void RetireOldMonitor()
    {
        foreach (var old in OldNames)
        {
            // Ask the old monitor to exit cleanly (it waits on this event)
            try
            {
                if (EventWaitHandle.TryOpenExisting(old.StopEvent, out var ev))
                {
                    using (ev) ev.Set();
                }
            }
            catch { }

            // Remove the old logon task (only if it is there)
            try
            {
                var (code, _) = PowerShellRunner.RunProgram("schtasks.exe", $"/Query /TN \"{old.TaskName}\"", 15_000);
                if (code == 0)
                {
                    PowerShellRunner.RunProgram("schtasks.exe", $"/Delete /TN \"{old.TaskName}\" /F", 15_000);
                    Logger.Info("Removed the old monitor task: " + old.TaskName);
                }
            }
            catch { }

            // Anything of the old name that is still running (e.g. the monitor of an old portable copy)
            try
            {
                foreach (var p in Process.GetProcessesByName(old.ExeName))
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

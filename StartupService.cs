using System.IO;
using System.Xml.Linq;
using Microsoft.Win32;

namespace SamirUninstaller.Services;

public enum StartupKind { RunKey, StartupFolder, Task, Service }

/// <summary>One way a program starts with Windows.</summary>
public class StartupRef
{
    public StartupKind Kind { get; init; }
    public string Location { get; init; } = "";   // Run key path / .lnk path / task path / service name
    public string? ValueName { get; init; }        // Run value name
    public string Command { get; init; } = "";

    public string KindText => Loc.T("BgStart_" + Kind);
}

/// <summary>Finds what starts with Windows, and turns single entries off (with a backup).</summary>
public static class StartupService
{
    /// <summary>Normalized exe path → the ways it starts with Windows.</summary>
    public static Dictionary<string, List<StartupRef>> BuildMap()
    {
        var map = new Dictionary<string, List<StartupRef>>(StringComparer.OrdinalIgnoreCase);
        void Add(string? exe, StartupRef r)
        {
            if (string.IsNullOrWhiteSpace(exe)) return;
            string key;
            try { key = SafetyGuard.Norm(exe); } catch { return; }
            if (!map.TryGetValue(key, out var list)) map[key] = list = new List<StartupRef>();
            list.Add(r);
        }

        // Run / RunOnce keys
        foreach (var run in TraceService.RunKeys())
        {
            try
            {
                using var k = RegHelper.Open(run, false);
                if (k == null) continue;
                foreach (var v in k.GetValueNames())
                {
                    var cmd = k.GetValue(v)?.ToString() ?? "";
                    Add(ExeOf(cmd), new StartupRef { Kind = StartupKind.RunKey, Location = run, ValueName = v, Command = cmd });
                }
            }
            catch { }
        }

        // Startup folders
        foreach (var dir in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
                 }.Where(d => d != "" && Directory.Exists(d)))
        {
            foreach (var f in SafeFiles(dir))
            {
                var target = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutHelper.GetTarget(f) : f;
                Add(target, new StartupRef { Kind = StartupKind.StartupFolder, Location = f, Command = target });
            }
        }

        // Scheduled tasks (not Microsoft's own)
        var tasksDir = Path.Combine(Environment.SystemDirectory, "Tasks");
        if (Directory.Exists(tasksDir))
        {
            foreach (var f in SafeFiles(tasksDir, recursive: true))
            {
                var rel = Path.GetRelativePath(tasksDir, f);
                if (rel.StartsWith("Microsoft" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var x = XDocument.Load(f);
                    foreach (var cmdEl in x.Descendants().Where(d => d.Name.LocalName == "Command"))
                    {
                        var cmd = Environment.ExpandEnvironmentVariables(cmdEl.Value.Trim().Trim('"'));
                        Add(cmd, new StartupRef { Kind = StartupKind.Task, Location = "\\" + rel, Command = cmd });
                    }
                }
                catch { }
            }
        }

        // Automatic services (not drivers)
        try
        {
            using var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var services = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (services != null)
                foreach (var name in services.GetSubKeyNames())
                {
                    try
                    {
                        using var s = services.OpenSubKey(name);
                        if (s == null) continue;
                        int type = Convert.ToInt32(s.GetValue("Type") ?? 0);
                        int start = Convert.ToInt32(s.GetValue("Start") ?? 4);
                        if (type < 0x10 || start != 2) continue;   // drivers / not automatic
                        var image = s.GetValue("ImagePath")?.ToString() ?? "";
                        Add(ExeOf(image), new StartupRef { Kind = StartupKind.Service, Location = name, Command = image });
                    }
                    catch { }
                }
        }
        catch { }

        return map;
    }

    /// <summary>The exe in a command line ("C:\x\a.exe" --flag → C:\x\a.exe).</summary>
    public static string? ExeOf(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        try
        {
            var (file, _) = UninstallRunner.SplitCommandLine(Environment.ExpandEnvironmentVariables(command));
            file = file.Trim().Trim('"');
            return Path.IsPathRooted(file) ? file : null;
        }
        catch { return null; }
    }

    private static IEnumerable<string> SafeFiles(string dir, bool recursive = false)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*", new EnumerationOptions
            { RecurseSubdirectories = recursive, IgnoreInaccessible = true, AttributesToSkip = 0 }).ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    // ───────────────────────── Disable ─────────────────────────

    /// <summary>Turns one autostart entry off. The program itself stays installed. Returns an error or null.</summary>
    public static string? Disable(StartupRef r, string backupFolder)
    {
        try
        {
            Directory.CreateDirectory(backupFolder);
            File.AppendAllText(Path.Combine(backupFolder, "removed-items.txt"),
                $"{r.Kind}\t{r.Location}\t{r.ValueName}\t{r.Command}{Environment.NewLine}");

            switch (r.Kind)
            {
                case StartupKind.RunKey:
                {
                    if (!SafetyGuard.IsRegistryValueSafeToDelete(r.Location, r.ValueName ?? "")) return Loc.T("E_ProtectedKey");
                    Export(r.Location, backupFolder);
                    using var k = RegHelper.Open(r.Location, true);
                    k?.DeleteValue(r.ValueName ?? "", false);
                    break;
                }
                case StartupKind.StartupFolder:
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(r.Location,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    break;

                case StartupKind.Task:
                {
                    var (code, output) = PowerShellRunner.RunProgram("schtasks.exe", $"/Change /TN \"{r.Location}\" /DISABLE", 30_000);
                    if (code != 0) return output;
                    break;
                }
                case StartupKind.Service:
                {
                    Export(@"HKLM\SYSTEM\CurrentControlSet\Services\" + r.Location, backupFolder);
                    PowerShellRunner.RunProgram("sc.exe", $"stop \"{r.Location}\"", 60_000);
                    var (code, output) = PowerShellRunner.RunProgram("sc.exe", $"config \"{r.Location}\" start= disabled", 30_000);
                    if (code != 0) return output;
                    break;
                }
            }
            Logger.Info($"Autostart disabled: {r.Kind} {r.Location} {r.ValueName}");
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    private static void Export(string key, string folder)
    {
        var file = Path.Combine(folder, $"registry_{Directory.GetFiles(folder, "*.reg").Length + 1:000}.reg");
        PowerShellRunner.RunProgram("reg.exe", $"export \"{key}\" \"{file}\" /y /reg:64", 30_000);
    }

    public static string NewBackupFolder(string programName)
    {
        var safe = string.Concat(programName.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        return Path.Combine(LeftoverRemover.BackupRoot, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_Autostart {safe}");
    }
}

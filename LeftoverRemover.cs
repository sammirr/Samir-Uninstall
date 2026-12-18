using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.VisualBasic.FileIO;
using UpRoot.Models;

namespace UpRoot.Services;

public class RemoveResult
{
    public int Removed;
    public int ScheduledForReboot;
    public int Failed;
    public string BackupFolder = "";
    public List<string> Errors = new();
}

/// <summary>
/// Deletes the selected leftovers. Safety:
///  • registry keys are exported to a .reg file first
///  • files and folders are sent to the Recycle Bin, not deleted permanently
///  • locked files are deleted on the next Windows restart
/// </summary>
public static class LeftoverRemover
{
    public static string BackupRoot => Path.Combine(Logger.DataRoot, "Backups");

    /// <param name="itemDone">Reported after each item: removed / after restart / failed (with the reason).</param>
    public static RemoveResult Remove(string programName, IEnumerable<LeftoverItem> items, IProgress<string>? progress = null,
                                      IProgress<(LeftoverItem item, LeftoverState state, string error)>? itemDone = null)
    {
        var result = new RemoveResult();
        var safeName = string.Concat(programName.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        result.BackupFolder = Path.Combine(BackupRoot, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{safeName}");
        Directory.CreateDirectory(result.BackupFolder);

        var list = items.ToList();
        File.WriteAllLines(Path.Combine(result.BackupFolder, "removed-items.txt"),
            list.Select(i => $"{i.KindText}\t{i.Path}\t{i.ValueName}"));

        int regIndex = 0;

        // Services and tasks first (they may be locking files)
        foreach (var item in list.OrderBy(i => i.Kind switch
                 {
                     LeftoverKind.Service => 0,
                     LeftoverKind.ScheduledTask => 1,
                     LeftoverKind.FirewallRule => 2,
                     LeftoverKind.StartupEntry => 3,
                     LeftoverKind.RegistryValue => 3,
                     LeftoverKind.RegistryKey => 4,
                     _ => 5
                 }))
        {
            progress?.Report(Loc.F("Deleting", item.Path));
            try
            {
                switch (item.Kind)
                {
                    case LeftoverKind.Service:
                        RunHidden("sc.exe", $"stop \"{item.Path}\"");
                        if (RunHidden("sc.exe", $"delete \"{item.Path}\"") != 0)
                            throw new Exception(Loc.T("E_ScDelete"));
                        break;

                    case LeftoverKind.ScheduledTask:
                        if (RunHidden("schtasks.exe", $"/Delete /TN \"{item.Path}\" /F") != 0)
                            throw new Exception(Loc.T("E_SchtasksDelete"));
                        break;

                    case LeftoverKind.StartupEntry:
                    case LeftoverKind.RegistryValue:
                        if (!SafetyGuard.IsRegistryValueSafeToDelete(item.Path, item.ValueName ?? ""))
                            throw new Exception(Loc.T("E_ProtectedKey"));
                        BackupRegistry(item.Path, result.BackupFolder, ++regIndex);
                        using (var k = RegHelper.Open(item.Path, true))
                            k?.DeleteValue(item.ValueName ?? "", false);
                        break;

                    case LeftoverKind.FirewallRule:
                        RemoveFirewallRule(item.Path, result.BackupFolder);
                        break;

                    case LeftoverKind.RegistryKey:
                        if (!SafetyGuard.IsRegistryKeySafeToDelete(item.Path))
                            throw new Exception(Loc.T("E_ProtectedKey"));
                        BackupRegistry(item.Path, result.BackupFolder, ++regIndex);
                        DeleteRegistryKey(item.Path);
                        break;

                    case LeftoverKind.Folder:
                    case LeftoverKind.File:
                    case LeftoverKind.Shortcut:
                        if (!SafetyGuard.IsPathSafeToDelete(item.Path))
                            throw new Exception(Loc.T("E_ProtectedPath"));
                        if (DeletePath(item.Path))
                        {
                            result.Removed++;
                            itemDone?.Report((item, LeftoverState.Removed, ""));
                            continue;
                        }
                        result.ScheduledForReboot++;
                        itemDone?.Report((item, LeftoverState.AfterRestart, ""));
                        continue;
                }

                result.Removed++;
                Logger.Info($"Removed: {item.Kind} {item.Path} {item.ValueName}");
                itemDone?.Report((item, LeftoverState.Removed, ""));
            }
            catch (Exception ex)
            {
                result.Failed++;
                result.Errors.Add($"{item.Path}: {ex.Message}");
                Logger.Error($"Not removed: {item.Path} — {ex.Message}");
                itemDone?.Report((item, LeftoverState.Failed, ex.Message));
            }
        }

        return result;
    }

    // ───────────── Registry ─────────────

    private static void BackupRegistry(string fullKey, string folder, int index)
    {
        if (!RegHelper.Exists(fullKey)) return;
        var file = Path.Combine(folder, $"registry_{index:000}.reg");
        RunHidden("reg.exe", $"export \"{fullKey}\" \"{file}\" /y /reg:64");
    }

    private static void DeleteRegistryKey(string fullKey)
    {
        var (hive, sub) = RegHelper.Parse(fullKey);
        var idx = sub.LastIndexOf('\\');
        var parentPath = sub[..idx];
        var name = sub[(idx + 1)..];

        using var b = Microsoft.Win32.RegistryKey.OpenBaseKey(hive, Microsoft.Win32.RegistryView.Registry64);
        using var parent = b.OpenSubKey(parentPath, true);
        parent?.DeleteSubKeyTree(name, false);
    }

    // ───────────── Firewall ─────────────

    private static void RemoveFirewallRule(string ruleId, string backupFolder)
    {
        // Back up the rule definition
        try
        {
            using var k = RegHelper.Open(LeftoverScanner.FirewallKey, false);
            var data = k?.GetValue(ruleId)?.ToString();
            if (data != null)
                File.AppendAllText(Path.Combine(backupFolder, "firewall-rules.txt"), $"{ruleId}\t{data}{Environment.NewLine}");
        }
        catch { }

        // Remove through the firewall service so it takes effect immediately
        var id = ruleId.Replace("'", "''");
        int code = RunHidden("powershell.exe",
            $"-NoProfile -ExecutionPolicy Bypass -Command \"Remove-NetFirewallRule -Name '{id}' -ErrorAction Stop\"");
        if (code == 0) return;

        // Fallback: remove the stored rule directly
        using var w = RegHelper.Open(LeftoverScanner.FirewallKey, true);
        if (w == null || !w.GetValueNames().Contains(ruleId, StringComparer.OrdinalIgnoreCase))
            throw new Exception(Loc.T("E_Firewall"));
        w.DeleteValue(ruleId, false);
    }

    // ───────────── Files ─────────────

    /// <summary>true = deleted; false = scheduled for deletion on restart.</summary>
    private static bool DeletePath(string path)
    {
        try
        {
            if (Directory.Exists(path))
                FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            else if (File.Exists(path))
                FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Locked files: delete on the next Windows restart
            Logger.Error($"Could not delete now ({ex.Message}): {path}");
            ScheduleDeleteOnReboot(path);
            return false;
        }
    }

    private const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool MoveFileEx(string lpExistingFileName, string? lpNewFileName, int dwFlags);

    private static void ScheduleDeleteOnReboot(string path)
    {
        if (Directory.Exists(path))
        {
            // Files first, then subfolders (deepest first), then the folder itself
            foreach (var f in Directory.EnumerateFiles(path, "*", System.IO.SearchOption.AllDirectories))
                if (!TryDelete(f)) MoveFileEx(f, null, MOVEFILE_DELAY_UNTIL_REBOOT);

            foreach (var d in Directory.EnumerateDirectories(path, "*", System.IO.SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
                MoveFileEx(d, null, MOVEFILE_DELAY_UNTIL_REBOOT);

            MoveFileEx(path, null, MOVEFILE_DELAY_UNTIL_REBOOT);
        }
        else
        {
            MoveFileEx(path, null, MOVEFILE_DELAY_UNTIL_REBOOT);
        }
        Logger.Info($"Scheduled for deletion on restart: {path}");
    }

    private static bool TryDelete(string file)
    {
        try { File.Delete(file); return true; } catch { return false; }
    }

    // ───────────── Restore point ─────────────

    /// <summary>Creates a Windows System Restore point (System Protection must be on).</summary>
    public static bool CreateRestorePoint(string description)
    {
        var desc = description.Replace("'", "");
        var code = RunHidden("powershell.exe",
            $"-NoProfile -ExecutionPolicy Bypass -Command \"Checkpoint-Computer -Description 'UpRoot: {desc}' -RestorePointType APPLICATION_UNINSTALL\"",
            timeoutMs: 180_000);
        Logger.Info($"Restore point: {(code == 0 ? "created" : "not created")} ({description})");
        return code == 0;
    }

    private static int RunHidden(string file, string args, int timeoutMs = 60_000)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEndAsync();
        p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return -1; }
        return p.ExitCode;
    }
}

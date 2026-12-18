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
                        // 1060 = the service no longer exists (removed meanwhile): that is the wanted result
                        int sc = RunHidden("sc.exe", $"delete \"{item.Path}\"");
                        if (sc != 0 && sc != 1060 && RunHidden("sc.exe", $"query \"{item.Path}\"") != 1060)
                            throw new Exception(Loc.T("E_ScDelete"));
                        break;

                    case LeftoverKind.ScheduledTask:
                        if (RunHidden("schtasks.exe", $"/Delete /TN \"{item.Path}\" /F") != 0 &&
                            RunHidden("schtasks.exe", $"/Query /TN \"{item.Path}\"") == 0)   // still there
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
        // Never delete what could not be backed up
        if (RunHidden("reg.exe", $"export \"{fullKey}\" \"{file}\" /y /reg:64") != 0 || !File.Exists(file))
            throw new Exception(Loc.T("E_RegBackup"));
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
        // Encoded command: rule ids may contain spaces, quotes or $ (they often hold an exe path)
        var id = ruleId.Replace("'", "''");
        var (code, _, _) = PowerShellRunner.Run($"Remove-NetFirewallRule -Name '{id}' -ErrorAction Stop; exit 0", 60_000);
        if (code == 0) return;

        // Fallback: remove the stored rule directly
        using var w = RegHelper.Open(LeftoverScanner.FirewallKey, true);
        if (w == null || !w.GetValueNames().Contains(ruleId, StringComparer.OrdinalIgnoreCase))
            throw new Exception(Loc.T("E_Firewall"));
        w.DeleteValue(ruleId, false);
    }

    // ───────────── Files ─────────────

    /// <summary>true = deleted; false = scheduled for deletion on restart. Throws if neither worked.</summary>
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
            if (!ScheduleDeleteOnReboot(path))
                throw new Exception(Loc.F("E_RebootSchedule", ex.Message));
            return false;
        }
    }

    private const int MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool MoveFileEx(string lpExistingFileName, string? lpNewFileName, int dwFlags);

    /// <summary>
    /// Deletes what it can now and schedules the rest for the next restart.
    /// Junctions and symbolic links inside the folder are NEVER entered: only the link itself is removed,
    /// never the files it points to (e.g. a link to the user's Documents).
    /// Returns false if the folder (or file) itself could not be scheduled.
    /// </summary>
    public static bool ScheduleDeleteOnReboot(string path, Func<string, bool>? schedule = null)
    {
        schedule ??= p => MoveFileEx(p, null, MOVEFILE_DELAY_UNTIL_REBOOT);
        try
        {
            var attr = File.GetAttributes(path);
            if (attr.HasFlag(FileAttributes.Directory) && !attr.HasFlag(FileAttributes.ReparsePoint))
                ScheduleFolderContents(path, schedule);
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex) { Logger.Error($"Reboot delete of {path}: {ex.Message}"); }

        bool ok = schedule(path);
        Logger.Info(ok ? $"Scheduled for deletion on restart: {path}" : $"Could not schedule for deletion: {path}");
        return ok;
    }

    private static void ScheduleFolderContents(string dir, Func<string, bool> schedule)
    {
        IEnumerable<string> entries;
        try { entries = Directory.EnumerateFileSystemEntries(dir).ToList(); }
        catch { return; }

        foreach (var e in entries)
        {
            FileAttributes a;
            try { a = File.GetAttributes(e); } catch { continue; }

            if (a.HasFlag(FileAttributes.ReparsePoint))
            {
                // A link: remove the link only (RemoveDirectory / DeleteFile on a reparse point never touches its target)
                if (a.HasFlag(FileAttributes.Directory)) { try { Directory.Delete(e, false); continue; } catch { } }
                else if (TryDelete(e)) continue;
                schedule(e);
            }
            else if (a.HasFlag(FileAttributes.Directory))
            {
                ScheduleFolderContents(e, schedule);   // children first, the folder after them
                schedule(e);
            }
            else if (!TryDelete(e))
            {
                schedule(e);
            }
        }
    }

    private static bool TryDelete(string file)
    {
        try { File.Delete(file); return true; } catch { return false; }
    }

    // ───────────── Restore point ─────────────

    /// <summary>
    /// Creates a Windows System Restore point (System Protection must be on) and checks that it really exists.
    /// Windows creates at most one restore point per 24 hours and otherwise only writes a warning
    /// (exit code still 0), so the limit is lifted for this one call and the newest sequence number
    /// is compared before and after.
    /// </summary>
    public static bool CreateRestorePoint(string description)
    {
        var desc = BuildRestoreDescription(description);
        var script = $@"
$k = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'
function Last {{ $p = @(Get-ComputerRestorePoint -ErrorAction SilentlyContinue); if ($p.Count -eq 0) {{ 0 }} else {{ ($p | Measure-Object -Property SequenceNumber -Maximum).Maximum }} }}
$err = $null
$before = Last
$old = (Get-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue).SystemRestorePointCreationFrequency
try {{
  Set-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -Value 0 -Type DWord -ErrorAction SilentlyContinue
  Checkpoint-Computer -Description '{desc}' -RestorePointType APPLICATION_UNINSTALL -ErrorAction Stop
}} catch {{ $err = $_.Exception.Message }}
finally {{
  if ($null -eq $old) {{ Remove-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue }}
  else {{ Set-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -Value $old -Type DWord -ErrorAction SilentlyContinue }}
}}
if ($err) {{ Write-Output $err; exit 1 }}
if ((Last) -gt $before) {{ exit 0 }} else {{ Write-Output 'no new restore point'; exit 2 }}
";
        var (code, output, error) = PowerShellRunner.Run(script, 300_000);
        Logger.Info($"Restore point: {(code == 0 ? "created" : $"NOT created (code {code}) {output} {error}")} ({description})");
        return code == 0;
    }

    /// <summary>Safe inside a PowerShell single-quoted string; Windows keeps at most 256 characters.</summary>
    public static string BuildRestoreDescription(string programName)
    {
        var clean = new string(("UpRoot: " + programName).Where(c => !char.IsControl(c)).ToArray());
        if (clean.Length > 200) clean = clean[..200];
        return clean.Replace("'", "''").Replace("\u2018", "").Replace("\u2019", "").Replace("\u201A", "").Replace("\u201B", "");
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

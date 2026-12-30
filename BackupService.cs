using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace UpRoot.Services;

public class BackupInfo : Checkable
{
    public string Folder { get; init; } = "";
    public DateTime Date { get; init; }
    public string ProgramName { get; init; } = "";
    public int ItemCount { get; init; }
    public int RegistryFileCount { get; init; }

    public string DateText => Date.ToString("yyyy-MM-dd HH:mm");
}

/// <summary>Lists and restores the backups made by LeftoverRemover.</summary>
public static class BackupService
{
    public static List<BackupInfo> GetBackups()
    {
        var root = LeftoverRemover.BackupRoot;
        if (!Directory.Exists(root)) return new();

        var list = new List<BackupInfo>();
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            try
            {
                // Folder name: yyyy-MM-dd_HH-mm-ss_ProgramName
                var name = Path.GetFileName(dir);
                DateTime date = Directory.GetCreationTime(dir);
                string program = name;
                if (name.Length > 20 && DateTime.TryParseExact(name[..19], "yyyy-MM-dd_HH-mm-ss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                {
                    date = d;
                    program = name[20..];
                }

                var listFile = Directory.EnumerateFiles(dir, "*.txt").FirstOrDefault();
                int items = listFile == null ? 0 : File.ReadAllLines(listFile).Count(l => l.Trim().Length > 0);

                list.Add(new BackupInfo
                {
                    Folder = dir,
                    Date = date,
                    ProgramName = program,
                    ItemCount = items,
                    RegistryFileCount = Directory.EnumerateFiles(dir, "*.reg").Count()
                });
            }
            catch { }
        }
        return list.OrderByDescending(b => b.Date).ToList();
    }

    /// <summary>Imports every .reg file of the backup. Returns (restored, failed).</summary>
    public static (int ok, int failed) RestoreRegistry(BackupInfo backup)
    {
        int ok = 0, failed = 0;
        foreach (var reg in Directory.EnumerateFiles(backup.Folder, "*.reg").OrderBy(f => f))
        {
            var psi = new ProcessStartInfo("reg.exe", $"import \"{reg}\" /reg:64")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            p.StandardOutput.ReadToEndAsync();
            p.StandardError.ReadToEndAsync();
            // ExitCode throws if the process is still running — a hung import counts as failed
            if (!p.WaitForExit(30_000)) { try { p.Kill(); } catch { } failed++; continue; }
            if (p.ExitCode == 0) ok++; else failed++;
        }
        Logger.Info($"Backup restored: {backup.Folder} — ok {ok}, failed {failed}");
        return (ok, failed);
    }

    public static void Delete(BackupInfo backup)
    {
        Directory.Delete(backup.Folder, true);
        Logger.Info($"Backup deleted: {backup.Folder}");
    }
}

using System.IO;

namespace SamirUninstaller.Services;

/// <summary>
/// Windows Update leftovers, cleaned only with Windows' own mechanisms:
///   • Download cache   — C:\Windows\SoftwareDistribution\Download (update services are stopped first)
///   • Delivery Optimization cache — Delete-DeliveryOptimizationCache
///   • Component store  — DISM /StartComponentCleanup (superseded components in WinSxS)
/// </summary>
public static class UpdateCleanupService
{
    public static string DownloadFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download");

    public static string DeliveryOptimizationFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache");

    public static long DownloadCacheSize() => DriverService.FolderSize(DownloadFolder);
    public static long DeliveryOptimizationSize() => DriverService.FolderSize(DeliveryOptimizationFolder);

    /// <summary>Stops the update services, empties the download cache, starts them again. Returns freed bytes.</summary>
    public static long CleanDownloadCache()
    {
        var dir = DownloadFolder;
        if (!Directory.Exists(dir)) return 0;
        long before = DownloadCacheSize();

        string[] services = { "wuauserv", "bits", "dosvc" };
        foreach (var s in services) PowerShellRunner.RunProgram("net.exe", $"stop {s} /y", 120_000);
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
                try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } catch { }
            foreach (var d in Directory.EnumerateDirectories(dir))
                try { Directory.Delete(d, true); } catch { }
        }
        finally
        {
            foreach (var s in services.Reverse()) PowerShellRunner.RunProgram("net.exe", $"start {s}", 120_000);
        }

        long freed = Math.Max(0, before - DownloadCacheSize());
        Logger.Info($"Windows Update download cache cleaned: {freed} bytes");
        return freed;
    }

    /// <summary>Returns freed bytes (measured), or -1 if it failed.</summary>
    public static long CleanDeliveryOptimization()
    {
        long before = DeliveryOptimizationSize();
        var (code, _, error) = PowerShellRunner.Run("Delete-DeliveryOptimizationCache -Force -ErrorAction Stop", 300_000);
        Logger.Info($"Delivery Optimization cache → {code} {error}");
        if (code != 0) return -1;
        return Math.Max(0, before - DeliveryOptimizationSize());
    }

    /// <summary>DISM component store cleanup. Can take 5–20 minutes. Returns null or an error.</summary>
    public static string? CleanComponentStore()
    {
        var (code, output) = PowerShellRunner.RunProgram("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup /NoRestart", 60 * 60_000);
        Logger.Info($"DISM StartComponentCleanup → {code}");
        // 3010 = success, restart required
        return code is 0 or 3010 ? null : output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? $"DISM {code}";
    }
}

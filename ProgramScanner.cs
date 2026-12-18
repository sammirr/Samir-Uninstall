using Microsoft.Win32;
using SamirUninstaller.Models;

namespace SamirUninstaller.Services;

/// <summary>Reads installed programs from the registry.</summary>
public static class ProgramScanner
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledProgram> GetInstalledPrograms()
    {
        var result = new List<InstalledProgram>();

        // 64-bit, 32-bit (WOW6432Node) and current user
        Read(RegistryHive.LocalMachine, RegistryView.Registry64, true, result);
        Read(RegistryHive.LocalMachine, RegistryView.Registry32, false, result);
        Read(RegistryHive.CurrentUser, RegistryView.Registry64, true, result);

        // The same program may be registered in several places — remove duplicates
        return result
            .GroupBy(p => (p.Name.ToLowerInvariant(), p.Version))
            .Select(g => g.First())
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void Read(RegistryHive hive, RegistryView view, bool is64, List<InstalledProgram> list)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstallKey = baseKey.OpenSubKey(UninstallPath);
            if (uninstallKey == null) return;

            foreach (var subName in uninstallKey.GetSubKeyNames())
            {
                try
                {
                    using var k = uninstallKey.OpenSubKey(subName);
                    if (k == null) continue;

                    var name = k.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    // Skip Windows updates and system components
                    if (Convert.ToInt32(k.GetValue("SystemComponent") ?? 0) == 1) continue;
                    if (k.GetValue("ParentKeyName") != null) continue;
                    var releaseType = k.GetValue("ReleaseType") as string;
                    if (releaseType is "Update" or "Hotfix" or "Security Update") continue;

                    var uninstall = k.GetValue("UninstallString") as string ?? "";
                    if (string.IsNullOrWhiteSpace(uninstall)) continue;

                    bool isMsi = Convert.ToInt32(k.GetValue("WindowsInstaller") ?? 0) == 1
                                 || uninstall.Contains("msiexec", StringComparison.OrdinalIgnoreCase);

                    var p = new InstalledProgram
                    {
                        Name = name.Trim(),
                        Publisher = (k.GetValue("Publisher") as string ?? "").Trim(),
                        Version = (k.GetValue("DisplayVersion") as string ?? "").Trim(),
                        InstallLocation = (k.GetValue("InstallLocation") as string ?? "").Trim().Trim('"'),
                        InstallDateRaw = k.GetValue("InstallDate") as string ?? "",
                        UninstallString = uninstall,
                        QuietUninstallString = k.GetValue("QuietUninstallString") as string ?? "",
                        DisplayIconPath = k.GetValue("DisplayIcon") as string ?? "",
                        EstimatedSizeKb = Convert.ToInt64(k.GetValue("EstimatedSize") ?? 0),
                        Is64Bit = is64,
                        IsMsi = isMsi,
                        MsiProductCode = isMsi && subName.StartsWith('{') ? subName : "",
                        Hive = hive,
                        View = view,
                        SubKeyName = subName,
                        RegistryKeyPath = $"{(hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU")}\\{UninstallPath}\\{subName}"
                    };

                    p.Icon = IconHelper.GetIcon(p);
                    list.Add(p);
                }
                catch { /* corrupted key — skip */ }
            }
        }
        catch { /* access denied */ }
    }
}

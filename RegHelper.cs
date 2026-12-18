using Microsoft.Win32;

namespace SamirUninstaller.Services;

/// <summary>
/// Registry paths are stored as full text, e.g. "HKLM\SOFTWARE\WOW6432Node\X".
/// They are always opened with the 64-bit view so WOW6432Node resolves correctly.
/// </summary>
public static class RegHelper
{
    public static string ToFullPath(RegistryHive hive, RegistryView view, string subPath)
    {
        var root = hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";

        // In the 32-bit view HKLM\SOFTWARE is really HKLM\SOFTWARE\WOW6432Node
        if (hive == RegistryHive.LocalMachine && view == RegistryView.Registry32 &&
            subPath.StartsWith("SOFTWARE", StringComparison.OrdinalIgnoreCase) &&
            !subPath.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase))
        {
            subPath = "SOFTWARE\\WOW6432Node" + subPath["SOFTWARE".Length..];
        }

        return root + "\\" + subPath;
    }

    public static (RegistryHive hive, string subPath) Parse(string fullPath)
    {
        var idx = fullPath.IndexOf('\\');
        var root = fullPath[..idx].ToUpperInvariant();
        var sub = fullPath[(idx + 1)..];
        var hive = root switch
        {
            "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            _ => throw new ArgumentException("Unknown registry root: " + root)
        };
        return (hive, sub);
    }

    public static RegistryKey? Open(string fullPath, bool writable)
    {
        var (hive, sub) = Parse(fullPath);
        var b = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        return b.OpenSubKey(sub, writable);
    }

    public static bool Exists(string fullPath)
    {
        try { using var k = Open(fullPath, false); return k != null; }
        catch { return false; }
    }
}

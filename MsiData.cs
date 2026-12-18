using Microsoft.Win32;

namespace SamirUninstaller.Services;

/// <summary>
/// Reads Windows Installer (MSI) registration data. For MSI products Windows records the
/// "key path" (a file or a registry value) of every component the product installed.
/// Components shared with other products are skipped.
/// </summary>
public static class MsiData
{
    public record KeyPath(bool IsRegistry, string Path, string? ValueName);

    private const string UserDataPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData";

    /// <summary>{GUID} → packed form used by Windows Installer.</summary>
    public static string PackGuid(string guid)
    {
        var g = guid.Trim('{', '}').Replace("-", "");
        if (g.Length != 32) return "";
        static string Rev(string s) => new(s.Reverse().ToArray());
        var sb = new System.Text.StringBuilder(32);
        sb.Append(Rev(g[..8])).Append(Rev(g[8..12])).Append(Rev(g[12..16]));
        for (int i = 16; i < 32; i += 2) sb.Append(g[i + 1]).Append(g[i]);
        return sb.ToString().ToUpperInvariant();
    }

    /// <summary>Key paths of components that belong ONLY to this product.</summary>
    public static List<KeyPath> GetOwnedKeyPaths(string productCode)
    {
        var result = new List<KeyPath>();
        var packed = PackGuid(productCode);
        if (packed == "") return result;

        try
        {
            using var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var userData = b.OpenSubKey(UserDataPath);
            if (userData == null) return result;

            foreach (var sid in userData.GetSubKeyNames())
            {
                using var comps = userData.OpenSubKey(sid + @"\Components");
                if (comps == null) continue;

                foreach (var compName in comps.GetSubKeyNames())
                {
                    try
                    {
                        using var comp = comps.OpenSubKey(compName);
                        if (comp == null) continue;
                        var names = comp.GetValueNames();

                        // Owned by exactly one product, and that product is ours
                        if (names.Length != 1 || !names[0].Equals(packed, StringComparison.OrdinalIgnoreCase)) continue;

                        var data = comp.GetValue(names[0]) as string;
                        var kp = Parse(data);
                        if (kp != null) result.Add(kp);
                    }
                    catch { }
                }
            }
        }
        catch { }
        return result;
    }

    /// <summary>
    /// "C:\Dir\file.dll" → file; "02:\SOFTWARE\X\Value" → registry (HKLM).
    /// Root codes: 00 HKCR, 01 HKCU, 02 HKLM, 03 HKU (+20 = 64-bit).
    /// </summary>
    public static KeyPath? Parse(string? data)
    {
        if (string.IsNullOrWhiteSpace(data) || data.Length < 4) return null;

        // File / folder
        if (char.IsLetter(data[0]) && data[1] == ':' && data[2] == '\\')
            return new KeyPath(false, data.TrimEnd('\\'), null);

        // Registry
        if (char.IsDigit(data[0]) && char.IsDigit(data[1]) && data[2] == ':' && data[3] == '\\')
        {
            int code = int.Parse(data[..2]);
            bool is64 = code >= 20;
            int root = code % 20;
            var rest = data[4..];
            if (rest.Length == 0) return null;

            // Last segment is the value name ("" when the path ends with '\')
            string key, value;
            if (rest.EndsWith('\\')) { key = rest.TrimEnd('\\'); value = ""; }
            else
            {
                int i = rest.LastIndexOf('\\');
                if (i < 0) return null;
                key = rest[..i];
                value = rest[(i + 1)..];
            }

            string full;
            switch (root)
            {
                case 0: // HKCR → machine classes
                    full = is64 ? @"HKLM\SOFTWARE\Classes\" + key : @"HKLM\SOFTWARE\WOW6432Node\Classes\" + key;
                    break;
                case 1:
                    full = @"HKCU\" + key;
                    break;
                case 2:
                    if (!is64 && key.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase) &&
                        !key.StartsWith(@"SOFTWARE\Classes", StringComparison.OrdinalIgnoreCase) &&
                        Environment.Is64BitOperatingSystem)
                        full = @"HKLM\SOFTWARE\WOW6432Node\" + key["SOFTWARE\\".Length..];
                    else
                        full = @"HKLM\" + key;
                    break;
                default:
                    return null; // HKU — skip
            }
            return new KeyPath(true, full, value);
        }
        return null;
    }
}

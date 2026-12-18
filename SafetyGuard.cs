using System.IO;

namespace SamirUninstaller.Services;

/// <summary>
/// Paths and keys that must never be deleted. The scanner never lists them,
/// and the remover checks again right before deleting.
/// </summary>
public static class SafetyGuard
{
    private static readonly HashSet<string> ProtectedFolders = BuildProtectedFolders();

    // Folders/keys with these names are shared by many programs
    private static readonly HashSet<string> SharedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "Common Files", "Microsoft Shared", "Classes", "Policies",
        "WOW6432Node", "Wow6432Node", "Clients", "RegisteredApplications", "Intel", "Packages",
        "Temp", "Programs", "Startup", "Desktop", "Documents", "Downloads", "Microsoft.NET",
        "dotnet", "WindowsApps", "Installer", "Package Cache", "Google", "Mozilla",
        "Apple", "Adobe", "NVIDIA", "NVIDIA Corporation", "AMD", "Realtek", "Steam",
        "Python", "Java", "Oracle", "Samsung", "ODBC", "Khronos", "Wow64"
    };

    private static HashSet<string> BuildProtectedFolders()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(Environment.SpecialFolder f)
        {
            var p = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(p)) set.Add(Norm(p));
        }

        Add(Environment.SpecialFolder.Windows);
        Add(Environment.SpecialFolder.System);
        Add(Environment.SpecialFolder.SystemX86);
        Add(Environment.SpecialFolder.ProgramFiles);
        Add(Environment.SpecialFolder.ProgramFilesX86);
        Add(Environment.SpecialFolder.CommonProgramFiles);
        Add(Environment.SpecialFolder.CommonProgramFilesX86);
        Add(Environment.SpecialFolder.CommonApplicationData);
        Add(Environment.SpecialFolder.ApplicationData);
        Add(Environment.SpecialFolder.LocalApplicationData);
        Add(Environment.SpecialFolder.UserProfile);
        Add(Environment.SpecialFolder.Desktop);
        Add(Environment.SpecialFolder.CommonDesktopDirectory);
        Add(Environment.SpecialFolder.MyDocuments);
        Add(Environment.SpecialFolder.StartMenu);
        Add(Environment.SpecialFolder.CommonStartMenu);
        Add(Environment.SpecialFolder.Programs);
        Add(Environment.SpecialFolder.CommonPrograms);
        Add(Environment.SpecialFolder.Startup);
        Add(Environment.SpecialFolder.CommonStartup);

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        set.Add(Norm(Path.Combine(Path.GetDirectoryName(local) ?? local, "LocalLow")));
        set.Add(Norm(Path.GetTempPath()));
        set.Add(Norm(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\"));
        set.Add(Norm(@"C:\Users"));
        return set;
    }

    public static string Norm(string path) =>
        string.IsNullOrWhiteSpace(path)
            ? ""
            : Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static bool IsSharedName(string name) => SharedNames.Contains(name.Trim());

    /// <summary>Is it safe to delete this file/folder?</summary>
    public static bool IsPathSafeToDelete(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full;
        try { full = Norm(path); } catch { return false; }

        if (full == "" || ProtectedFolders.Contains(full)) return false;

        // Never touch anything inside the Windows folder
        var win = Norm(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (win != "" && full.StartsWith(win + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;

        // Drive root or a very short path
        if (full.Length <= 3) return false;

        // Shared name (e.g. ...\Common Files, ...\Microsoft)
        if (IsSharedName(Path.GetFileName(full))) return false;

        return true;
    }

    private static readonly string[] ProtectedRegistryPrefixes =
    {
        @"HKLM\SYSTEM\CurrentControlSet\Control",
        @"HKLM\SOFTWARE\Microsoft\Windows NT",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",   // the key itself (not its values)
    };

    /// <summary>Is it safe to delete this whole registry key?</summary>
    public static bool IsRegistryKeySafeToDelete(string fullKey)
    {
        var parts = fullKey.Split('\\', StringSplitOptions.RemoveEmptyEntries);

        // Must be at least HKxx\Software\Something
        if (parts.Length < 3) return false;

        // Last part is a shared name (like Software\Microsoft) — no
        if (IsSharedName(parts[^1])) return false;

        // The "Uninstall" key itself or the Software root
        if (parts[^1].Equals("Uninstall", StringComparison.OrdinalIgnoreCase)) return false;
        if (parts[^1].Equals("Software", StringComparison.OrdinalIgnoreCase)) return false;

        foreach (var p in ProtectedRegistryPrefixes)
            if (fullKey.Equals(p, StringComparison.OrdinalIgnoreCase)) return false;

        // Classes (file associations, CLSIDs) — not touched in this version
        if (parts.Any(x => x.Equals("Classes", StringComparison.OrdinalIgnoreCase))) return false;

        return true;
    }
}

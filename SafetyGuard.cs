using System.IO;

namespace UpRoot.Services;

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
        "Python", "Java", "Oracle", "Samsung", "ODBC", "Khronos", "Wow64",
        "Rasura", "SamirUninstaller", "Samir Uninstaller", "Program Files", "Program Files (x86)", "ProgramData", "AppData",
        "Local", "LocalLow", "Roaming", "Users", "Public", "System32", "SysWOW64", "drivers"
    };

    // Core Microsoft keys under SOFTWARE\Microsoft that are never deleted
    private static readonly HashSet<string> CoreMicrosoftKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Windows NT", "Windows Defender", "Windows Defender Security Center", "Windows Search",
        "Windows Media Foundation", "Windows Media Player NSS", "Windows Media Device Manager", "WindowsRuntime",
        "WindowsUpdate", "Windows Portable Devices", "Windows Photo Viewer", "Windows Script Host",
        "Windows Mail", "Windows Kits", "Cryptography", ".NETFramework", "NET Framework Setup", "ASP.NET",
        "Internet Explorer", "Edge", "EdgeUpdate", "EdgeWebView", "Active Setup", "Command Processor", "Ole",
        "Rpc", "SystemCertificates", "EnterpriseCertificates", "DirectX", "DirectDraw", "Direct3D",
        "DirectInput", "DirectPlay", "DirectShow", "Speech", "Speech_OneCore", "Tracing", "Wbem", "WBEM",
        "Fusion", "MSBuild", "VisualStudio", "DevDiv", "VSCommon", "VisualStudio Installer",
        "PolicyManager", "Input", "InputMethod", "CTF", "Ctf", "Multimedia", "Shared Tools",
        "Advanced INF Setup", "IdentityStore", "IdentityCRL", "SecurityManager", "Driver Signing", "RADAR",
        "SQMClient", "Dfrg", "COM3", "Clipboard", "Personalization", "TabletTip", "Office", "OneDrive",
        "Provisioning", "Rpc", "Security Center", "Shell", "SyncMgr", "TermServLicensing", "Transaction Server",
        "Tpm", "UEV", "Virtual Machine", "WAB", "Wisp", "WSDAPI", "WcmSvc", "Wlansvc", "Workplace",
        "WindowsStore", "WindowsSelfHost", "Windows Error Reporting", "Windows Embedded", "MSMQ", "MSDTC",
        "MSF", "MTF", "MTFFuzzyDS", "MTFInputType", "MTFKeyboardMappings", "Ime", "IMEJP", "IMEKR", "IMETC",
        "Lfsvc", "LanguageOverlay", "MdmCommon", "Mobility", "Ncd", "NetSh", "Network", "Non-Driver Signing",
        "Notepad", "PCHealth", "PeerDist", "PeerNet", "Phone", "Photos", "PolicyPlatform", "PowerShell",
        "Print", "RAS AutoDial", "Reliability Analysis", "RemoteAccess", "SchedulingAgent", "Sensors",
        "ServerManager", "Software Protection Platform", "SoftwareProtectionPlatform", "Storage",
        "StorageManagement", "StrongName", "Sysprep", "SystemSettings", "Tracing", "Updates", "UPnP Control Point",
        "UPnP Device Host", "UserManager", "WIMMount", "WindowsInkWorkspace", "XAML", "Xbox", "XboxLive",
        "AppServiceProtocols", "AppV", "Assistance", "BestPractices", "Bluetooth", "Cryptography",
        "DataAccess", "DataCollection", "DeviceReg", "Diagnostics", "DRM", "EAPSIMMethods", "ESENT",
        "Feeds", "FTH", "GameInput", "Help", "HTMLHelp", "InboxApps", "Install", "MediaPlayer", "MMC",
        "Mobile", "MSDeploy", "MSLicensing", "NetFramework", "ProductOptions", "RestartManager", "WinTrust",
        "Wow64", "Lsa", "SideBySide", "Terminal Server Client", "Spelling", "Speech Virtual"
    };

    // Common file extensions — never deleted as Classes\.ext keys
    private static readonly HashSet<string> CommonExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".lnk", ".url", ".txt", ".log", ".ini", ".inf", ".cfg", ".bat", ".cmd", ".ps1",
        ".vbs", ".js", ".jse", ".wsf", ".reg", ".msi", ".msp", ".msu", ".com", ".scr", ".cpl", ".ocx", ".ico",
        ".cur", ".ani", ".zip", ".rar", ".7z", ".tar", ".gz", ".cab", ".iso", ".img", ".jpg", ".jpeg", ".png",
        ".gif", ".bmp", ".tif", ".tiff", ".webp", ".svg", ".heic", ".mp3", ".wav", ".wma", ".flac", ".aac",
        ".m4a", ".ogg", ".mp4", ".mkv", ".avi", ".wmv", ".mov", ".webm", ".m4v", ".htm", ".html", ".mht",
        ".xml", ".json", ".css", ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".csv", ".ppt", ".pptx", ".rtf",
        ".odt", ".ods", ".odp", ".xps", ".oxps", ".epub", ".ttf", ".otf", ".fon", ".py", ".java", ".c", ".cpp",
        ".h", ".cs", ".md", ".hta", ".chm", ".hlp", ".theme", ".deskthemepack", ".library-ms", ".search-ms",
        ".appx", ".msix", ".appxbundle", ".msixbundle", ".cer", ".crt", ".pfx", ".p12", ".vhd", ".vhdx", ".dat",
        ".bin", ".tmp", ".bak", ".db"
    };

    // Classes\<Name> keys that are system-wide containers or core file types
    private static readonly HashSet<string> ProtectedClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CLSID", "Interface", "TypeLib", "AppID", "*", "Directory", "Folder", "Drive", "AllFilesystemObjects",
        "Applications", "SystemFileAssociations", "exefile", "lnkfile", "batfile", "cmdfile", "txtfile",
        "comfile", "dllfile", "regfile", "inifile", "htmlfile", "http", "https", "mailto", "ftp", "file",
        "Installer", "Local Settings", "MIME", "PROTOCOLS", "WOW6432Node", "Wow6432Node", "Network", "Unknown",
        "InternetShortcut", "Msi.Package", "Msi.Patch", "Microsoft.PowerShellScript.1", "VBSFile", "JSFile",
        "WSFFile", "CompressedFolder", "DesktopBackground", "LibraryFolder", "Printers", "ShellEx",
        "SystemFileAssociations", "Component Categories", "FileType", "Media Type", "MediaFoundation",
        "DirectShow", "Filter", "Licenses", "PackagedCom", "Extensions", "ActivatableClasses", "AppX"
    };

    // Containers under Classes that may hold app-specific shell verbs / handlers
    private static readonly string[] ShellContainers =
    {
        "*", "Directory", @"Directory\Background", "Folder", "Drive", "AllFilesystemObjects", "DesktopBackground"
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
        Add(Environment.SpecialFolder.DesktopDirectory);
        Add(Environment.SpecialFolder.CommonDesktopDirectory);
        Add(Environment.SpecialFolder.MyDocuments);
        Add(Environment.SpecialFolder.CommonDocuments);
        Add(Environment.SpecialFolder.StartMenu);
        Add(Environment.SpecialFolder.CommonStartMenu);
        Add(Environment.SpecialFolder.Programs);
        Add(Environment.SpecialFolder.CommonPrograms);
        Add(Environment.SpecialFolder.Startup);
        Add(Environment.SpecialFolder.CommonStartup);

        // The user's own content folders
        Add(Environment.SpecialFolder.MyPictures);
        Add(Environment.SpecialFolder.MyMusic);
        Add(Environment.SpecialFolder.MyVideos);
        Add(Environment.SpecialFolder.Favorites);
        Add(Environment.SpecialFolder.CommonPictures);
        Add(Environment.SpecialFolder.CommonMusic);
        Add(Environment.SpecialFolder.CommonVideos);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
        {
            foreach (var sub in new[] { "Downloads", "OneDrive", "Saved Games", "Contacts", "Links", "Searches", "3D Objects" })
                set.Add(Norm(Path.Combine(profile, sub)));
            set.Add(Norm(Path.Combine(Path.GetDirectoryName(profile) ?? profile, "Public")));
        }
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrEmpty(oneDrive)) set.Add(Norm(oneDrive));

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
        {
            set.Add(Norm(Path.Combine(Path.GetDirectoryName(local) ?? local, "LocalLow")));
            set.Add(Norm(Path.Combine(local, "Programs")));
            set.Add(Norm(Path.Combine(local, "Packages")));
        }
        set.Add(Norm(Path.GetTempPath()));
        set.Add(Norm(Path.GetPathRoot(Environment.SystemDirectory) is { Length: > 0 } r ? r : @"C:\"));
        set.Add(Norm(@"C:\Users"));
        set.Add(Norm(Logger.DataRoot));
        foreach (var old in LegacyMigration.OldDataRoots) set.Add(Norm(old));   // data of earlier names
        set.Remove("");
        return set;
    }

    private static readonly string[] OwnUserFolders =
    {
        Norm(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UpRoot")),
        Norm(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UpRoot")),
    };

    public static string Norm(string path) =>
        string.IsNullOrWhiteSpace(path)
            ? ""
            : Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static bool IsSharedName(string name) => SharedNames.Contains(name.Trim());

    public static bool IsCommonExtension(string ext) => CommonExtensions.Contains(ext);

    /// <summary>Is "child" equal to or inside "parent"? (both normalized)</summary>
    public static bool IsSameOrInside(string child, string parent) =>
        parent != "" && (child.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
                         child.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    /// <summary>Is it safe to delete this file/folder?</summary>
    public static bool IsPathSafeToDelete(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full;
        try { full = Norm(path); } catch { return false; }

        if (full == "" || ProtectedFolders.Contains(full)) return false;

        // Never touch anything inside the Windows folder
        var win = Norm(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (win != "" && IsSameOrInside(full, win)) return false;

        // Never touch our own data (backups, traces, logs)
        if (IsSameOrInside(full, Norm(Logger.DataRoot))) return false;
        foreach (var old in LegacyMigration.OldDataRoots)
            if (IsSameOrInside(full, Norm(old))) return false;
        // Our per-user folders (settings, sounds, crash log). Matched by full path, not by name,
        // so another program that happens to be called "Uproot" can still be cleaned up.
        foreach (var own in OwnUserFolders)
            if (IsSameOrInside(full, own)) return false;

        // Never touch the running UpRoot itself
        var self = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(self))
        {
            var selfDir = Norm(Path.GetDirectoryName(self) ?? "");
            if (IsSameOrInside(Norm(self), full) || (selfDir != "" && IsSameOrInside(selfDir, full))) return false;
        }

        // Drive root or a very short path
        if (full.Length <= 3) return false;

        // Shared name (e.g. ...\Common Files, ...\Microsoft)
        if (IsSharedName(Path.GetFileName(full))) return false;

        // Never a folder that contains a protected folder (e.g. a user profile)
        foreach (var p in ProtectedFolders)
            if (IsSameOrInside(p, full)) return false;

        return true;
    }

    /// <summary>Is it safe to delete this whole registry key?</summary>
    public static bool IsRegistryKeySafeToDelete(string fullKey)
    {
        var parts = fullKey.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return false;

        var root = parts[0].ToUpperInvariant();
        if (root is not ("HKLM" or "HKCU")) return false;

        // One exception outside SOFTWARE: a single event log source (…\EventLog\<Log>\<Source>), never a log itself
        if (root == "HKLM" && IsEventLogSourceKey(parts)) return true;

        // Only SOFTWARE is ever touched (services are removed with sc.exe, never by key)
        if (!parts[1].Equals("SOFTWARE", StringComparison.OrdinalIgnoreCase)) return false;

        // Skip WOW6432Node so the rules below apply to the 32-bit view too
        int i = 2;
        if (parts[i].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase))
        {
            i++;
            if (parts.Length <= i) return false;
        }

        var rest = parts.Skip(i).ToArray();
        if (rest.Length == 0) return false;

        if (rest[0].Equals("Classes", StringComparison.OrdinalIgnoreCase))
            return IsClassesKeySafe(rest.Skip(1).ToArray());

        if (rest[0].Equals("Microsoft", StringComparison.OrdinalIgnoreCase))
            return IsMicrosoftKeySafe(rest.Skip(1).ToArray());

        if (rest[0].Equals("Policies", StringComparison.OrdinalIgnoreCase)) return false;
        if (rest[0].Equals("RegisteredApplications", StringComparison.OrdinalIgnoreCase)) return false;
        // Clients\<Type>\<Name> (e.g. a browser's StartMenuInternet entry)
        if (rest[0].Equals("Clients", StringComparison.OrdinalIgnoreCase))
            return rest.Length == 3 && !IsSharedName(rest[2]) &&
                   !rest[2].Equals("IEXPLORE.EXE", StringComparison.OrdinalIgnoreCase) &&
                   !rest[2].Equals("Microsoft Edge", StringComparison.OrdinalIgnoreCase) &&
                   !rest[2].Equals("Microsoft Outlook", StringComparison.OrdinalIgnoreCase) &&
                   !rest[2].Equals("Hotmail", StringComparison.OrdinalIgnoreCase);

        // SOFTWARE\Vendor or deeper: the leaf must not be a shared name
        if (IsSharedName(rest[^1])) return false;
        if (rest.Length == 1 && IsSharedName(rest[0])) return false;

        return true;
    }

    // Keys that are lists of per-program values — single values may be removed, never the key
    private static readonly string[] ValueListKeys =
    {
        @"\Microsoft\Windows\CurrentVersion\Run",
        @"\Microsoft\Windows\CurrentVersion\RunOnce",
        @"\Microsoft\Windows\Shell\MuiCache",
        @"\AppCompatFlags\Compatibility Assistant\Store",
        @"\AppCompatFlags\Layers",
        @"\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved",
        @"\RegisteredApplications",
    };

    private static readonly HashSet<string> CoreEventSources = new(StringComparer.OrdinalIgnoreCase)
    {
        "Application", "System", "Security", "Setup", "EventLog", "Microsoft-Windows-Security-Auditing", "Service Control Manager",
        "Windows Error Reporting", "Application Error", "Application Hang", "MsiInstaller", "Microsoft-Windows-Winlogon",
        "Wininit", "Winlogon", "VSS", "ESENT", "SceCli", "Userenv", "User32", "volsnap", "disk", "Ntfs", "Tcpip", "Dhcp", "WMI"
    };

    /// <summary>HKLM\SYSTEM\CurrentControlSet\Services\EventLog\{Log}\{Source} — exactly that depth, not a Windows source.</summary>
    public static bool IsEventLogSourceKey(string[] parts) =>
        parts.Length == 7 &&
        parts[1].Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) &&
        parts[2].Equals("CurrentControlSet", StringComparison.OrdinalIgnoreCase) &&
        parts[3].Equals("Services", StringComparison.OrdinalIgnoreCase) &&
        parts[4].Equals("EventLog", StringComparison.OrdinalIgnoreCase) &&
        !parts[6].Equals(parts[5], StringComparison.OrdinalIgnoreCase) &&
        !CoreEventSources.Contains(parts[6]) && !IsSharedName(parts[6]) &&
        !parts[6].StartsWith("Microsoft-Windows-", StringComparison.OrdinalIgnoreCase);

    /// <summary>Is it safe to delete this single registry value?</summary>
    public static bool IsRegistryValueSafeToDelete(string fullKey, string valueName)
    {
        if (string.IsNullOrWhiteSpace(fullKey)) return false;
        var root = fullKey.Split('\\')[0].ToUpperInvariant();
        if (root is not ("HKLM" or "HKCU")) return false;
        if (fullKey.StartsWith(@"HKLM\SYSTEM", StringComparison.OrdinalIgnoreCase)) return false;

        foreach (var list in ValueListKeys)
            if (fullKey.EndsWith(list, StringComparison.OrdinalIgnoreCase)) return true;

        // Classes\.ext (default value pointing to a ProgID) and Classes\.ext\OpenWithProgids
        var parts = fullKey.Split('\\');
        int ci = Array.FindIndex(parts, x => x.Equals("Classes", StringComparison.OrdinalIgnoreCase));
        if (ci > 0 && ci + 1 < parts.Length && parts[ci + 1].StartsWith('.'))
        {
            var ext = parts[ci + 1];
            if (parts.Length == ci + 2) return valueName == "" && !CommonExtensions.Contains(ext);
            if (parts.Length == ci + 3 && parts[ci + 2].Equals("OpenWithProgids", StringComparison.OrdinalIgnoreCase))
                return valueName != "";
            return false;
        }

        // Any value inside a key we would be allowed to delete completely
        return IsRegistryKeySafeToDelete(fullKey);
    }

    private static bool IsMicrosoftKeySafe(string[] r)
    {
        if (r.Length == 0) return false;

        // Microsoft\Tracing\{exe}_RASAPI32 / _RASMANCS (one program's network trace settings)
        if (r[0].Equals("Tracing", StringComparison.OrdinalIgnoreCase))
            return r.Length == 2 && r[1].Length > 9 &&
                   (r[1].EndsWith("_RASAPI32", StringComparison.OrdinalIgnoreCase) || r[1].EndsWith("_RASMANCS", StringComparison.OrdinalIgnoreCase));

        // SOFTWARE\Microsoft\Windows\CurrentVersion\(Uninstall|App Paths)\<one key>
        if (r[0].Equals("Windows", StringComparison.OrdinalIgnoreCase))
        {
            return r.Length == 4 &&
                   r[1].Equals("CurrentVersion", StringComparison.OrdinalIgnoreCase) &&
                   (r[2].Equals("Uninstall", StringComparison.OrdinalIgnoreCase) ||
                    r[2].Equals("App Paths", StringComparison.OrdinalIgnoreCase));
        }

        if (CoreMicrosoftKeys.Contains(r[0])) return false;
        return !IsSharedName(r[^1]);
    }

    private static bool IsClassesKeySafe(string[] r)
    {
        if (r.Length == 0) return false;

        // Classes\CLSID\{GUID} (exactly)
        if (r[0].Equals("CLSID", StringComparison.OrdinalIgnoreCase))
            return r.Length == 2 && IsGuid(r[1]);

        // Classes\WOW6432Node\CLSID\{GUID}
        if (r[0].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase))
            return r.Length == 3 && r[1].Equals("CLSID", StringComparison.OrdinalIgnoreCase) && IsGuid(r[2]);

        // Classes\Applications\<app.exe>
        if (r[0].Equals("Applications", StringComparison.OrdinalIgnoreCase))
            return r.Length == 2 && r[1].EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

        // Shell verbs / handlers: Classes\<container>\shell\<Verb> or ...\shellex\<Type>\<Name>
        var joined = string.Join("\\", r);
        foreach (var c in ShellContainers.OrderByDescending(x => x.Length))   // "Directory\\Background" before "Directory"
        {
            if (!joined.StartsWith(c + "\\", StringComparison.OrdinalIgnoreCase)) continue;
            var tail = joined[(c.Length + 1)..].Split('\\');
            if (tail.Length == 2 && tail[0].Equals("shell", StringComparison.OrdinalIgnoreCase))
                return !IsCoreVerb(tail[1]);
            if (tail.Length == 3 && tail[0].Equals("shellex", StringComparison.OrdinalIgnoreCase))
                return !tail[2].StartsWith("{", StringComparison.Ordinal) || IsGuid(tail[2]);
            return false;
        }

        // Classes\<ProgID / protocol / .ext> (exactly one level)
        if (r.Length != 1) return false;
        var name = r[0];
        if (ProtectedClassNames.Contains(name)) return false;
        if (name.StartsWith('.') && CommonExtensions.Contains(name)) return false;
        if (name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("AppX", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static bool IsCoreVerb(string verb) =>
        verb is "open" or "opennew" or "edit" or "print" or "printto" or "runas" or "runasuser" or "find"
            or "explore" or "cmd" or "Powershell" or "pintohome" or "properties";

    private static bool IsGuid(string s) =>
        s.Length == 38 && s[0] == '{' && s[^1] == '}' && Guid.TryParse(s, out _);
}

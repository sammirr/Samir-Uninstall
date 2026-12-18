using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SamirUninstaller.Models;

namespace SamirUninstaller.Services;

/// <summary>
/// Finds everything a program left (or will leave) on the system.
///
/// It is used twice for one uninstall (see <see cref="UninstallSession"/>):
///   1) BEFORE the uninstaller runs — a "fingerprint" while the program is still complete
///      (install folder, exe names, MSI component list, COM classes, services, shortcuts…)
///   2) AFTER the uninstaller — whatever from the fingerprint still exists is a leftover,
///      plus anything new the second scan finds.
/// A trace recorded at install time (Traced install) is added on top with exact items.
/// </summary>
public class LeftoverScanner
{
    private readonly InstalledProgram _p;
    private readonly List<string> _nameKeys;
    private readonly string _publisherKey;
    private readonly string _installDir;            // normalized, "" if unknown
    private readonly bool _installDirExplicit;      // from InstallLocation (not inferred)
    private readonly HashSet<string> _exeNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string dir, string name)> _otherDirs;
    private readonly HashSet<string> _foundClsids = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _foundProgIds = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, LeftoverItem> _found = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "windows", "update", "driver", "drivers", "app", "apps", "tool", "tools",
        "the", "for", "and", "pro", "free", "setup", "software", "inc", "corporation", "corp",
        "llc", "ltd", "version", "edition", "x64", "x86", "64-bit", "32-bit", "bit", "runtime",
        "system", "service", "services", "manager", "player", "client", "studio", "office", "plus",
        "sdk", "redistributable", "visual", "data", "common", "program", "programs", "file", "files",
        "game", "games", "launcher", "helper", "installer", "uninstaller", "beta", "preview", "build"
    };

    // Exe names used by many different programs — never used as evidence on their own
    private static readonly HashSet<string> GenericExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "update", "updater", "setup", "install", "installer", "uninstall", "uninstaller", "uninst", "launcher",
        "helper", "elevate", "crashreporter", "crashpad_handler", "crash_reporter", "notification_helper",
        "vc_redist.x64", "vc_redist.x86", "vcredist_x64", "vcredist_x86", "dxsetup", "dotnetfx", "squirrel",
        "app", "main", "start", "run", "service", "server", "client", "agent", "host", "daemon", "tray",
        "browser", "game", "game_launcher", "unitycrashhandler64", "unitycrashhandler32", "ue4prereqsetup_x64",
        "createdump", "7z", "7za", "python", "pythonw", "java", "javaw", "node", "cmd", "powershell",
        "rundll32", "regsvr32", "msiexec", "explorer"
    };

    private static readonly HashSet<string> GenericFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "bin64", "bin32", "x64", "x86", "uninstall", "uninstaller", "uninst", "resources", "assets",
        "icons", "icon", "res", "lib", "app", "current", "program", "release", "win64", "win32", "data", "_uninst"
    };

    /// <param name="others">All other installed programs — their folders are protected.</param>
    public LeftoverScanner(InstalledProgram program, IEnumerable<InstalledProgram>? others = null)
    {
        _p = program;
        _nameKeys = BuildNameKeys(program.Name);
        _publisherKey = CleanPublisher(program.Publisher);

        (_installDir, _installDirExplicit) = ResolveInstallDir(program);

        if (_installDir != "" && Directory.Exists(_installDir))
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(_installDir, "*.exe", new EnumerationOptions
                         { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 }).Take(300))
                {
                    var exe = Path.GetFileName(f);
                    var bare = Path.GetFileNameWithoutExtension(exe);
                    if (bare.Length >= 4 && !GenericExeNames.Contains(bare) &&
                        !bare.StartsWith("unins", StringComparison.OrdinalIgnoreCase))
                        _exeNames.Add(exe);
                }
            }
            catch { }
        }

        _otherDirs = (others ?? Enumerable.Empty<InstalledProgram>())
            .Where(o => !ReferenceEquals(o, program) && !(o.Hive == program.Hive && o.View == program.View && o.SubKeyName == program.SubKeyName))
            .Select(o => (dir: SafeNorm(o.InstallLocation), name: o.Name))
            .Where(t => t.dir != "" && SafetyGuard.IsPathSafeToDelete(t.dir))
            .ToList();
    }

    public string InstallDir => _installDir;

    // ───────────────────────── Public scan ─────────────────────────

    public List<LeftoverItem> Scan(IProgress<string>? progress = null, bool includeTrace = true)
    {
        _found = new(StringComparer.OrdinalIgnoreCase);
        _foundClsids.Clear();
        _foundProgIds.Clear();

        Step(progress, "ScanInstallDir", ScanInstallDir);
        Step(progress, "ScanFiles", ScanFileRoots);
        Step(progress, "ScanShortcuts", ScanShortcuts);
        Step(progress, "ScanRegistry", ScanRegistryByName);
        Step(progress, "ScanRegistry", ScanAppPathsAndClients);
        Step(progress, "ScanClasses", ScanClasses);
        Step(progress, "ScanClasses", ScanShellHandlers);
        Step(progress, "ScanValues", ScanPathValues);
        Step(progress, "ScanStartup", ScanStartup);
        Step(progress, "ScanServices", ScanServices);
        Step(progress, "ScanTasks", ScanScheduledTasks);
        Step(progress, "ScanFirewall", ScanFirewallRules);
        if (_p.IsMsi && !string.IsNullOrEmpty(_p.MsiProductCode))
            Step(progress, "ScanMsi", ScanMsiComponents);
        if (includeTrace)
            Step(progress, "ScanTrace", AddTraceItems);

        ProtectOtherPrograms();

        var list = _found.Values
            .OrderByDescending(i => i.Confidence)
            .ThenBy(i => i.Kind)
            .ThenBy(i => i.Path)
            .ToList();

        foreach (var i in list)
        {
            i.ProgramName = _p.Name;
            i.IsSelected = i.Confidence >= Confidence.Medium;
        }
        return list;
    }

    private static void Step(IProgress<string>? progress, string key, Action action)
    {
        progress?.Report(Loc.T(key));
        try { action(); }
        catch (Exception ex) { Logger.Error($"Scan step {key} failed: {ex.Message}"); }
    }

    /// <summary>Does this leftover still exist on the system?</summary>
    public static bool Exists(LeftoverItem i)
    {
        try
        {
            switch (i.Kind)
            {
                case LeftoverKind.Folder:
                    return Directory.Exists(i.Path);
                case LeftoverKind.File:
                case LeftoverKind.Shortcut:
                    return File.Exists(i.Path) || Directory.Exists(i.Path);
                case LeftoverKind.RegistryKey:
                    return RegHelper.Exists(i.Path);
                case LeftoverKind.RegistryValue:
                case LeftoverKind.StartupEntry:
                    using (var k = RegHelper.Open(i.Path, false))
                    {
                        if (k == null) return false;
                        var name = i.ValueName ?? "";
                        return name == "" ? k.GetValue(null) != null
                                          : k.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase);
                    }
                case LeftoverKind.Service:
                    return RegHelper.Exists(@"HKLM\SYSTEM\CurrentControlSet\Services\" + i.Path);
                case LeftoverKind.ScheduledTask:
                    return File.Exists(Path.Combine(Environment.SystemDirectory, "Tasks", i.Path.TrimStart('\\')));
                case LeftoverKind.FirewallRule:
                    using (var k = RegHelper.Open(FirewallKey, false))
                        return k?.GetValueNames().Contains(i.Path, StringComparer.OrdinalIgnoreCase) == true;
            }
        }
        catch { }
        return false;
    }

    // ───────────────────────── Name matching ─────────────────────────

    public static List<string> BuildNameKeys(string name)
    {
        var keys = new List<string>();
        var clean = Regex.Replace(name, @"\(.*?\)|\[.*?\]", " ");
        clean = Regex.Replace(clean, @"\bv?\d+(\.\d+)+\b", " ");
        clean = Regex.Replace(clean, @"\b(x64|x86|64-bit|32-bit|amd64|arm64)\b", " ", RegexOptions.IgnoreCase);
        clean = Regex.Replace(clean, @"\s+", " ").Trim(' ', '-', '_', '.');

        if (clean.Length >= 3) keys.Add(clean);
        var noSpace = clean.Replace(" ", "");
        if (noSpace.Length >= 3 && !keys.Contains(noSpace, StringComparer.OrdinalIgnoreCase)) keys.Add(noSpace);

        var first = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(w => w.Length >= 4 && w.Any(char.IsLetter) && !GenericWords.Contains(w));
        if (first != null && !keys.Contains(first, StringComparer.OrdinalIgnoreCase)) keys.Add(first);

        return keys;
    }

    public static string CleanPublisher(string publisher)
    {
        var s = Regex.Replace(publisher, @"[,\.]|\b(Inc|LLC|Ltd|Corporation|Corp|GmbH|Co|Limited|S\.?A|PTE)\b", " ",
            RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length >= 3 ? s : "";
    }

    /// <summary>How well a folder/key name matches the program.</summary>
    public Confidence? MatchName(string candidate, bool parentIsPublisher = false)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        if (SafetyGuard.IsSharedName(candidate)) return null;

        var c = candidate.Trim();
        var cNoSpace = c.Replace(" ", "");

        if (_nameKeys.Count > 0 &&
            (c.Equals(_nameKeys[0], StringComparison.OrdinalIgnoreCase) ||
             cNoSpace.Equals(_nameKeys[0].Replace(" ", ""), StringComparison.OrdinalIgnoreCase)))
            return Confidence.High;

        foreach (var key in _nameKeys.Skip(1))
        {
            if (c.Equals(key, StringComparison.OrdinalIgnoreCase) ||
                cNoSpace.Equals(key, StringComparison.OrdinalIgnoreCase))
                return parentIsPublisher ? Confidence.High : Confidence.Medium;
        }

        foreach (var exe in _exeNames)
            if (c.Length >= 4 && c.Equals(Path.GetFileNameWithoutExtension(exe), StringComparison.OrdinalIgnoreCase))
                return Confidence.Medium;

        if (_nameKeys.Count > 0 && _nameKeys[0].Length >= 5 &&
            c.StartsWith(_nameKeys[0], StringComparison.OrdinalIgnoreCase))
            return Confidence.Low;

        return null;
    }

    private bool IsPublisherName(string candidate) =>
        _publisherKey != "" &&
        (candidate.Equals(_publisherKey, StringComparison.OrdinalIgnoreCase) ||
         candidate.Replace(" ", "").Equals(_publisherKey.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) ||
         (_publisherKey.Split(' ')[0].Length >= 4 &&
          candidate.Equals(_publisherKey.Split(' ')[0], StringComparison.OrdinalIgnoreCase)));

    /// <summary>Does this text (a command line, path, registry value) point into the install folder?</summary>
    private bool PointsIntoInstallDir(string? text)
    {
        if (_installDir == "" || string.IsNullOrEmpty(text)) return false;
        var t = Environment.ExpandEnvironmentVariables(text).Replace('/', '\\');
        int i = t.IndexOf(_installDir, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return false;
        // Must be followed by a separator, quote or end — "C:\App" must not match "C:\AppData"
        int end = i + _installDir.Length;
        return end == t.Length || t[end] is '\\' or '"' or ' ' or ',' or '|' or ';';
    }

    private void Add(LeftoverKind kind, string path, Confidence conf, string reason, string? valueName = null)
    {
        var item = new LeftoverItem { Kind = kind, Path = path, Confidence = conf, Reason = reason, ValueName = valueName };
        if (_found.TryGetValue(item.Key, out var existing) && existing.Confidence >= conf) return;
        _found[item.Key] = item;
    }

    private static string SafeNorm(string path)
    {
        try { return string.IsNullOrWhiteSpace(path) ? "" : SafetyGuard.Norm(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'))); }
        catch { return ""; }
    }

    // ───────────────────────── Install folder ─────────────────────────

    /// <summary>
    /// InstallLocation, or — when it's empty — a folder inferred from DisplayIcon / the uninstaller,
    /// accepted only when it clearly belongs to this program.
    /// </summary>
    private (string dir, bool explicitDir) ResolveInstallDir(InstalledProgram p)
    {
        var explicitDir = SafeNorm(p.InstallLocation);
        if (explicitDir != "" && SafetyGuard.IsPathSafeToDelete(explicitDir) && IsUsableDir(explicitDir))
            return (explicitDir, true);

        // From the uninstaller: unins000.exe / uninstall.exe / Update.exe live in the program folder
        try
        {
            if (!string.IsNullOrWhiteSpace(p.UninstallString))
            {
                var (exe, _) = UninstallRunner.SplitCommandLine(p.UninstallString);
                var exeName = Path.GetFileName(exe).ToLowerInvariant();
                bool looksLikeUninstaller = exeName.Contains("unins") || exeName.Contains("uninst") ||
                                            exeName is "update.exe" or "uninstaller.exe";
                if (looksLikeUninstaller && File.Exists(exe))
                {
                    var dir = ClimbGeneric(SafeNorm(Path.GetDirectoryName(exe) ?? ""));
                    if (dir != "" && SafetyGuard.IsPathSafeToDelete(dir) && IsUsableDir(dir) &&
                        (MatchName(Path.GetFileName(dir)) != null || IsPublisherName(Path.GetFileName(dir)) ||
                         exeName.StartsWith("unins")))
                        return (dir, false);
                }
            }
        }
        catch { }

        // From DisplayIcon: only when the folder name matches the program
        try
        {
            var icon = p.DisplayIconPath.Trim();
            int comma = icon.LastIndexOf(',');
            if (comma > 2 && int.TryParse(icon[(comma + 1)..].Trim(), out _)) icon = icon[..comma];
            icon = icon.Trim().Trim('"');
            if (icon != "" && File.Exists(Environment.ExpandEnvironmentVariables(icon)))
            {
                var dir = ClimbGeneric(SafeNorm(Path.GetDirectoryName(Environment.ExpandEnvironmentVariables(icon)) ?? ""));
                if (dir != "" && SafetyGuard.IsPathSafeToDelete(dir) && IsUsableDir(dir) &&
                    MatchName(Path.GetFileName(dir)) is Confidence.High or Confidence.Medium)
                    return (dir, false);
            }
        }
        catch { }

        return ("", false);
    }

    private static string ClimbGeneric(string dir)
    {
        for (int i = 0; i < 2 && dir != ""; i++)
        {
            if (!GenericFolderNames.Contains(Path.GetFileName(dir))) break;
            dir = SafeNorm(Path.GetDirectoryName(dir) ?? "");
        }
        return dir;
    }

    private static bool IsUsableDir(string dir)
    {
        var parts = dir.Split(Path.DirectorySeparatorChar);
        return !parts.Any(s => s.Equals("Package Cache", StringComparison.OrdinalIgnoreCase) ||
                               s.Equals("Installer", StringComparison.OrdinalIgnoreCase) ||
                               s.Equals("Common Files", StringComparison.OrdinalIgnoreCase) ||
                               s.Equals("Temp", StringComparison.OrdinalIgnoreCase));
    }

    private void ScanInstallDir()
    {
        if (_installDir == "" || !Directory.Exists(_installDir) || !SafetyGuard.IsPathSafeToDelete(_installDir)) return;

        var conf = _installDirExplicit || MatchName(Path.GetFileName(_installDir)) == Confidence.High
            ? Confidence.High : Confidence.Medium;
        Add(LeftoverKind.Folder, _installDir, conf, Loc.T("R_InstallDir"));
    }

    // ───────────────────────── Files ─────────────────────────

    private void ScanFileRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            local,
            Path.Combine(Path.GetDirectoryName(local) ?? local, "LocalLow"),
            Path.Combine(local, "Programs"),
            Path.GetTempPath(),
            docs,
            Path.Combine(docs, "My Games"),
        }.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            bool isDocs = SafetyGuard.Norm(root).Equals(SafetyGuard.Norm(docs), StringComparison.OrdinalIgnoreCase);
            foreach (var dir in SafeDirs(root))
            {
                var name = Path.GetFileName(dir);

                var conf = MatchName(name);
                if (conf != null && SafetyGuard.IsPathSafeToDelete(dir))
                {
                    // User documents: never auto-select (may contain the user's own files)
                    if (isDocs) conf = Confidence.Low;
                    Add(LeftoverKind.Folder, dir, conf.Value, Loc.F("R_FolderName", root));
                    continue;
                }

                if (IsPublisherName(name))
                {
                    var children = SafeDirs(dir).ToList();
                    bool anyMatch = false;
                    foreach (var sub in children)
                    {
                        var c2 = MatchName(Path.GetFileName(sub), parentIsPublisher: true);
                        if (c2 != null && SafetyGuard.IsPathSafeToDelete(sub))
                        {
                            Add(LeftoverKind.Folder, sub, isDocs ? Confidence.Low : c2.Value, Loc.F("R_InPublisherFolder", name));
                            anyMatch = true;
                        }
                    }

                    if (anyMatch && !isDocs && children.Count == 1 && !SafeFiles(dir).Any() && SafetyGuard.IsPathSafeToDelete(dir))
                        Add(LeftoverKind.Folder, dir, Confidence.Medium, Loc.T("R_PublisherFolderOnly"));
                }
            }
        }
    }

    private void ScanShortcuts()
    {
        var places = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Internet Explorer\Quick Launch"),
        }.Where(p => !string.IsNullOrEmpty(p) && Directory.Exists(p));

        foreach (var place in places)
        {
            foreach (var dir in SafeDirs(place))
            {
                var conf = MatchName(Path.GetFileName(dir));
                if (conf != null && SafetyGuard.IsPathSafeToDelete(dir))
                    Add(LeftoverKind.Shortcut, dir, conf.Value, Loc.T("R_StartMenuFolder"));
            }

            List<string> lnks;
            try
            {
                lnks = Directory.EnumerateFiles(place, "*.lnk", new EnumerationOptions
                       { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 }).ToList();
            }
            catch { continue; }

            foreach (var lnk in lnks)
            {
                var target = ShortcutHelper.GetTarget(lnk);

                if (PointsIntoInstallDir(target))
                {
                    Add(LeftoverKind.Shortcut, lnk, Confidence.High, Loc.T("R_ShortcutTarget"));
                    continue;
                }

                var conf = MatchName(Path.GetFileNameWithoutExtension(lnk));
                if (conf != null && !string.IsNullOrEmpty(target) && !File.Exists(target) && !Directory.Exists(target))
                    Add(LeftoverKind.Shortcut, lnk, conf.Value, Loc.T("R_BrokenShortcut"));
            }
        }
    }

    private static IEnumerable<string> SafeDirs(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path, "*", new EnumerationOptions
            { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> SafeFiles(string path)
    {
        try { return Directory.EnumerateFiles(path, "*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    // ───────────────────────── Registry: by name ─────────────────────────

    private void ScanRegistryByName()
    {
        // The program's own uninstall entry
        if (!_p.IsForced && UninstallRunner.StillInstalled(_p))
            Add(LeftoverKind.RegistryKey, UninstallKeyPath(_p), Confidence.High, Loc.T("R_UninstallEntry"));

        var targets = new (RegistryHive hive, RegistryView view, string path)[]
        {
            (RegistryHive.CurrentUser, RegistryView.Registry64, "Software"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, "SOFTWARE"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, "SOFTWARE"),
        };

        foreach (var (hive, view, path) in targets)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var sw = baseKey.OpenSubKey(path);
                if (sw == null) continue;

                foreach (var name in sw.GetSubKeyNames())
                {
                    var full = RegHelper.ToFullPath(hive, view, path + "\\" + name);

                    var conf = MatchName(name);
                    if (conf != null && SafetyGuard.IsRegistryKeySafeToDelete(full))
                    {
                        Add(LeftoverKind.RegistryKey, full, conf.Value, Loc.T("R_KeyName"));
                        continue;
                    }

                    if (!IsPublisherName(name)) continue;

                    using var pub = sw.OpenSubKey(name);
                    if (pub == null) continue;
                    var subs = pub.GetSubKeyNames();
                    bool anyMatch = false;

                    foreach (var sub in subs)
                    {
                        var c2 = MatchName(sub, parentIsPublisher: true);
                        var subFull = full + "\\" + sub;
                        if (c2 != null && SafetyGuard.IsRegistryKeySafeToDelete(subFull))
                        {
                            Add(LeftoverKind.RegistryKey, subFull, c2.Value, Loc.F("R_InPublisherKey", name));
                            anyMatch = true;
                        }
                    }

                    if (anyMatch && subs.Length == 1 && pub.ValueCount == 0 && SafetyGuard.IsRegistryKeySafeToDelete(full))
                        Add(LeftoverKind.RegistryKey, full, Confidence.Medium, Loc.T("R_PublisherKeyOnly"));
                }
            }
            catch { }
        }
    }

    public static string UninstallKeyPath(InstalledProgram p) =>
        p.Hive == RegistryHive.CurrentUser
            ? @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\" + p.SubKeyName
            : RegHelper.ToFullPath(p.Hive, p.View, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + p.SubKeyName);

    // ───────────────────────── App Paths / Clients ─────────────────────────

    private void ScanAppPathsAndClients()
    {
        string[] appPaths =
        {
            @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
            @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths",
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths",
        };
        foreach (var root in appPaths)
        {
            using var k = RegHelper.Open(root, false);
            if (k == null) continue;
            foreach (var sub in k.GetSubKeyNames())
            {
                try
                {
                    using var s = k.OpenSubKey(sub);
                    var def = s?.GetValue(null)?.ToString();
                    var path = s?.GetValue("Path")?.ToString();
                    bool ours = PointsIntoInstallDir(def) || PointsIntoInstallDir(path);
                    if (!ours) continue;
                    var full = root + "\\" + sub;
                    if (SafetyGuard.IsRegistryKeySafeToDelete(full))
                        Add(LeftoverKind.RegistryKey, full, Confidence.High, Loc.T("R_AppPath"));
                }
                catch { }
            }
        }

        // Browsers / mail clients: Clients\StartMenuInternet\<Name>
        string[] clients =
        {
            @"HKLM\SOFTWARE\Clients\StartMenuInternet", @"HKCU\Software\Clients\StartMenuInternet",
            @"HKLM\SOFTWARE\Clients\Mail", @"HKLM\SOFTWARE\WOW6432Node\Clients\StartMenuInternet"
        };
        foreach (var root in clients)
        {
            using var k = RegHelper.Open(root, false);
            if (k == null) continue;
            foreach (var sub in k.GetSubKeyNames())
            {
                try
                {
                    using var cmd = k.OpenSubKey(sub + @"\shell\open\command");
                    if (!PointsIntoInstallDir(cmd?.GetValue(null)?.ToString())) continue;
                    var full = root + "\\" + sub;
                    if (SafetyGuard.IsRegistryKeySafeToDelete(full))
                        Add(LeftoverKind.RegistryKey, full, Confidence.High, Loc.T("R_Client"));
                }
                catch { }
            }
        }

        // RegisteredApplications values whose name matches the program
        foreach (var root in new[] { @"HKLM\SOFTWARE\RegisteredApplications", @"HKCU\Software\RegisteredApplications" })
        {
            using var k = RegHelper.Open(root, false);
            if (k == null) continue;
            foreach (var v in k.GetValueNames())
                if (MatchName(v) == Confidence.High && SafetyGuard.IsRegistryValueSafeToDelete(root, v))
                    Add(LeftoverKind.RegistryValue, root, Confidence.Medium, Loc.T("R_RegisteredApp"), v);
        }
    }

    // ───────────────────────── File types, protocols, COM ─────────────────────────

    private static readonly string[] ClassesRoots =
    {
        @"HKLM\SOFTWARE\Classes", @"HKLM\SOFTWARE\WOW6432Node\Classes", @"HKCU\Software\Classes"
    };

    private void ScanClasses()
    {
        if (_installDir == "") return;

        foreach (var root in ClassesRoots)
        {
            using var classes = RegHelper.Open(root, false);
            if (classes == null) continue;

            string[] names;
            try { names = classes.GetSubKeyNames(); } catch { continue; }

            // 1) ProgIDs and URL protocols whose command or icon points into the program folder
            foreach (var name in names)
            {
                if (name.StartsWith('.') || name.Equals("CLSID", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    using var cmd = classes.OpenSubKey(name + @"\shell\open\command");
                    using var icon = classes.OpenSubKey(name + @"\DefaultIcon");
                    if (!PointsIntoInstallDir(cmd?.GetValue(null)?.ToString()) &&
                        !PointsIntoInstallDir(icon?.GetValue(null)?.ToString())) continue;

                    var full = root + "\\" + name;
                    if (!SafetyGuard.IsRegistryKeySafeToDelete(full)) continue;
                    _foundProgIds.Add(name);
                    Add(LeftoverKind.RegistryKey, full, Confidence.High, Loc.T("R_ProgId"));
                }
                catch { }
            }

            // 2) COM classes (shell extensions etc.) whose server is in the program folder
            using (var clsid = classes.OpenSubKey("CLSID"))
            {
                if (clsid != null)
                {
                    string[] guids;
                    try { guids = clsid.GetSubKeyNames(); } catch { guids = Array.Empty<string>(); }
                    foreach (var g in guids)
                    {
                        try
                        {
                            using var inproc = clsid.OpenSubKey(g + @"\InprocServer32");
                            using var local = clsid.OpenSubKey(g + @"\LocalServer32");
                            if (!PointsIntoInstallDir(inproc?.GetValue(null)?.ToString()) &&
                                !PointsIntoInstallDir(local?.GetValue(null)?.ToString())) continue;

                            var full = root + @"\CLSID\" + g;
                            if (!SafetyGuard.IsRegistryKeySafeToDelete(full)) continue;
                            _foundClsids.Add(g);
                            Add(LeftoverKind.RegistryKey, full, Confidence.High, Loc.T("R_Clsid"));
                        }
                        catch { }
                    }
                }
            }

            // 3) Applications\<exe>
            using (var apps = classes.OpenSubKey("Applications"))
            {
                if (apps != null)
                    foreach (var exe in apps.GetSubKeyNames())
                    {
                        try
                        {
                            using var cmd = apps.OpenSubKey(exe + @"\shell\open\command");
                            if (!PointsIntoInstallDir(cmd?.GetValue(null)?.ToString())) continue;
                            var full = root + @"\Applications\" + exe;
                            if (SafetyGuard.IsRegistryKeySafeToDelete(full))
                                Add(LeftoverKind.RegistryKey, full, Confidence.High, Loc.T("R_ProgId"));
                        }
                        catch { }
                    }
            }
        }

        // 4) File extensions that point to our ProgIDs — only the pointer values are removed
        if (_foundProgIds.Count == 0) return;
        foreach (var root in ClassesRoots)
        {
            using var classes = RegHelper.Open(root, false);
            if (classes == null) continue;
            foreach (var ext in classes.GetSubKeyNames().Where(n => n.StartsWith('.')))
            {
                try
                {
                    using var e = classes.OpenSubKey(ext);
                    if (e == null) continue;

                    if (e.GetValue(null) is string def && _foundProgIds.Contains(def) &&
                        SafetyGuard.IsRegistryValueSafeToDelete(root + "\\" + ext, ""))
                        Add(LeftoverKind.RegistryValue, root + "\\" + ext, Confidence.Medium, Loc.F("R_ExtDefault", def), "");

                    using var owp = e.OpenSubKey("OpenWithProgids");
                    if (owp == null) continue;
                    foreach (var v in owp.GetValueNames())
                        if (_foundProgIds.Contains(v))
                            Add(LeftoverKind.RegistryValue, root + "\\" + ext + @"\OpenWithProgids", Confidence.High,
                                Loc.F("R_ExtDefault", v), v);
                }
                catch { }
            }
        }
    }

    private static readonly string[] ShellContainers =
        { "*", "Directory", @"Directory\Background", "Folder", "Drive", "AllFilesystemObjects", "DesktopBackground" };

    private void ScanShellHandlers()
    {
        foreach (var root in ClassesRoots)
        {
            foreach (var c in ShellContainers)
            {
                // Context menu verbs: <container>\shell\<Verb>\command
                var shellPath = $@"{root}\{c}\shell";
                using (var shell = RegHelper.Open(shellPath, false))
                {
                    if (shell != null)
                        foreach (var verb in shell.GetSubKeyNames())
                        {
                            try
                            {
                                using var cmd = shell.OpenSubKey(verb + @"\command");
                                if (!PointsIntoInstallDir(cmd?.GetValue(null)?.ToString())) continue;
                                var full = shellPath + "\\" + verb;
                                if (SafetyGuard.IsRegistryKeySafeToDelete(full))
                                    Add(LeftoverKind.RegistryKey, full, Confidence.High, Loc.T("R_ContextMenu"));
                            }
                            catch { }
                        }
                }

                // Shell extension handlers that use one of our COM classes
                foreach (var type in new[] { "ContextMenuHandlers", "DragDropHandlers", "PropertySheetHandlers" })
                {
                    var hPath = $@"{root}\{c}\shellex\{type}";
                    using var h = RegHelper.Open(hPath, false);
                    if (h == null) continue;
                    foreach (var name in h.GetSubKeyNames())
                    {
                        try
                        {
                            using var hk = h.OpenSubKey(name);
                            var clsid = name.StartsWith('{') ? name : hk?.GetValue(null)?.ToString() ?? "";
                            if (!_foundClsids.Contains(clsid)) continue;
                            var full = hPath + "\\" + name;
                            if (SafetyGuard.IsRegistryKeySafeToDelete(full))
                                Add(LeftoverKind.RegistryKey, full, Confidence.High, Loc.T("R_ContextMenu"));
                        }
                        catch { }
                    }
                }
            }
        }

        // Approved shell extensions list (values named by CLSID)
        foreach (var root in new[]
                 {
                     @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved",
                     @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved",
                     @"HKCU\Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved"
                 })
        {
            if (_foundClsids.Count == 0) break;
            using var k = RegHelper.Open(root, false);
            if (k == null) continue;
            foreach (var v in k.GetValueNames())
                if (_foundClsids.Contains(v))
                    Add(LeftoverKind.RegistryValue, root, Confidence.High, Loc.T("R_Clsid"), v);
        }
    }

    // ───────────────────────── Path lists in the registry ─────────────────────────

    /// <summary>Windows keeps per-exe data in a few lists (value name = exe path). Only our values are removed.</summary>
    private void ScanPathValues()
    {
        if (_installDir == "") return;
        string[] lists =
        {
            @"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache",
            @"HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store",
            @"HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers",
            @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers",
        };
        foreach (var key in lists)
        {
            using var k = RegHelper.Open(key, false);
            if (k == null) continue;
            foreach (var v in k.GetValueNames())
                if (PointsIntoInstallDir(v))
                    Add(LeftoverKind.RegistryValue, key, Confidence.High, Loc.T("R_PathList"), v);
        }
    }

    // ───────────────────────── Startup / services / tasks ─────────────────────────

    private void ScanStartup()
    {
        foreach (var run in TraceService.RunKeys())
        {
            try
            {
                using var k = RegHelper.Open(run, false);
                if (k == null) continue;

                foreach (var valueName in k.GetValueNames())
                {
                    var data = k.GetValue(valueName)?.ToString() ?? "";
                    if (PointsIntoInstallDir(data))
                        Add(LeftoverKind.StartupEntry, run, Confidence.High, Loc.F("R_Startup", data), valueName);
                    else if (_exeNames.Any(e => e.Length > 5 && data.Contains("\\" + e, StringComparison.OrdinalIgnoreCase)) ||
                             MatchName(valueName) is Confidence.High)
                        Add(LeftoverKind.StartupEntry, run, Confidence.Medium, Loc.F("R_Startup", data), valueName);
                }
            }
            catch { }
        }

        foreach (var dir in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
                 }.Where(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)))
        {
            foreach (var f in SafeFiles(dir))
            {
                var target = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutHelper.GetTarget(f) : f;
                if (PointsIntoInstallDir(target) || MatchName(Path.GetFileNameWithoutExtension(f)) is Confidence.High)
                    Add(LeftoverKind.Shortcut, f, Confidence.High, Loc.T("R_StartupFolder"));
            }
        }
    }

    private void ScanServices()
    {
        try
        {
            using var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var services = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (services == null) return;

            foreach (var name in services.GetSubKeyNames())
            {
                try
                {
                    using var s = services.OpenSubKey(name);
                    var image = s?.GetValue("ImagePath")?.ToString();
                    using var p = s?.OpenSubKey("Parameters");
                    var dll = p?.GetValue("ServiceDll")?.ToString();
                    if (PointsIntoInstallDir(image) || PointsIntoInstallDir(dll))
                        Add(LeftoverKind.Service, name, Confidence.High, Loc.F("R_Service", image ?? dll));
                }
                catch { }
            }
        }
        catch { }
    }

    private void ScanScheduledTasks()
    {
        var tasksDir = Path.Combine(Environment.SystemDirectory, "Tasks");
        if (!Directory.Exists(tasksDir)) return;

        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(tasksDir, "*", new EnumerationOptions
            { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }).ToList();
        }
        catch { return; }

        foreach (var f in files)
        {
            try
            {
                var rel = Path.GetRelativePath(tasksDir, f);
                if (rel.StartsWith("Microsoft" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;

                var xml = File.ReadAllText(f);
                var taskName = "\\" + rel;

                if (PointsIntoInstallDir(xml))
                    Add(LeftoverKind.ScheduledTask, taskName, Confidence.High, Loc.T("R_TaskRuns"));
                else if (MatchName(Path.GetFileName(f)) is { } c)
                    Add(LeftoverKind.ScheduledTask, taskName, c, Loc.T("R_TaskName"));
            }
            catch { }
        }
    }

    // ───────────────────────── Firewall ─────────────────────────

    public const string FirewallKey = @"HKLM\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

    private void ScanFirewallRules()
    {
        if (_installDir == "") return;
        using var k = RegHelper.Open(FirewallKey, false);
        if (k == null) return;

        foreach (var id in k.GetValueNames())
        {
            try
            {
                var data = k.GetValue(id)?.ToString() ?? "";
                var app = Field(data, "App");
                if (!PointsIntoInstallDir(app)) continue;
                var name = Field(data, "Name");
                Add(LeftoverKind.FirewallRule, id, Confidence.High, Loc.F("R_Firewall", app),
                    string.IsNullOrEmpty(name) || name.StartsWith('@') ? id : name);
            }
            catch { }
        }

        static string Field(string data, string key)
        {
            foreach (var part in data.Split('|'))
                if (part.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
                    return part[(key.Length + 1)..];
            return "";
        }
    }

    // ───────────────────────── MSI data ─────────────────────────

    private void ScanMsiComponents()
    {
        foreach (var kp in MsiData.GetOwnedKeyPaths(_p.MsiProductCode))
        {
            if (!kp.IsRegistry)
            {
                var path = SafeNorm(kp.Path);
                if (path == "") continue;
                if (_installDir != "" && SafetyGuard.IsSameOrInside(path, _installDir)) continue; // folder covers it
                if (!SafetyGuard.IsPathSafeToDelete(path)) continue;
                if (File.Exists(path)) Add(LeftoverKind.File, path, Confidence.High, Loc.T("R_Msi"));
                else if (Directory.Exists(path)) Add(LeftoverKind.Folder, path, Confidence.High, Loc.T("R_Msi"));
                continue;
            }

            // Registry: delete the component's key — trimmed to the owning COM class / ProgID when under Classes
            var key = TrimClassesKey(kp.Path);
            if (SafetyGuard.IsRegistryKeySafeToDelete(key))
                Add(LeftoverKind.RegistryKey, key, Confidence.High, Loc.T("R_Msi"));
            else if (kp.ValueName != null && SafetyGuard.IsRegistryValueSafeToDelete(kp.Path, kp.ValueName))
                Add(LeftoverKind.RegistryValue, kp.Path, Confidence.High, Loc.T("R_Msi"), kp.ValueName);
        }
    }

    /// <summary>...\Classes\CLSID\{G}\InprocServer32 → ...\Classes\CLSID\{G}; ...\Classes\ProgId\shell\open → ...\Classes\ProgId</summary>
    private static string TrimClassesKey(string key)
    {
        var parts = key.Split('\\').ToList();
        int ci = parts.FindIndex(p => p.Equals("Classes", StringComparison.OrdinalIgnoreCase));
        if (ci < 0 || ci + 1 >= parts.Count) return key;

        int keep;
        if (parts[ci + 1].Equals("CLSID", StringComparison.OrdinalIgnoreCase)) keep = ci + 3;
        else if (parts[ci + 1].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase)) keep = ci + 4;
        else if (parts[ci + 1].Equals("Applications", StringComparison.OrdinalIgnoreCase)) keep = ci + 3;
        else keep = ci + 2;

        return keep < parts.Count ? string.Join("\\", parts.Take(keep)) : key;
    }

    // ───────────────────────── Trace ─────────────────────────

    private void AddTraceItems()
    {
        var trace = TraceService.Find(_p);
        if (trace == null) return;

        var reason = Loc.F("R_Trace", trace.DateText);
        foreach (var t in trace.Items)
        {
            var ok = t.Kind switch
            {
                LeftoverKind.Folder or LeftoverKind.File or LeftoverKind.Shortcut => SafetyGuard.IsPathSafeToDelete(t.Path),
                LeftoverKind.RegistryKey => SafetyGuard.IsRegistryKeySafeToDelete(t.Path),
                LeftoverKind.RegistryValue or LeftoverKind.StartupEntry => SafetyGuard.IsRegistryValueSafeToDelete(t.Path, t.ValueName ?? ""),
                _ => true
            };
            if (ok) Add(t.Kind, t.Path, t.Confidence, reason, t.ValueName);
        }
    }

    // ───────────────────────── Protection ─────────────────────────

    /// <summary>
    /// Nothing that belongs to another installed program is auto-selected:
    ///  • an item that CONTAINS another program's folder is dropped (it would delete that program)
    ///  • an item INSIDE another program's folder is lowered to Low (shown, not selected)
    /// </summary>
    private void ProtectOtherPrograms()
    {
        if (_otherDirs.Count == 0) return;
        foreach (var item in _found.Values.ToList())
        {
            if (item.Kind is not (LeftoverKind.Folder or LeftoverKind.File or LeftoverKind.Shortcut)) continue;
            var path = SafeNorm(item.Path);
            if (path == "") continue;

            // Inside our own folder from the registry (e.g. a Steam game inside the Steam folder)
            bool ours = _installDirExplicit && _installDir != "" && SafetyGuard.IsSameOrInside(path, _installDir);

            foreach (var (dir, name) in _otherDirs)
            {
                bool sharesOurFolder = _installDir != "" && dir.Equals(_installDir, StringComparison.OrdinalIgnoreCase);

                // The item IS or CONTAINS another program's folder
                if (SafetyGuard.IsSameOrInside(dir, path))
                {
                    if (sharesOurFolder) Lower(item, name);     // two entries share one folder → user decides
                    else _found.Remove(item.Key);             // would delete another program
                    break;
                }

                // The item is INSIDE another program's folder
                if (SafetyGuard.IsSameOrInside(path, dir))
                {
                    if (sharesOurFolder || !ours) { Lower(item, name); break; }
                }
            }
        }

        void Lower(LeftoverItem item, string otherName)
        {
            _found[item.Key] = new LeftoverItem
            {
                Kind = item.Kind, Path = item.Path, ValueName = item.ValueName, Confidence = Confidence.Low,
                Reason = item.Reason + " — " + Loc.F("R_SharedWith", otherName)
            };
        }
    }

}

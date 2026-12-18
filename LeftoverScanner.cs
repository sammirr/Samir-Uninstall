using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SamirUninstaller.Models;

namespace SamirUninstaller.Services;

/// <summary>
/// Finds files, folders, registry keys, shortcuts, startup entries,
/// services and scheduled tasks left behind after a program is uninstalled.
/// </summary>
public class LeftoverScanner
{
    private readonly InstalledProgram _p;
    private readonly List<string> _nameKeys;        // variants of the program name
    private readonly string _publisherKey;          // cleaned publisher name
    private readonly string _installDir;            // normalized install folder
    private readonly List<string> _exeNames = new(); // exe names found in the install folder
    private readonly Dictionary<string, LeftoverItem> _found = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "windows", "update", "driver", "drivers", "app", "apps", "tool", "tools",
        "the", "for", "and", "pro", "free", "setup", "software", "inc", "corporation", "corp",
        "llc", "ltd", "version", "edition", "x64", "x86", "64-bit", "32-bit", "bit", "runtime",
        "system", "service", "services", "manager", "player", "client", "studio", "office", "plus",
        "sdk", "redistributable", "visual", "data", "common", "program", "programs", "file", "files"
    };

    public LeftoverScanner(InstalledProgram program)
    {
        _p = program;
        _nameKeys = BuildNameKeys(program.Name);
        _publisherKey = CleanPublisher(program.Publisher);
        _installDir = SafeNorm(program.InstallLocation);

        if (_installDir != "" && Directory.Exists(_installDir))
        {
            try
            {
                _exeNames = Directory.EnumerateFiles(_installDir, "*.exe", SearchOption.AllDirectories)
                    .Take(200)
                    .Select(f => Path.GetFileName(f))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch { }
        }
    }

    public List<LeftoverItem> Scan(IProgress<string>? progress = null)
    {
        progress?.Report(Loc.T("ScanInstallDir"));
        ScanInstallDir();

        progress?.Report(Loc.T("ScanFiles"));
        ScanFileRoots();

        progress?.Report(Loc.T("ScanShortcuts"));
        ScanShortcuts();

        progress?.Report(Loc.T("ScanRegistry"));
        ScanRegistry();

        progress?.Report(Loc.T("ScanStartup"));
        ScanStartup();

        progress?.Report(Loc.T("ScanServices"));
        ScanServices();

        progress?.Report(Loc.T("ScanTasks"));
        ScanScheduledTasks();

        var list = _found.Values
            .OrderByDescending(i => i.Confidence)
            .ThenBy(i => i.Kind)
            .ThenBy(i => i.Path)
            .ToList();

        // Only High and Medium confidence items are pre-selected
        foreach (var i in list) i.IsSelected = i.Confidence >= Confidence.Medium;
        return list;
    }

    // ───────────────────────── Name matching ─────────────────────────

    private static List<string> BuildNameKeys(string name)
    {
        var keys = new List<string>();
        var clean = Regex.Replace(name, @"\(.*?\)|\[.*?\]", " ");                      // (64-bit) etc.
        clean = Regex.Replace(clean, @"\bv?\d+(\.\d+)+\b", " ");                        // 1.2.3
        clean = Regex.Replace(clean, @"\b(x64|x86|64-bit|32-bit|amd64)\b", " ", RegexOptions.IgnoreCase);
        clean = Regex.Replace(clean, @"\s+", " ").Trim(' ', '-', '_', '.');

        if (clean.Length >= 3) keys.Add(clean);
        var noSpace = clean.Replace(" ", "");
        if (noSpace.Length >= 3 && !keys.Contains(noSpace, StringComparer.OrdinalIgnoreCase)) keys.Add(noSpace);

        // First meaningful word (e.g. "Discord", "Tailscale", "Brave")
        var first = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(w => w.Length >= 4 && !GenericWords.Contains(w));
        if (first != null && !keys.Contains(first, StringComparer.OrdinalIgnoreCase)) keys.Add(first);

        return keys;
    }

    private static string CleanPublisher(string publisher)
    {
        var s = Regex.Replace(publisher, @"[,\.]|\b(Inc|LLC|Ltd|Corporation|Corp|GmbH|Co|Limited|S\.?A)\b", " ",
            RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length >= 3 ? s : "";
    }

    /// <summary>Returns how well a folder/key name matches the program.</summary>
    private Confidence? MatchName(string candidate, bool parentIsPublisher = false)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return null;
        if (SafetyGuard.IsSharedName(candidate)) return null;

        var c = candidate.Trim();
        var cNoSpace = c.Replace(" ", "");

        // Exact name match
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

        // Same name as one of its exes (e.g. "obs64.exe" → "obs64")
        foreach (var exe in _exeNames)
            if (c.Equals(Path.GetFileNameWithoutExtension(exe), StringComparison.OrdinalIgnoreCase) && c.Length >= 4)
                return Confidence.Medium;

        // Starts with the name (e.g. "Discord Cache")
        if (_nameKeys.Count > 0 && _nameKeys[0].Length >= 5 &&
            c.StartsWith(_nameKeys[0], StringComparison.OrdinalIgnoreCase))
            return Confidence.Low;

        return null;
    }

    private bool IsPublisherName(string candidate) =>
        _publisherKey != "" &&
        (candidate.Equals(_publisherKey, StringComparison.OrdinalIgnoreCase) ||
         candidate.Replace(" ", "").Equals(_publisherKey.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) ||
         candidate.Equals(_publisherKey.Split(' ')[0], StringComparison.OrdinalIgnoreCase));

    private bool PointsIntoInstallDir(string? text) =>
        _installDir != "" && !string.IsNullOrEmpty(text) &&
        Environment.ExpandEnvironmentVariables(text).Contains(_installDir, StringComparison.OrdinalIgnoreCase);

    private void Add(LeftoverKind kind, string path, Confidence conf, string reason, string? valueName = null)
    {
        var key = kind + "|" + path + "|" + valueName;
        if (_found.TryGetValue(key, out var existing) && existing.Confidence >= conf) return;
        _found[key] = new LeftoverItem { Kind = kind, Path = path, Confidence = conf, Reason = reason, ValueName = valueName };
    }

    private static string SafeNorm(string path)
    {
        try { return string.IsNullOrWhiteSpace(path) ? "" : SafetyGuard.Norm(Environment.ExpandEnvironmentVariables(path)); }
        catch { return ""; }
    }

    // ───────────────────────── Files ─────────────────────────

    private void ScanInstallDir()
    {
        if (_installDir != "" && Directory.Exists(_installDir) && SafetyGuard.IsPathSafeToDelete(_installDir))
            Add(LeftoverKind.Folder, _installDir, Confidence.High, Loc.T("R_InstallDir"));
    }

    private void ScanFileRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            local,
            Path.Combine(Path.GetDirectoryName(local) ?? local, "LocalLow"),
            Path.Combine(local, "Programs"),
            Path.GetTempPath()
        }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            foreach (var dir in SafeDirs(root))
            {
                var name = Path.GetFileName(dir);

                var conf = MatchName(name);
                if (conf != null && SafetyGuard.IsPathSafeToDelete(dir))
                {
                    Add(LeftoverKind.Folder, dir, conf.Value, Loc.F("R_FolderName", root));
                    continue;
                }

                // Publisher folder: look for the product folder inside (e.g. AppData\BraveSoftware\Brave-Browser)
                if (IsPublisherName(name))
                {
                    var children = SafeDirs(dir).ToList();
                    bool anyMatch = false;
                    foreach (var sub in children)
                    {
                        var c2 = MatchName(Path.GetFileName(sub), parentIsPublisher: true);
                        if (c2 != null && SafetyGuard.IsPathSafeToDelete(sub))
                        {
                            Add(LeftoverKind.Folder, sub, c2.Value, Loc.F("R_InPublisherFolder", name));
                            anyMatch = true;
                        }
                    }

                    // If the publisher folder holds nothing else, offer it too
                    if (anyMatch && children.Count == 1 && !SafeFiles(dir).Any() && SafetyGuard.IsPathSafeToDelete(dir))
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
                @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")
        }.Where(Directory.Exists);

        foreach (var place in places)
        {
            // Program folder in the Start Menu
            foreach (var dir in SafeDirs(place))
            {
                var conf = MatchName(Path.GetFileName(dir));
                if (conf != null && SafetyGuard.IsPathSafeToDelete(dir))
                    Add(LeftoverKind.Shortcut, dir, conf.Value, Loc.T("R_StartMenuFolder"));
            }

            IEnumerable<string> lnks;
            try { lnks = Directory.EnumerateFiles(place, "*.lnk", SearchOption.AllDirectories).ToList(); }
            catch { continue; }

            foreach (var lnk in lnks)
            {
                var target = ShortcutHelper.GetTarget(lnk);

                // Target is inside the install folder — definitely a leftover
                if (PointsIntoInstallDir(target))
                {
                    Add(LeftoverKind.Shortcut, lnk, Confidence.High, Loc.T("R_ShortcutTarget"));
                    continue;
                }

                // Target no longer exists and the name matches
                var conf = MatchName(Path.GetFileNameWithoutExtension(lnk));
                if (conf != null && !string.IsNullOrEmpty(target) && !File.Exists(target) && !Directory.Exists(target))
                    Add(LeftoverKind.Shortcut, lnk, conf.Value, Loc.T("R_BrokenShortcut"));
            }
        }
    }

    private static IEnumerable<string> SafeDirs(string path)
    {
        try { return Directory.EnumerateDirectories(path).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    private static IEnumerable<string> SafeFiles(string path)
    {
        try { return Directory.EnumerateFiles(path).ToList(); }
        catch { return Array.Empty<string>(); }
    }

    // ───────────────────────── Registry ─────────────────────────

    private void ScanRegistry()
    {
        // The program's own "Uninstall" entry is still there
        if (UninstallRunner.StillInstalled(_p))
            Add(LeftoverKind.RegistryKey, RegHelper.ToFullPath(_p.Hive, _p.View,
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + _p.SubKeyName),
                Confidence.High, Loc.T("R_UninstallEntry"));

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

                    if (IsPublisherName(name))
                    {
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

                        if (anyMatch && subs.Length == 1 && pub.ValueCount == 0 &&
                            SafetyGuard.IsRegistryKeySafeToDelete(full))
                            Add(LeftoverKind.RegistryKey, full, Confidence.Medium, Loc.T("R_PublisherKeyOnly"));
                    }
                }
            }
            catch { }
        }
    }

    private void ScanStartup()
    {
        var runKeys = new (RegistryHive, RegistryView, string)[]
        {
            (RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Run"),
            (RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\RunOnce"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
        };

        foreach (var (hive, view, path) in runKeys)
        {
            try
            {
                using var b = RegistryKey.OpenBaseKey(hive, view);
                using var k = b.OpenSubKey(path);
                if (k == null) continue;

                foreach (var valueName in k.GetValueNames())
                {
                    var data = k.GetValue(valueName)?.ToString() ?? "";
                    var full = RegHelper.ToFullPath(hive, view, path);

                    if (PointsIntoInstallDir(data))
                        Add(LeftoverKind.StartupEntry, full, Confidence.High, Loc.F("R_Startup", data), valueName);
                    else if (_exeNames.Any(e => data.Contains(e, StringComparison.OrdinalIgnoreCase)) ||
                             MatchName(valueName) is Confidence.High)
                        Add(LeftoverKind.StartupEntry, full, Confidence.Medium, Loc.F("R_Startup", data), valueName);
                }
            }
            catch { }
        }

        // Startup folders
        foreach (var dir in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                     Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
                 }.Where(Directory.Exists))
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
                    if (string.IsNullOrEmpty(image)) continue;

                    // Only services whose exe lives in the program's own folder
                    if (PointsIntoInstallDir(image))
                        Add(LeftoverKind.Service, name, Confidence.High, Loc.F("R_Service", image));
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

        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(tasksDir, "*", SearchOption.AllDirectories).ToList(); }
        catch { return; }

        foreach (var f in files)
        {
            try
            {
                var rel = f[tasksDir.Length..].Replace('\\', '/').TrimStart('/');
                if (rel.StartsWith("Microsoft/", StringComparison.OrdinalIgnoreCase)) continue;

                var xml = File.ReadAllText(f);
                var taskName = "\\" + rel.Replace('/', '\\');

                if (PointsIntoInstallDir(xml))
                    Add(LeftoverKind.ScheduledTask, taskName, Confidence.High, Loc.T("R_TaskRuns"));
                else if (MatchName(Path.GetFileName(f)) is { } c)
                    Add(LeftoverKind.ScheduledTask, taskName, c, Loc.T("R_TaskName"));
            }
            catch { }
        }
    }
}

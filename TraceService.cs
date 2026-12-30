using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using UpRoot.Models;

namespace UpRoot.Services;

/// <summary>One item recorded during a traced installation.</summary>
public class TraceItem
{
    public LeftoverKind Kind { get; set; }
    public string Path { get; set; } = "";
    public string? ValueName { get; set; }
    public Confidence Confidence { get; set; } = Confidence.High;
}

/// <summary>Everything a traced installation added to the system.</summary>
public class TraceRecord : Checkable
{
    public string Name { get; set; } = "";
    public DateTime Date { get; set; }
    public string Installer { get; set; } = "";
    public List<string> UninstallKeys { get; set; } = new();   // full registry paths
    public List<string> DisplayNames { get; set; } = new();
    public List<TraceItem> Items { get; set; } = new();
    public bool Auto { get; set; }   // recorded by the background monitor

    [System.Text.Json.Serialization.JsonIgnore]
    public string SourceText => Loc.T(Auto ? "TrSourceAuto" : "TrSourceManual");

    // Filled when loaded from disk
    [System.Text.Json.Serialization.JsonIgnore] public string FilePath { get; set; } = "";

    public string DateText => Date.ToString("yyyy-MM-dd HH:mm");
    public int FileCount => Items.Count(i => i.Kind is LeftoverKind.Folder or LeftoverKind.File or LeftoverKind.Shortcut);
    public int RegistryCount => Items.Count(i => i.Kind is LeftoverKind.RegistryKey or LeftoverKind.RegistryValue or LeftoverKind.StartupEntry);
}

/// <summary>
/// Traced install: takes a snapshot of files + registry before and after an installer runs,
/// and stores the difference. When the program is uninstalled later, every recorded item is offered.
/// </summary>
public static class TraceService
{
    public static string TraceRoot => Path.Combine(Logger.DataRoot, "Traces");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    // ───────────────────────── Snapshot ─────────────────────────

    public class Snapshot
    {
        public HashSet<string> Dirs = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Keys = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Values = new(StringComparer.OrdinalIgnoreCase);   // "key|value"
        public HashSet<string> Services = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Tasks = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> UninstallKeys = new(StringComparer.OrdinalIgnoreCase);
    }

    private const int MaxEntries = 2_500_000;

    /// <summary>Folders watched for new files (each with its own depth from the root).</summary>
    private static List<string> FileRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var list = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            local,
            Path.Combine(Path.GetDirectoryName(local) ?? local, "LocalLow"),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Path.Combine(Environment.SystemDirectory, "drivers"),
        };
        return list.Where(p => !string.IsNullOrEmpty(p) && Directory.Exists(p))
                   .Select(SafetyGuard.Norm).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Busy folders that other running programs write to all the time (noise).</summary>
    private static List<string> ExcludedFolders()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var list = new List<string>
        {
            Path.GetTempPath(),
            Path.Combine(local, "Temp"),
            Path.Combine(local, "Packages"),
            Path.Combine(local, "Microsoft", "Windows"),
            Path.Combine(local, "Microsoft", "Edge", "User Data"),
            Path.Combine(local, "Google", "Chrome", "User Data"),
            Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"),
            Path.Combine(local, "Mozilla", "Firefox", "Profiles"),
            Path.Combine(roaming, "Mozilla", "Firefox", "Profiles"),
            Path.Combine(roaming, "Microsoft", "Windows", "Recent"),
            Path.Combine(local, "CrashDumps"),
            Path.Combine(local, "D3DSCache"),
            Path.Combine(local, "NVIDIA", "DXCache"),
            Path.Combine(local, "NVIDIA", "GLCache"),
            Path.Combine(local, "UpRoot"),
            Path.Combine(common, "Microsoft", "Windows Defender"),
            Path.Combine(common, "Microsoft", "Windows", "WER"),
            Path.Combine(common, "Microsoft", "Diagnosis"),
            Path.Combine(common, "Microsoft", "Search"),
            Logger.DataRoot
        };
        list.AddRange(LegacyMigration.OldFolderNames.Select(n => Path.Combine(local, n)));
        list.AddRange(LegacyMigration.OldDataRoots);
        return list.Where(p => !string.IsNullOrEmpty(p)).Select(SafetyGuard.Norm).ToList();
    }

    private static readonly HashSet<string> NoisyFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache", "Code Cache", "GPUCache", "ShaderCache", "GrShaderCache", "DawnCache", "Crashpad",
        "CrashReports", "logs", "Logs", "blob_storage", "Service Worker", "IndexedDB", "Local Storage",
        "Session Storage", "Network", "shadercache", "htmlcache"
    };

    public static Snapshot Take(IProgress<string>? progress = null)
    {
        var snap = new Snapshot();
        var excluded = ExcludedFolders();

        // Files and folders
        foreach (var root in FileRoots())
        {
            progress?.Report(Loc.F("TrScanning", root));
            WalkFiles(root, snap, excluded);
        }

        // Scheduled tasks (files under System32\Tasks)
        var tasksDir = Path.Combine(Environment.SystemDirectory, "Tasks");
        try
        {
            if (Directory.Exists(tasksDir))
                foreach (var f in Directory.EnumerateFiles(tasksDir, "*", new EnumerationOptions
                         { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
                    snap.Tasks.Add("\\" + Path.GetRelativePath(tasksDir, f));
        }
        catch { }

        // Registry
        progress?.Report(Loc.T("TrScanningRegistry"));
        foreach (var (hive, path, depth, skip) in RegistryRoots())
            WalkRegistry(hive, path, depth, skip, snap);

        // Run values
        foreach (var run in RunKeys())
            try
            {
                using var k = RegHelper.Open(run, false);
                if (k != null) foreach (var v in k.GetValueNames()) snap.Values.Add(run + "|" + v);
            }
            catch { }

        // Services
        try
        {
            using var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var s = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (s != null) foreach (var n in s.GetSubKeyNames()) snap.Services.Add(n);
        }
        catch { }

        // Uninstall entries
        foreach (var u in UninstallRoots())
            try
            {
                using var k = RegHelper.Open(u, false);
                if (k != null) foreach (var n in k.GetSubKeyNames()) snap.UninstallKeys.Add(u + "\\" + n);
            }
            catch { }

        return snap;
    }

    private static void WalkFiles(string root, Snapshot snap, List<string> excluded)
    {
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint   // skip junctions ("Application Data" etc.)
        };

        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            if (snap.Files.Count + snap.Dirs.Count > MaxEntries) return;
            var dir = stack.Pop();
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", opts)) snap.Files.Add(f);
                foreach (var d in Directory.EnumerateDirectories(dir, "*", opts))
                {
                    if (excluded.Any(e => SafetyGuard.IsSameOrInside(d, e))) continue;
                    snap.Dirs.Add(d);
                    stack.Push(d);
                }
            }
            catch { }
        }
    }

    private static IEnumerable<(RegistryHive hive, string path, int depth, string[] skip)> RegistryRoots()
    {
        string[] softSkip = { "Classes", "Microsoft", "WOW6432Node", "Policies", "RegisteredApplications" };
        yield return (RegistryHive.LocalMachine, "SOFTWARE", 5, softSkip);
        yield return (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node", 5, softSkip);
        yield return (RegistryHive.CurrentUser, "Software", 5, softSkip);

        foreach (var h in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            var sw = h == RegistryHive.LocalMachine ? "SOFTWARE" : "Software";
            yield return (h, sw + @"\Microsoft\Windows\CurrentVersion\App Paths", 1, Array.Empty<string>());
            yield return (h, sw + @"\Classes", 1, Array.Empty<string>());
            yield return (h, sw + @"\Classes\CLSID", 1, Array.Empty<string>());
            foreach (var c in new[] { "*", "Directory", @"Directory\Background", "Folder", "Drive", "AllFilesystemObjects", "DesktopBackground" })
            {
                yield return (h, $@"{sw}\Classes\{c}\shell", 1, Array.Empty<string>());
                yield return (h, $@"{sw}\Classes\{c}\shellex\ContextMenuHandlers", 1, Array.Empty<string>());
                yield return (h, $@"{sw}\Classes\{c}\shellex\DragDropHandlers", 1, Array.Empty<string>());
                yield return (h, $@"{sw}\Classes\{c}\shellex\PropertySheetHandlers", 1, Array.Empty<string>());
            }
        }
        yield return (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths", 1, Array.Empty<string>());
        yield return (RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Classes\CLSID", 1, Array.Empty<string>());
        yield return (RegistryHive.LocalMachine, @"SOFTWARE\Clients\StartMenuInternet", 1, Array.Empty<string>());
        yield return (RegistryHive.CurrentUser, @"Software\Clients\StartMenuInternet", 1, Array.Empty<string>());
    }

    public static IEnumerable<string> RunKeys() => new[]
    {
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\RunOnce",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce",
    };

    private static IEnumerable<string> UninstallRoots() => new[]
    {
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall",
    };

    private static void WalkRegistry(RegistryHive hive, string path, int maxDepth, string[] skipFirstLevel, Snapshot snap)
    {
        var rootName = hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
        try
        {
            using var b = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var start = b.OpenSubKey(path);
            if (start == null) return;
            Walk(start, $@"{rootName}\{path}", 1);
        }
        catch { }

        void Walk(RegistryKey key, string full, int depth)
        {
            if (snap.Keys.Count > MaxEntries) return;
            string[] subs;
            try { subs = key.GetSubKeyNames(); } catch { return; }
            foreach (var n in subs)
            {
                if (depth == 1 && skipFirstLevel.Contains(n, StringComparer.OrdinalIgnoreCase)) continue;
                var childFull = full + "\\" + n;
                snap.Keys.Add(childFull);
                if (depth >= maxDepth) continue;
                try
                {
                    using var child = key.OpenSubKey(n);
                    if (child != null) Walk(child, childFull, depth + 1);
                }
                catch { }
            }
        }
    }

    // ───────────────────────── Diff ─────────────────────────

    /// <summary>Builds the trace from two snapshots.</summary>
    public static TraceRecord Diff(Snapshot before, Snapshot after, string installerPath)
    {
        var rec = new TraceRecord { Date = DateTime.Now, Installer = installerPath };
        var roots = FileRoots();

        // New folders: keep only the top-most new folder of each tree
        var newDirs = after.Dirs.Where(d => !before.Dirs.Contains(d)).OrderBy(d => d.Length).ToList();
        var topDirs = new List<string>();
        foreach (var d in newDirs)
            if (!topDirs.Any(t => SafetyGuard.IsSameOrInside(d, t))) topDirs.Add(d);

        foreach (var d in topDirs)
        {
            var root = roots.FirstOrDefault(r => SafetyGuard.IsSameOrInside(d, r));
            if (root == null) continue;
            var rel = Path.GetRelativePath(root, d).Split(Path.DirectorySeparatorChar);
            // Desktop / Startup: a new folder there is the user's, not the installer's
            if (IsDesktopRoot(root)) continue;
            bool noisy = rel.Any(NoisyFolderNames.Contains);
            var conf = noisy ? Confidence.Low : rel.Length <= 2 ? Confidence.High : Confidence.Low;
            rec.Items.Add(new TraceItem { Kind = IsShortcutRoot(root) ? LeftoverKind.Shortcut : LeftoverKind.Folder, Path = d, Confidence = conf });
        }

        // New files that are not inside a new folder
        foreach (var f in after.Files.Where(f => !before.Files.Contains(f)))
        {
            if (topDirs.Any(t => SafetyGuard.IsSameOrInside(f, t))) continue;
            var root = roots.FirstOrDefault(r => SafetyGuard.IsSameOrInside(f, r));
            if (root == null) continue;

            var ext = Path.GetExtension(f).ToLowerInvariant();
            var parent = SafetyGuard.Norm(Path.GetDirectoryName(f) ?? "");
            bool isLink = ext is ".lnk" or ".url";
            bool inRoot = parent.Equals(root, StringComparison.OrdinalIgnoreCase);
            bool inAppData = IsAppDataRoot(root);
            var rel = Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar);
            bool noisy = rel.Any(NoisyFolderNames.Contains) || ext is ".tmp" or ".log" or ".etl" or ".lock";

            // Desktop / Start menu / Startup: only shortcuts count (other files there are the user's)
            if (IsShortcutRoot(root) && !isLink) continue;

            Confidence conf;
            if (noisy) continue;                                   // caches of other programs
            else if (isLink) conf = Confidence.High;
            else if (inRoot && !inAppData) conf = Confidence.High;   // e.g. a driver in System32\drivers
            else if (!inAppData) conf = Confidence.Medium;          // a file added to an existing Program Files folder
            else conf = Confidence.Low;                              // file added to another app's AppData folder

            rec.Items.Add(new TraceItem { Kind = isLink ? LeftoverKind.Shortcut : LeftoverKind.File, Path = f, Confidence = conf });
        }

        // New registry keys: top-most only
        var newKeys = after.Keys.Where(k => !before.Keys.Contains(k)).OrderBy(k => k.Length).ToList();
        var topKeys = new List<string>();
        foreach (var k in newKeys)
            if (!topKeys.Any(t => k.StartsWith(t + "\\", StringComparison.OrdinalIgnoreCase))) topKeys.Add(k);

        foreach (var k in topKeys)
        {
            if (!SafetyGuard.IsRegistryKeySafeToDelete(k)) continue;
            int depth = RelativeSoftwareDepth(k);
            var conf = depth <= 2 || IsSpecialKey(k) ? Confidence.High : Confidence.Low;
            rec.Items.Add(new TraceItem { Kind = LeftoverKind.RegistryKey, Path = k, Confidence = conf });
        }

        // New Run values
        foreach (var v in after.Values.Where(v => !before.Values.Contains(v)))
        {
            var i = v.IndexOf('|');
            rec.Items.Add(new TraceItem { Kind = LeftoverKind.StartupEntry, Path = v[..i], ValueName = v[(i + 1)..] });
        }

        // New services and tasks
        foreach (var s in after.Services.Where(s => !before.Services.Contains(s)))
            rec.Items.Add(new TraceItem { Kind = LeftoverKind.Service, Path = s });
        foreach (var t in after.Tasks.Where(t => !before.Tasks.Contains(t)))
            rec.Items.Add(new TraceItem { Kind = LeftoverKind.ScheduledTask, Path = t });

        // New uninstall entries → identify the installed program
        foreach (var u in after.UninstallKeys.Where(u => !before.UninstallKeys.Contains(u)))
        {
            rec.UninstallKeys.Add(u);
            if (SafetyGuard.IsRegistryKeySafeToDelete(u))
                rec.Items.Add(new TraceItem { Kind = LeftoverKind.RegistryKey, Path = u, Confidence = Confidence.High });
            try
            {
                using var k = RegHelper.Open(u, false);
                if (k?.GetValue("DisplayName") is string dn && dn.Trim() != "") rec.DisplayNames.Add(dn.Trim());
            }
            catch { }
        }

        rec.Name = rec.DisplayNames.FirstOrDefault() ?? Path.GetFileNameWithoutExtension(installerPath);
        return rec;
    }

    private static bool IsAppDataRoot(string root)
    {
        var local = SafetyGuard.Norm(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var roaming = SafetyGuard.Norm(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        var localLow = SafetyGuard.Norm(Path.Combine(Path.GetDirectoryName(local) ?? local, "LocalLow"));
        return root.Equals(local, StringComparison.OrdinalIgnoreCase) ||
               root.Equals(roaming, StringComparison.OrdinalIgnoreCase) ||
               root.Equals(localLow, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDesktopRoot(string root)
    {
        string[] desk =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        };
        return desk.Any(l => l != "" && SafetyGuard.Norm(l).Equals(root, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsShortcutRoot(string root)
    {
        string[] links =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        };
        return links.Any(l => l != "" && SafetyGuard.Norm(l).Equals(root, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Depth below SOFTWARE (WOW6432Node not counted): SOFTWARE\Vendor = 1.</summary>
    private static int RelativeSoftwareDepth(string key)
    {
        var parts = key.Split('\\').Skip(2).ToList();
        if (parts.Count > 0 && parts[0].Equals("WOW6432Node", StringComparison.OrdinalIgnoreCase)) parts.RemoveAt(0);
        return parts.Count;
    }

    private static bool IsSpecialKey(string key) =>
        key.Contains(@"\Classes\", StringComparison.OrdinalIgnoreCase) ||
        key.Contains(@"\App Paths\", StringComparison.OrdinalIgnoreCase) ||
        key.Contains(@"\Uninstall\", StringComparison.OrdinalIgnoreCase) ||
        key.Contains(@"\Clients\", StringComparison.OrdinalIgnoreCase);

    // ───────────────────────── Storage ─────────────────────────

    public static void Save(TraceRecord rec)
    {
        Directory.CreateDirectory(TraceRoot);
        var safe = string.Concat(rec.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        if (safe.Length == 0) safe = "trace";
        rec.FilePath = Path.Combine(TraceRoot, $"{rec.Date:yyyy-MM-dd_HH-mm-ss}_{safe}.json");
        File.WriteAllText(rec.FilePath, JsonSerializer.Serialize(rec, JsonOpts));
        Logger.Info($"Trace saved: {rec.FilePath} ({rec.Items.Count} items)");
    }

    public static List<TraceRecord> LoadAll()
    {
        var list = new List<TraceRecord>();
        if (!Directory.Exists(TraceRoot)) return list;
        foreach (var f in Directory.EnumerateFiles(TraceRoot, "*.json"))
        {
            try
            {
                var rec = JsonSerializer.Deserialize<TraceRecord>(File.ReadAllText(f));
                if (rec == null) continue;
                rec.FilePath = f;
                list.Add(rec);
            }
            catch { }
        }
        return list.OrderByDescending(r => r.Date).ToList();
    }

    public static void Delete(TraceRecord rec)
    {
        if (File.Exists(rec.FilePath)) File.Delete(rec.FilePath);
    }

    /// <summary>The newest trace that belongs to this program (by uninstall key or display name).</summary>
    public static TraceRecord? Find(InstalledProgram p)
    {
        if (p.IsForced) return null;
        var key = RegHelper.ToFullPath(p.Hive, p.View, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + p.SubKeyName);
        if (p.Hive == RegistryHive.CurrentUser) key = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\" + p.SubKeyName;

        return LoadAll().FirstOrDefault(r =>
            r.UninstallKeys.Any(u => u.Equals(key, StringComparison.OrdinalIgnoreCase)) ||
            r.DisplayNames.Any(n => n.Equals(p.Name, StringComparison.OrdinalIgnoreCase)));
    }

    // ───────────────────────── Installer ─────────────────────────

    /// <summary>Starts the installer (exe or msi) and returns its process.</summary>
    public static Process StartInstaller(string path)
    {
        var psi = path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
            ? new ProcessStartInfo("msiexec.exe", $"/i \"{path}\"") { UseShellExecute = true }
            : new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" };
        return Process.Start(psi) ?? throw new InvalidOperationException(Loc.T("E_ProcessNotStarted"));
    }
}

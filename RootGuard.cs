using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using UpRoot.Models;

namespace UpRoot.Services;

/// <summary>A program whose root was cut: it must not come back.</summary>
public sealed class GuardEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Display name when it was removed (e.g. "Avast Free Antivirus").</summary>
    public string Name { get; set; } = "";
    /// <summary>Distinctive word(s) used for matching (e.g. "avast").</summary>
    public string Keyword { get; set; } = "";
    public string Publisher { get; set; } = "";
    /// <summary>Authenticode signer of its files ("" if they were not signed).</summary>
    public string Signer { get; set; } = "";
    public DateTime Added { get; set; } = DateTime.Now;

    // Filled from the monitor's log when shown
    [System.Text.Json.Serialization.JsonIgnore] public int BlockedCount { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public DateTime? LastBlocked { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public string LastBlockedWhat { get; set; } = "";
}

/// <summary>What is known about a process or a newly registered program when checking it against the list.</summary>
public sealed record GuardCandidate(string Text, string Company, string Signer, bool InstallerLike);

/// <summary>
/// "Cut the root": a program is uninstalled together with everything that could bring it back, and is then
/// kept off the PC:
///   • its updaters / services / scheduled tasks / startup entries (also those in other folders, found by
///     the digital signature of their files) are removed with the leftovers;
///   • other installed programs of the same company that may reinstall it are pointed out;
///   • the background monitor stops its installers (by name AND signer) and reports it if it gets registered
///     again anyway (e.g. through a Windows Installer package).
/// The list is stored in %ProgramData%\UpRoot\guard.json; the monitor writes what it blocked to guard-events.log.
/// </summary>
public static class RootGuard
{
    public static string GuardFile => Path.Combine(Logger.DataRoot, "guard.json");
    public static string EventsFile => Path.Combine(Logger.DataRoot, "guard-events.log");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private static readonly object FileLock = new();

    // ───────────────────────── Storage ─────────────────────────

    public static List<GuardEntry> Load()
    {
        try
        {
            if (!File.Exists(GuardFile)) return new List<GuardEntry>();
            return JsonSerializer.Deserialize<List<GuardEntry>>(File.ReadAllText(GuardFile)) ?? new List<GuardEntry>();
        }
        catch (Exception ex)
        {
            Logger.Error("Guard list: " + ex.Message);
            return new List<GuardEntry>();
        }
    }

    public static void Save(List<GuardEntry> entries)
    {
        lock (FileLock)
        {
            Directory.CreateDirectory(Logger.DataRoot);
            var tmp = GuardFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(entries, JsonOpts));
            File.Move(tmp, GuardFile, overwrite: true);
        }
    }

    public static bool HasEntries => Load().Count > 0;

    /// <summary>Adds (or refreshes) an entry for a program; the same keyword + signer is kept once.</summary>
    public static GuardEntry Add(GuardEntry entry)
    {
        lock (FileLock)
        {
            var list = Load();
            var same = list.FirstOrDefault(e => e.Keyword.Equals(entry.Keyword, StringComparison.OrdinalIgnoreCase) &&
                                                e.Signer.Equals(entry.Signer, StringComparison.OrdinalIgnoreCase));
            if (same != null) list.Remove(same);
            list.Add(entry);
            Save(list);
            Logger.Info($"Root cut: {entry.Name} (keyword '{entry.Keyword}', signer '{entry.Signer}')");
            return entry;
        }
    }

    /// <summary>
    /// Takes the entries that match these programs off the list for a moment (so the monitor doesn't stop their
    /// uninstallers) and returns them; put them back with <see cref="Restore"/>.
    /// </summary>
    public static List<GuardEntry> SuspendFor(IEnumerable<InstalledProgram> programs)
    {
        lock (FileLock)
        {
            // A suspension left behind by a closed / crashed UpRoot is put back first
            RecoverSuspended();

            var list = Load();
            var hit = list.Where(e => programs.Any(p => Matches(e, new GuardCandidate(p.Name, p.Publisher, "", InstallerLike: true))))
                          .ToList();
            if (hit.Count == 0) return hit;

            // Written BEFORE the entries leave guard.json: whenever UpRoot stops (crash, closed, power cut),
            // they are in one of the two files and are put back (RecoverSuspended).
            SaveSuspended(new SuspendedState
            {
                Pid = Environment.ProcessId,
                StartTicks = OwnStartTicks(),
                Since = DateTime.Now,
                Entries = hit
            });
            list.RemoveAll(hit.Contains);
            Save(list);
            return hit;
        }
    }

    /// <summary>Puts suspended entries back (an entry with the same keyword + signer added meanwhile wins).</summary>
    public static void Restore(List<GuardEntry> suspended)
    {
        lock (FileLock)
        {
            if (suspended.Count == 0) return;
            var list = Load();
            foreach (var e in suspended)
                if (!list.Any(x => x.Keyword.Equals(e.Keyword, StringComparison.OrdinalIgnoreCase) &&
                                   x.Signer.Equals(e.Signer, StringComparison.OrdinalIgnoreCase)))
                    list.Add(e);
            Save(list);
            DeleteSuspended();
        }
    }

    // ───────────────────────── Suspension that survives a crash ─────────────────────────

    public sealed class SuspendedState
    {
        public int Pid { get; set; }
        public long StartTicks { get; set; }
        public DateTime Since { get; set; }
        public List<GuardEntry> Entries { get; set; } = new();
    }

    public static string SuspendedFile => Path.Combine(Logger.DataRoot, "guard-suspended.json");

    /// <summary>The longest any uninstall may keep the guard suspended (uninstallers are waited for up to 30 min).</summary>
    public static readonly TimeSpan MaxSuspension = TimeSpan.FromHours(3);

    public static bool HasSuspended => File.Exists(SuspendedFile);

    /// <summary>
    /// Puts back entries suspended by an UpRoot that no longer runs (or that kept them too long).
    /// Called at start-up and by the monitor. Returns true if something was put back.
    /// </summary>
    public static bool RecoverSuspended(Func<int, long, bool>? ownerAlive = null)
    {
        try
        {
            if (!File.Exists(SuspendedFile)) return false;
            SuspendedState? st;
            try { st = JsonSerializer.Deserialize<SuspendedState>(File.ReadAllText(SuspendedFile)); }
            catch { st = null; }
            if (st == null || st.Entries.Count == 0) { DeleteSuspended(); return false; }

            ownerAlive ??= OwnerAlive;
            bool expired = DateTime.Now - st.Since > MaxSuspension || st.Since > DateTime.Now.AddMinutes(5);
            if (!expired && ownerAlive(st.Pid, st.StartTicks)) return false;

            Restore(st.Entries);
            Logger.Info($"Guard: {st.Entries.Count} suspended entries put back (owner gone or too old)");
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("Guard recover: " + ex.Message);
            return false;
        }
    }

    private static bool OwnerAlive(int pid, long startTicks)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            if (p.HasExited) return false;
            try { return p.StartTime.ToUniversalTime().Ticks == startTicks; }
            catch { return true; }   // can't read it: assume alive (MaxSuspension still applies)
        }
        catch (ArgumentException) { return false; }   // no such process
        catch { return true; }
    }

    private static long OwnStartTicks()
    {
        try
        {
            using var p = System.Diagnostics.Process.GetCurrentProcess();
            return p.StartTime.ToUniversalTime().Ticks;
        }
        catch { return 0; }
    }

    private static void SaveSuspended(SuspendedState st)
    {
        lock (FileLock)
        {
            Directory.CreateDirectory(Logger.DataRoot);
            var tmp = SuspendedFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(st, JsonOpts));
            File.Move(tmp, SuspendedFile, overwrite: true);
        }
    }

    private static void DeleteSuspended()
    {
        lock (FileLock)
        {
            try { File.Delete(SuspendedFile); } catch { }
        }
    }

    /// <summary>Uninstallers are never stopped (removing a program that came back must always work).</summary>
    public static bool LooksLikeUninstaller(string fileName, string? commandLine) =>
        Regex.IsMatch(fileName ?? "", @"unins|uninst|uninstall|remove", RegexOptions.IgnoreCase) ||
        Regex.IsMatch(commandLine ?? "", @"(^|[\s/\-])(uninstall|uninst|remove)\b|[/\-]x\s*[\{""]|[/\-]x\s+\S+\.msi", RegexOptions.IgnoreCase);

    public static void Remove(string id)
    {
        lock (FileLock)
        {
            var list = Load();
            if (list.RemoveAll(e => e.Id == id) > 0) Save(list);
        }
    }

    /// <summary>Written by the monitor: one JSON line per event.</summary>
    public static void LogEvent(GuardEntry e, string kind, string what)
    {
        try
        {
            lock (FileLock)
            {
                Directory.CreateDirectory(Logger.DataRoot);
                var line = JsonSerializer.Serialize(new { t = DateTime.Now, id = e.Id, kind, what });
                File.AppendAllText(EventsFile, line + Environment.NewLine);

                // Keep the log small: the newest 2000 events
                if (new FileInfo(EventsFile).Length > 512 * 1024)
                {
                    var keep = File.ReadAllLines(EventsFile).TakeLast(2000).ToArray();
                    File.WriteAllLines(EventsFile, keep);
                }
            }
        }
        catch { }
    }

    /// <summary>Counts of blocked attempts per entry (from the monitor's log).</summary>
    public static void FillStats(List<GuardEntry> entries)
    {
        try
        {
            if (!File.Exists(EventsFile)) return;
            var byId = entries.ToDictionary(e => e.Id);
            foreach (var line in File.ReadLines(EventsFile))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    var id = r.GetProperty("id").GetString() ?? "";
                    if (!byId.TryGetValue(id, out var e)) continue;
                    e.BlockedCount++;
                    var t = r.GetProperty("t").GetDateTime();
                    if (e.LastBlocked == null || t > e.LastBlocked)
                    {
                        e.LastBlocked = t;
                        e.LastBlockedWhat = r.GetProperty("what").GetString() ?? "";
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    // ───────────────────────── Identity of a program ─────────────────────────

    private static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "free", "antivirus", "anti", "virus", "internet", "security", "total", "protection", "browser", "stable", "beta",
        "x64", "x86", "bit", "edition", "version", "pro", "premium", "plus", "setup", "the", "for", "windows", "update",
        "updater", "software", "app", "application", "player", "tool", "tools", "suite", "pc", "home", "lite",
        "portable", "desktop", "client", "service", "services", "launcher", "by", "and", "of", "inc", "llc", "ltd",
        "corporation", "new", "online", "offline", "installer", "install", "web", "cloud"
    };

    /// <summary>
    /// Lower-case words of a text, split at separators — plus the CamelCase parts of each word
    /// ("AvastBrowserSetup.exe" → avastbrowsersetup, avast, browser, setup, exe). Accents are removed and µ reads as u.
    /// </summary>
    public static List<string> Tokens(string text)
    {
        var plain = PlainTokens(text);
        var camel = Regex.Split(Regex.Replace(Simplify(text ?? ""), @"(?<=\p{Ll})(?=\p{Lu})", " ").ToLowerInvariant(), @"[^\p{L}\p{N}]+")
                         .Where(w => w.Length > 0);
        return plain.Concat(camel.Where(w => !plain.Contains(w))).ToList();
    }

    /// <summary>Words split only at separators (no CamelCase split: "McAfee" stays "mcafee").</summary>
    public static List<string> PlainTokens(string text) =>
        Regex.Split(Simplify(text ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToList();

    /// <summary>Removes accents; µ / μ → u (µTorrent).</summary>
    public static string Simplify(string text)
    {
        var s = text.Replace('µ', 'u').Replace('μ', 'u').Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var ch in s)
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        return sb.ToString().Normalize(System.Text.NormalizationForm.FormC);
    }

    /// <summary>
    /// The distinctive word(s) of a program name: "Avast Free Antivirus" → "avast", "AVG AntiVirus FREE" → "avg".
    /// When the first word is just the company ("Google Chrome" by Google) the product word is added
    /// ("google chrome"), so the company's other programs (Google Drive…) are not affected.
    /// </summary>
    public static string KeywordOf(string name, string publisher = "")
    {
        var words = PlainTokens(name).Where(w => !Regex.IsMatch(w, @"^\d+$") && !Regex.IsMatch(w, @"^v?\d+(\.\d+)*$")).ToList();
        var distinctive = words.Where(w => w.Length >= 3 && !GenericWords.Contains(w)).ToList();
        var first = distinctive.FirstOrDefault();
        if (first != null)
        {
            var company = BundleDetector.NormPublisher(publisher).Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (company != null && company == first && distinctive.Count >= 2)
                return first + " " + distinctive[1];
            return first;
        }
        // Nothing distinctive ("360 Total Security") → the whole name as a phrase
        return string.Join(' ', PlainTokens(name));
    }

    /// <summary>The program's main executable (for its signature): icon exe, uninstaller, or the biggest exe in its folder.</summary>
    public static string? MainExe(InstalledProgram p)
    {
        try
        {
            var icon = (p.DisplayIconPath ?? "").Trim();
            int comma = icon.LastIndexOf(',');
            if (comma > 2) icon = icon[..comma];
            icon = Environment.ExpandEnvironmentVariables(icon.Trim().Trim('"'));
            if (icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(icon)) return icon;
        }
        catch { }

        try
        {
            var dir = p.InstallLocation;
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) && SafetyGuard.IsPathSafeToDelete(dir))
            {
                var exe = new DirectoryInfo(dir).EnumerateFiles("*.exe")
                    .Where(f => !f.Name.StartsWith("unins", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.Length).FirstOrDefault();
                if (exe != null) return exe.FullName;
            }
        }
        catch { }

        try
        {
            var u = StartupService.ExeOf(p.UninstallString);
            if (u != null && File.Exists(u) && !IsWindowsFile(u)) return u;
        }
        catch { }
        return null;
    }

    /// <summary>Signer of the program's files, "" if unsigned or signed only by Microsoft's installer.</summary>
    public static string SignerOf(InstalledProgram p)
    {
        var exe = MainExe(p);
        if (exe == null) return "";
        var signer = SignerCache.Get(exe);
        bool msProgram = p.Publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
        if (!msProgram && signer.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) return "";
        return signer;
    }

    public static GuardEntry EntryFor(InstalledProgram p, string signer) => new()
    {
        Name = p.Name,
        Keyword = KeywordOf(p.Name, p.Publisher),
        Publisher = p.Publisher,
        Signer = signer
    };

    // ───────────────────────── Matching (pure, unit-tested) ─────────────────────────

    /// <summary>
    /// Does the candidate (a starting process or a newly registered program) belong to the entry?
    ///  • Signed by someone else than the entry's signer → never.
    ///  • Microsoft-signed → never (unless the entry itself is Microsoft's).
    ///  • Same signer → the keyword must appear as a word, or as the start of a word ("avastui").
    ///  • Signature unknown on one side → the keyword must appear as a whole word AND the company must match
    ///    (or the candidate must look like an installer).
    /// </summary>
    public static bool Matches(GuardEntry e, GuardCandidate c)
    {
        if (string.IsNullOrWhiteSpace(e.Keyword)) return false;
        bool entryMs = e.Signer.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
        if (!entryMs && c.Signer.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) return false;

        bool bothSigned = e.Signer != "" && c.Signer != "";
        if (bothSigned && !e.Signer.Equals(c.Signer, StringComparison.OrdinalIgnoreCase)) return false;

        var tokens = Tokens(c.Text);
        var kw = PlainTokens(e.Keyword);
        if (kw.Count == 0) return false;

        bool wholeWord = kw.Count == 1
            ? tokens.Contains(kw[0])
            : (" " + string.Join(' ', tokens) + " ").Contains(" " + string.Join(' ', kw) + " ");
        bool prefix = kw.Count == 1 && kw[0].Length >= 4 && tokens.Any(t => t.StartsWith(kw[0], StringComparison.Ordinal));

        if (bothSigned) return wholeWord || prefix;

        if (!wholeWord) return false;
        bool companyOk = e.Publisher != "" && c.Company != "" && BundleDetector.SamePublisher(e.Publisher, c.Company);
        return companyOk || c.InstallerLike || (e.Publisher == "" && e.Signer == "");
    }

    public static GuardEntry? FindMatch(IEnumerable<GuardEntry> entries, GuardCandidate c) =>
        entries.FirstOrDefault(e => Matches(e, c));

    // ───────────────────────── Root scan (what could bring it back) ─────────────────────────

    /// <summary>
    /// After the uninstall: services, scheduled tasks and startup entries that belong to the program by their
    /// signature or name — also when they live in another folder (shared updaters, "Common Files"). Entries whose
    /// executable is inside another installed program's folder are left alone (they belong to that program);
    /// that program is reported in <paramref name="related"/> instead.
    /// </summary>
    public static List<LeftoverItem> FindReinstallSources(GuardEntry e, IReadOnlyList<InstalledProgram> others,
        out List<InstalledProgram> related)
    {
        var items = new Dictionary<string, LeftoverItem>(StringComparer.OrdinalIgnoreCase);
        var relatedSet = new Dictionary<string, InstalledProgram>(StringComparer.OrdinalIgnoreCase);

        var otherDirs = others
            .Select(o => (o, dir: ProgramDir(o)))
            .Where(t => t.dir != null)
            .ToList();

        InstalledProgram? OwnerOf(string exe)
        {
            string full;
            try { full = SafetyGuard.Norm(exe); } catch { return null; }
            return otherDirs.FirstOrDefault(t => SafetyGuard.IsSameOrInside(full, t.dir!)).o;
        }

        void Consider(LeftoverKind kind, string path, string? valueName, string? exe, string nameText)
        {
            Confidence? conf = null;
            string reason = "";
            if (!string.IsNullOrEmpty(exe) && IsWindowsFile(exe)) return;

            if (!string.IsNullOrEmpty(exe))
            {
                var owner = OwnerOf(exe);
                if (owner != null)
                {
                    // Belongs to another program — if that program is from the same company, it may bring it back
                    if (Related(e, owner)) relatedSet[BundleDetector.IdOf(owner)] = owner;
                    return;
                }
                var signer = File.Exists(exe) ? SignerCache.Get(exe) : "";
                if (e.Signer != "" && signer.Equals(e.Signer, StringComparison.OrdinalIgnoreCase))
                {
                    conf = Confidence.High;
                    reason = Loc.F("RootSrcSigner", e.Signer, exe);
                }
                else if (signer != "" && e.Signer != "" && !signer.Equals(e.Signer, StringComparison.OrdinalIgnoreCase))
                {
                    return;   // signed by another company → not this program's
                }
            }

            if (conf == null && NameHit(e, nameText + " " + (exe ?? "")))
            {
                conf = Confidence.Medium;
                reason = Loc.F("RootSrcName", e.Keyword, exe ?? nameText);
            }
            if (conf == null) return;

            var item = new LeftoverItem { Kind = kind, Path = path, ValueName = valueName, Confidence = conf.Value, Reason = reason };
            if (!items.TryGetValue(item.Key, out var have) || have.Confidence < item.Confidence) items[item.Key] = item;
        }

        // Services (Win32 services, not drivers)
        try
        {
            using var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var services = b.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (services != null)
                foreach (var name in services.GetSubKeyNames())
                {
                    try
                    {
                        using var s = services.OpenSubKey(name);
                        if (s == null) continue;
                        int type = Convert.ToInt32(s.GetValue("Type") ?? 0);
                        if (type < 0x10) continue;
                        var image = s.GetValue("ImagePath")?.ToString() ?? "";
                        var display = s.GetValue("DisplayName")?.ToString() ?? "";
                        if (display.StartsWith('@')) display = "";
                        Consider(LeftoverKind.Service, name, null, StartupService.ExeOf(image), name + " " + display);
                    }
                    catch { }
                }
        }
        catch { }

        // Scheduled tasks (not Microsoft's own folder)
        var tasksDir = Path.Combine(Environment.SystemDirectory, "Tasks");
        if (Directory.Exists(tasksDir))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(tasksDir, "*", new EnumerationOptions
                { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }).ToList();
            }
            catch { files = Array.Empty<string>(); }

            foreach (var f in files)
            {
                var rel = Path.GetRelativePath(tasksDir, f);
                if (rel.StartsWith("Microsoft" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var x = XDocument.Load(f);
                    var cmd = x.Descendants().FirstOrDefault(d => d.Name.LocalName == "Command")?.Value ?? "";
                    var exe = string.IsNullOrWhiteSpace(cmd) ? null : Environment.ExpandEnvironmentVariables(cmd.Trim().Trim('"'));
                    Consider(LeftoverKind.ScheduledTask, "\\" + rel, null, exe, rel);
                }
                catch { }
            }
        }

        // Run / RunOnce values
        foreach (var run in TraceService.RunKeys())
        {
            try
            {
                using var k = RegHelper.Open(run, false);
                if (k == null) continue;
                foreach (var v in k.GetValueNames())
                {
                    var cmd = k.GetValue(v)?.ToString() ?? "";
                    Consider(LeftoverKind.StartupEntry, run, v, StartupService.ExeOf(cmd), v);
                }
            }
            catch { }
        }

        // Other installed programs of the same company (by publisher or signature) may reinstall it
        foreach (var o in others)
            if (CriticalGuard.Check(o) == CriticalLevel.None && Related(e, o))
                relatedSet[BundleDetector.IdOf(o)] = o;

        related = relatedSet.Values.OrderBy(p => p.Name).ToList();
        return items.Values.ToList();
    }

    private static bool Related(GuardEntry e, InstalledProgram o)
    {
        if (e.Publisher != "" && BundleDetector.SamePublisher(e.Publisher, o.Publisher)) return true;
        return e.Signer != "" && SignerOf(o).Equals(e.Signer, StringComparison.OrdinalIgnoreCase);
    }

    private static bool NameHit(GuardEntry e, string text)
    {
        var kw = PlainTokens(e.Keyword);
        if (kw.Count == 0) return false;
        var tokens = Tokens(text);
        return kw.Count == 1
            ? tokens.Contains(kw[0])
            : (" " + string.Join(' ', tokens) + " ").Contains(" " + string.Join(' ', kw) + " ");
    }

    /// <summary>A program's own folder (install location, else the folder of its icon / uninstaller), or null.</summary>
    public static string? ProgramDir(InstalledProgram p)
    {
        try
        {
            string? dir = !string.IsNullOrWhiteSpace(p.InstallLocation) ? p.InstallLocation : null;
            if (dir == null)
            {
                var exe = MainExe(p);
                if (exe != null) dir = Path.GetDirectoryName(exe);
            }
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
            var full = SafetyGuard.Norm(dir);
            return SafetyGuard.IsPathSafeToDelete(full) ? full : null;   // never Program Files / Windows / user folders
        }
        catch { return null; }
    }

    public static bool IsWindowsFile(string path)
    {
        try
        {
            var win = SafetyGuard.Norm(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            return win != "" && SafetyGuard.IsSameOrInside(SafetyGuard.Norm(path), win);
        }
        catch { return false; }
    }

    // ───────────────────────── Windows' own silent installs ─────────────────────────

    private const string CdmKey = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private static readonly string[] CdmValues = { "SilentInstalledAppsEnabled", "PreInstalledAppsEnabled", "OemPreInstalledAppsEnabled" };

    /// <summary>Windows installs "suggested" Store apps (games, promos) by itself unless this is turned off.</summary>
    public static bool WindowsSuggestedAppsBlocked
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(CdmKey);
                return k != null && Convert.ToInt32(k.GetValue("SilentInstalledAppsEnabled") ?? 1) == 0;
            }
            catch { return false; }
        }
    }

    public static void SetWindowsSuggestedAppsBlocked(bool block)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(CdmKey, true))
            foreach (var v in CdmValues) k.SetValue(v, block ? 0 : 1, RegistryValueKind.DWord);

        // Also the machine policy (honoured by Pro / Enterprise / Education; harmless on Home)
        try
        {
            using var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            if (block)
            {
                using var p = b.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true);
                p.SetValue("DisableWindowsConsumerFeatures", 1, RegistryValueKind.DWord);
            }
            else
            {
                using var p = b.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\CloudContent", true);
                p?.DeleteValue("DisableWindowsConsumerFeatures", false);
            }
        }
        catch (Exception ex) { Logger.Error("CloudContent policy: " + ex.Message); }
        Logger.Info("Windows suggested apps " + (block ? "blocked" : "allowed"));
    }
}

/// <summary>Authenticode signer per file, cached by path + last write time (signature checks are slow).</summary>
public static class SignerCache
{
    private static readonly Dictionary<string, (DateTime stamp, string signer)> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Lock = new();

    public static string Get(string path)
    {
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(path); } catch { return ""; }
        lock (Lock)
        {
            if (Cache.TryGetValue(path, out var hit) && hit.stamp == stamp) return hit.signer;
        }
        var signer = BackgroundAnalyzer.GetSigner(path);
        lock (Lock)
        {
            if (Cache.Count > 5000) Cache.Clear();
            Cache[path] = (stamp, signer);
        }
        return signer;
    }
}

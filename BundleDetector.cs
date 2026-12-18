using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using UpRoot.Models;

namespace UpRoot.Services;

/// <summary>How sure we are that a program came along with another one.</summary>
public enum BundleEvidence
{
    /// <summary>UpRoot recorded the installation: the same installer added both programs. Certain.</summary>
    Traced = 0,
    /// <summary>A program known for being bundled was installed within minutes of another program.</summary>
    Likely = 1,
    /// <summary>Two unrelated programs were installed within a couple of minutes of each other. Check it yourself.</summary>
    Possible = 2,
    /// <summary>A program known for being bundled, but there is no proof of how it got here.</summary>
    KnownOnly = 3
}

/// <summary>Install time of one program and how it was worked out (input of the pure analysis).</summary>
public sealed class ProgramTimeInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Publisher { get; init; } = "";
    public DateTime? Time { get; init; }
    /// <summary>Runtimes, drivers, Windows parts and UpRoot itself are never reported as bundled.</summary>
    public bool Excluded { get; init; }
    public BundlewareInfo? Known { get; init; }
}

/// <summary>One installation recorded by UpRoot that registered more than one program.</summary>
public sealed class TracedSession
{
    public string Installer { get; init; } = "";       // installer file name
    public DateTime Date { get; init; }
    public List<string> ProgramIds { get; init; } = new();   // programs of this session that are still installed
}

/// <summary>"Child came with parent" — result of the analysis.</summary>
public sealed record BundleLink(string ChildId, string? ParentId, string ParentName, BundleEvidence Evidence,
                                TimeSpan? Gap, string? Installer);

/// <summary>
/// Finds programs that were installed together with another program, usually without the user asking for them.
///
/// Evidence, from strongest to weakest:
///   1. Traced   — UpRoot's own record of an installation (automatic tracking or traced install) contains
///                 more than one new program. The installer that added them is known exactly.
///   2. Likely   — a program from the known-bundleware list was installed ≤ 10 minutes after another program
///                 from a different publisher.
///   3. Possible — two programs from different publishers were installed ≤ 3 minutes apart (only reported when
///                 it was not a mass install such as setting up a new PC).
///   4. KnownOnly — known bundleware with no time evidence (how it arrived is unknown).
/// Install times come from the Windows Installer event log (exact), the program folder's creation time and
/// the uninstall key's last write time; times that disagree with the program's InstallDate are ignored.
/// Runtimes, drivers and Windows components are never reported.
/// </summary>
public static class BundleDetector
{
    public static readonly TimeSpan LikelyWindow = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan PossibleWindow = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan ClusterGap = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ClusterSpan = TimeSpan.FromMinutes(30);
    public const int MassInstallCount = 8;

    // ───────────────────────── Pure analysis (unit-tested) ─────────────────────────

    /// <summary>Time-based links: groups programs installed close together and decides who brought whom.</summary>
    public static List<BundleLink> AnalyzeTimes(IReadOnlyList<ProgramTimeInfo> programs)
    {
        var result = new List<BundleLink>();
        var timed = programs.Where(p => p.Time.HasValue).OrderBy(p => p.Time!.Value).ToList();
        if (timed.Count < 2) return result;

        // Clusters: consecutive installs ≤ ClusterGap apart, each cluster ≤ ClusterSpan long
        var clusters = new List<List<ProgramTimeInfo>>();
        var current = new List<ProgramTimeInfo> { timed[0] };
        for (int i = 1; i < timed.Count; i++)
        {
            var t = timed[i].Time!.Value;
            if (t - current[^1].Time!.Value > ClusterGap || t - current[0].Time!.Value > ClusterSpan)
            {
                clusters.Add(current);
                current = new List<ProgramTimeInfo>();
            }
            current.Add(timed[i]);
        }
        clusters.Add(current);

        foreach (var cluster in clusters)
        {
            var members = cluster.Where(p => !p.Excluded).ToList();
            if (members.Count < 2) continue;
            bool massInstall = cluster.Count >= MassInstallCount;   // e.g. a new PC being set up

            // Parent: the earliest program that is not itself known bundleware (else the earliest one)
            var parent = members.FirstOrDefault(p => p.Known == null) ?? members[0];

            foreach (var m in members)
            {
                if (ReferenceEquals(m, parent) || SamePublisher(m.Publisher, parent.Publisher)) continue;
                var gap = (m.Time!.Value - parent.Time!.Value).Duration();

                if (m.Known != null && gap <= LikelyWindow)
                    result.Add(new BundleLink(m.Id, parent.Id, parent.Name, BundleEvidence.Likely, gap, null));
                else if (!massInstall && m.Known == null && gap <= PossibleWindow)
                    result.Add(new BundleLink(m.Id, parent.Id, parent.Name, BundleEvidence.Possible, gap, null));
            }
        }
        return result;
    }

    /// <summary>
    /// Links from UpRoot's own installation records. The session's main program is the one whose name matches
    /// the installer's file name; every other program of the session came with it. When the main program can't be
    /// told apart, all programs of the session are reported as installed together.
    /// </summary>
    public static List<BundleLink> AnalyzeTraces(IReadOnlyList<TracedSession> sessions, IReadOnlyDictionary<string, ProgramTimeInfo> byId)
    {
        var result = new List<BundleLink>();
        foreach (var s in sessions)
        {
            // Runtimes etc. don't count: a game that installed its own VC++ runtime is not a "bundle"
            var progs = s.ProgramIds.Where(byId.ContainsKey).Select(id => byId[id]).Where(p => !p.Excluded).ToList();
            if (progs.Count < 2) continue;

            var main = PickMainProgram(progs, s.Installer);
            var label = s.Installer;
            foreach (var p in progs)
            {
                if (main != null && (ReferenceEquals(p, main) || SamePublisher(p.Publisher, main.Publisher))) continue;
                result.Add(new BundleLink(p.Id, main?.Id, main?.Name ?? label, BundleEvidence.Traced, null, s.Installer));
            }
        }
        return result;
    }

    /// <summary>The program whose name shares the most words with the installer's file name (null if none).</summary>
    public static ProgramTimeInfo? PickMainProgram(IReadOnlyList<ProgramTimeInfo> progs, string installer)
    {
        var installerWords = Words(Path.GetFileNameWithoutExtension(installer ?? ""));
        ProgramTimeInfo? best = null;
        int bestScore = 0;
        foreach (var p in progs)
        {
            // A word counts when equal, or when one contains the other (≥ 4 letters): "utorrent" ~ "torrent"
            int score = Words(p.Name).Count(w => installerWords.Any(i =>
                i == w || (Math.Min(i.Length, w.Length) >= 4 && (i.Contains(w) || w.Contains(i)))));
            if (score > bestScore) { best = p; bestScore = score; }
        }
        return best;
    }

    /// <summary>Strongest evidence per program; then known bundleware without evidence.</summary>
    public static List<BundleLink> Combine(IReadOnlyList<ProgramTimeInfo> programs, List<BundleLink> traced, List<BundleLink> timed)
    {
        var best = new Dictionary<string, BundleLink>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in traced.Concat(timed))
            if (!best.TryGetValue(l.ChildId, out var have) || l.Evidence < have.Evidence) best[l.ChildId] = l;

        foreach (var p in programs.Where(p => p.Known != null && !p.Excluded && !best.ContainsKey(p.Id)))
            best[p.Id] = new BundleLink(p.Id, null, "", BundleEvidence.KnownOnly, null, null);

        // A parent that is itself reported as bundled is fine (chains like A → B → C stay visible)
        return best.Values.OrderBy(l => l.Evidence).ThenBy(l => l.ParentName).ToList();
    }

    private static readonly Regex CompanySuffix = new(
        @"\b(inc|incorporated|corp|corporation|co|company|ltd|limited|llc|l\.l\.c|gmbh|ag|sa|s\.a|s\.r\.o|sro|bv|b\.v|oy|ab|as|plc|pty|software|technologies|technology|labs|group|holdings)\b\.?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string NormPublisher(string publisher)
    {
        var s = CompanySuffix.Replace(publisher ?? "", " ");
        s = Regex.Replace(s, @"[^\p{L}\p{N}]+", " ").Trim().ToLowerInvariant();
        return s;
    }

    /// <summary>Same company (first word of the normalized publisher). Unknown publishers never match.</summary>
    public static bool SamePublisher(string a, string b)
    {
        var x = NormPublisher(a).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var y = NormPublisher(b).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return x.Length > 0 && y.Length > 0 && x[0] == y[0];
    }

    private static HashSet<string> Words(string s) =>
        RootGuard.Tokens(s ?? "")
             .Where(w => w.Length >= 3 && !Regex.IsMatch(w, @"^\d+$") &&
                         w is not ("setup" or "install" or "installer" or "win" or "x64" or "x86" or "full" or "online" or "offline" or "free" or "web"))
             .ToHashSet();

    // ───────────────────────── Collecting the facts (Windows) ─────────────────────────

    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Stable id of an installed program (its uninstall key, view-aware).</summary>
    public static string IdOf(InstalledProgram p) => CanonicalKey(p).ToLowerInvariant();

    /// <summary>The uninstall key path in the form used by traces (WOW6432Node spelled out for 32-bit).</summary>
    public static string CanonicalKey(InstalledProgram p) =>
        p.Hive == RegistryHive.CurrentUser
            ? $@"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\{p.SubKeyName}"
            : p.View == RegistryView.Registry32
                ? $@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{p.SubKeyName}"
                : $@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{p.SubKeyName}";

    /// <summary>Full scan: install times, traces, known bundleware → links (run off the UI thread).</summary>
    public static List<BundleLink> Scan(IReadOnlyList<InstalledProgram> installed, IProgress<string>? progress = null)
    {
        progress?.Report(Loc.T("BnReadingEvents"));
        var msiEvents = ReadMsiInstallEvents();

        progress?.Report(Loc.T("BnReadingTimes"));
        var infos = new List<ProgramTimeInfo>();
        foreach (var p in installed)
        {
            if (p.IsForced) continue;
            var level = CriticalGuard.Check(p);
            var known = KnownBundleware.Match(p.Name, p.Publisher);
            infos.Add(new ProgramTimeInfo
            {
                Id = IdOf(p),
                Name = p.Name,
                Publisher = p.Publisher,
                Time = InstallTime(p, msiEvents),
                // Runtimes / drivers / Windows parts / UpRoot are never "bundled" (a "Driver Booster" still is)
                Excluded = level == CriticalLevel.Self || (level != CriticalLevel.None && known == null),
                Known = known
            });
        }
        var byId = infos.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        progress?.Report(Loc.T("BnReadingTraces"));
        var sessions = new List<TracedSession>();
        var byKey = installed.GroupBy(CanonicalKey, StringComparer.OrdinalIgnoreCase)
                             .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var rec in TraceService.LoadAll())
        {
            if (rec.UninstallKeys.Count < 2) continue;
            var ids = rec.UninstallKeys.Where(byKey.ContainsKey).Select(k => IdOf(byKey[k])).Distinct().ToList();
            sessions.Add(new TracedSession
            {
                Installer = Path.GetFileName(rec.Installer),
                Date = rec.Date,
                ProgramIds = ids
            });
        }

        return Combine(infos, AnalyzeTraces(sessions, byId), AnalyzeTimes(infos));
    }

    /// <summary>
    /// Best install time of a program, or null when nothing reliable is known.
    /// Candidates: Windows Installer event (exact), the install folder's creation time, the uninstall key's last
    /// write time. A candidate that falls on another day than the program's InstallDate is ignored — it was
    /// changed by an update later. Without an InstallDate, folder and key time must agree (≤ 1 hour).
    /// </summary>
    public static DateTime? InstallTime(InstalledProgram p, IReadOnlyDictionary<string, List<DateTime>> msiEvents)
    {
        DateTime? installDay = null;
        if (DateTime.TryParseExact(p.InstallDateRaw?.Trim(), "yyyyMMdd", null,
                System.Globalization.DateTimeStyles.None, out var d)) installDay = d.Date;

        var candidates = new List<DateTime>();

        // 1) Windows Installer event with the same product name
        if (msiEvents.TryGetValue(p.Name.Trim().ToLowerInvariant(), out var times) && times.Count > 0)
        {
            var match = installDay.HasValue ? times.Where(t => t.Date == installDay.Value).ToList() : times;
            if (match.Count > 0) return match.Max();   // exact; the newest install of that day
        }

        // 2) Folder creation time (not for shared folders like Program Files)
        var folderTime = FolderTime(p);
        // 3) Uninstall key last write time
        var keyTime = KeyLastWrite(p);

        if (installDay.HasValue)
        {
            if (folderTime?.Date == installDay) candidates.Add(folderTime.Value);
            if (keyTime?.Date == installDay) candidates.Add(keyTime.Value);
        }
        else if (folderTime.HasValue && keyTime.HasValue && (folderTime.Value - keyTime.Value).Duration() <= TimeSpan.FromHours(1))
        {
            candidates.Add(folderTime.Value);
            candidates.Add(keyTime.Value);
        }

        return candidates.Count > 0 ? candidates.Min() : null;
    }

    private static DateTime? FolderTime(InstalledProgram p)
    {
        try
        {
            var dir = p.InstallLocation;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
            var full = SafetyGuard.Norm(dir);
            if (!SafetyGuard.IsPathSafeToDelete(full)) return null;   // Program Files, Windows, user folders…
            return Directory.GetCreationTime(full);
        }
        catch { return null; }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryInfoKey(SafeRegistryHandle hKey, IntPtr lpClass, IntPtr lpcchClass, IntPtr lpReserved,
        IntPtr lpcSubKeys, IntPtr lpcbMaxSubKeyLen, IntPtr lpcbMaxClassLen, IntPtr lpcValues, IntPtr lpcbMaxValueNameLen,
        IntPtr lpcbMaxValueLen, IntPtr lpcbSecurityDescriptor, out long lpftLastWriteTime);

    public static DateTime? KeyLastWrite(InstalledProgram p)
    {
        try
        {
            using var b = RegistryKey.OpenBaseKey(p.Hive, p.View);
            using var k = b.OpenSubKey(UninstallPath + "\\" + p.SubKeyName);
            if (k == null) return null;
            if (RegQueryInfoKey(k.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out long ft) != 0 || ft <= 0) return null;
            return DateTime.FromFileTime(ft);
        }
        catch { return null; }
    }

    /// <summary>Windows Installer "product installed" events: product name (lower case) → times.</summary>
    public static Dictionary<string, List<DateTime>> ReadMsiInstallEvents()
    {
        var map = new Dictionary<string, List<DateTime>>(StringComparer.OrdinalIgnoreCase);
        // 1033: "Windows Installer installed the product" (Properties[0] = product name)
        // 11707: "Product: <name> -- Installation completed successfully."
        const string script =
            "$e=@(Get-WinEvent -FilterHashtable @{LogName='Application';ProviderName='MsiInstaller';Id=1033,11707} -MaxEvents 4000 -ErrorAction SilentlyContinue | " +
            "ForEach-Object { [pscustomobject]@{ t=$_.TimeCreated.ToString('o'); id=$_.Id; v=[string]$_.Properties[0].Value } });" +
            "ConvertTo-Json -InputObject $e -Compress";
        try
        {
            var (code, output, _) = PowerShellRunner.Run(script, 120_000);
            if (code != 0 || string.IsNullOrWhiteSpace(output)) return map;
            using var doc = JsonDocument.Parse(output);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return map;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var t = e.TryGetProperty("t", out var tv) ? tv.GetString() : null;
                var v = e.TryGetProperty("v", out var vv) ? vv.GetString() ?? "" : "";
                int id = e.TryGetProperty("id", out var iv) && iv.TryGetInt32(out var n) ? n : 0;
                if (t == null || !DateTime.TryParse(t, null, System.Globalization.DateTimeStyles.RoundtripKind, out var time)) continue;
                var name = id == 11707 ? ParseProduct11707(v) : v.Trim();
                if (name.Length == 0) continue;
                var key = name.ToLowerInvariant();
                if (!map.TryGetValue(key, out var list)) map[key] = list = new List<DateTime>();
                list.Add(time.ToLocalTime());
            }
        }
        catch (Exception ex) { Logger.Error("MSI events: " + ex.Message); }
        return map;
    }

    /// <summary>"Product: Avast Free Antivirus -- Installation completed successfully." → "Avast Free Antivirus".</summary>
    public static string ParseProduct11707(string message)
    {
        var m = Regex.Match(message ?? "", @"^\s*Product:\s*(.+?)\s+--\s", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }
}

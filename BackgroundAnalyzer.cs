using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Windows.Media;
using UpRoot.Models;

namespace UpRoot.Services;

public enum BgCategory
{
    Suspicious,   // listed first
    Updater,
    Background,
    Foreground,   // has a window — the user is using it
    Hardware,
    Security,
    System
}

/// <summary>Facts about one program (all processes of one exe) used for classification.</summary>
public record BgFacts(
    string Name, string Path, string Company, string Signer,
    bool HasWindow, string WindowsDir, IReadOnlyList<string> UserFolders,
    bool SignatureValid = false);

/// <summary>A program running in the background that the user probably doesn't need.</summary>
public class BackgroundFinding : Checkable
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";            // exe name
    public string Description { get; init; } = "";
    public string Company { get; init; } = "";
    public string Signer { get; init; } = "";
    /// <summary>Windows verified the embedded digital signature (not just read the certificate's name).</summary>
    public bool SignatureValid { get; init; }
    public BgCategory Category { get; init; }
    public string ReasonKey { get; init; } = "";
    public List<int> Pids { get; init; } = new();
    public double Cpu { get; init; }
    public long Memory { get; init; }
    public InstalledProgram? Owner { get; init; }
    public List<StartupRef> Startup { get; init; } = new();
    public ImageSource? Icon { get; init; }

    // Display
    public string CategoryText => Loc.T("BgCat_" + Category);
    public string Reason => Loc.T(ReasonKey);
    public string CpuText => Cpu < 0.1 ? "0" : Cpu.ToString("0.0");
    public string MemoryText => Memory >= 1024L * 1024 * 1024
        ? $"{Memory / 1024.0 / 1024 / 1024:0.00} GB" : $"{Memory / 1024.0 / 1024:0.0} MB";
    public string CountText => Pids.Count > 1 ? $"×{Pids.Count}" : "";
    public string StartupText => Startup.Count == 0 ? Loc.T("BgNoAutostart") : string.Join(", ", Startup.Select(s => s.KindText).Distinct());
    public string OwnerText => Owner?.Name ?? Loc.T("BgNoOwner");
    public string Title => string.IsNullOrWhiteSpace(Description) ? Name : Description;
    public bool IsSuspicious => Category == BgCategory.Suspicious;
}

/// <summary>
/// Looks at every running program and lists the ones that run in the background without being
/// needed by Windows or the hardware: tray programs, updaters, helpers — and anything suspicious.
/// </summary>
public static class BackgroundAnalyzer
{
    // Names of core Windows processes — the same name outside the Windows folder is a disguise
    private static readonly HashSet<string> CoreNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "svchost", "csrss", "lsass", "smss", "wininit", "winlogon", "services", "explorer", "dwm", "spoolsv",
        "taskhostw", "conhost", "rundll32", "dllhost", "sihost", "ctfmon", "RuntimeBroker", "lsm", "taskmgr",
        "regsvr32", "msiexec", "wuauclt", "SearchIndexer", "audiodg", "fontdrvhost", "WmiPrvSE", "system"
    };

    private static readonly string[] HardwareVendors =
    {
        "NVIDIA", "Advanced Micro Devices", "AMD", "Intel", "Realtek", "Qualcomm", "MediaTek", "Broadcom",
        "Synaptics", "ELAN", "Dolby", "Waves Audio", "Conexant", "Cirrus Logic", "Alps", "Goodix", "Validity Sensors"
    };

    private static readonly string[] SecurityVendors =
    {
        "Kaspersky", "ESET", "Avast", "AVG", "Bitdefender", "NortonLifeLock", "Gen Digital", "Symantec", "McAfee",
        "Malwarebytes", "Sophos", "Avira", "Trend Micro", "Panda Security", "F-Secure", "Webroot", "G DATA", "Emsisoft"
    };

    private static readonly Regex UpdaterName = new(
        @"(update|updater|upd\b|crashpad|crashhandler|crash_handler|crashreport|telemetry|helper|notifier|notification|agent|tray|launcher|bootstrap|service|svc\b|daemon|monitor|watchdog)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsListed(BgCategory c) => c is BgCategory.Suspicious or BgCategory.Updater or BgCategory.Background;

    /// <summary>Pure classification (unit-tested).</summary>
    public static (BgCategory category, string reasonKey) Classify(BgFacts f)
    {
        if (string.IsNullOrWhiteSpace(f.Path)) return (BgCategory.System, "");

        string full;
        try { full = SafetyGuard.Norm(f.Path); } catch { return (BgCategory.System, ""); }

        var who = $"{f.Company} | {f.Signer}";
        bool microsoft = who.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
        bool inWindows = f.WindowsDir != "" && SafetyGuard.IsSameOrInside(full, SafetyGuard.Norm(f.WindowsDir));
        bool inUserFolder = f.UserFolders.Any(u => u != "" && SafetyGuard.IsSameOrInside(full, SafetyGuard.Norm(u)));
        bool hardware = HardwareVendors.Any(v => Regex.IsMatch(who, $@"\b{Regex.Escape(v)}\b", RegexOptions.IgnoreCase));
        bool security = SecurityVendors.Any(v => who.Contains(v, StringComparison.OrdinalIgnoreCase));

        // 1) A core Windows name running from somewhere else
        if (CoreNames.Contains(f.Name) && !inWindows) return (BgCategory.Suspicious, "BgR_FakeSystem");

        // 2) Hardware and security software belong to the computer
        if (hardware) return (BgCategory.Hardware, "");
        if (security) return (BgCategory.Security, "");

        // 3) The Windows folder: Microsoft = Windows itself.
        //    Other companies do install there legitimately (Razer Surround, GIGABYTE, printer and audio tools),
        //    so only an exe WITHOUT a valid signature is suspicious there. A valid signature is checked by
        //    Windows (WinVerifyTrust) — a copied certificate name or a tampered file doesn't pass.
        bool signedInWindows = false;
        if (inWindows)
        {
            if (microsoft) return (BgCategory.System, "");
            if (!(f.SignatureValid && f.Signer != "")) return (BgCategory.Suspicious, "BgR_WindowsNotMs");
            signedInWindows = true;
        }

        // 4) Built-in Microsoft apps (Store apps, WebView2 used by other programs)
        var sep = Path.DirectorySeparatorChar;
        if (microsoft && (full.Contains($"{sep}WindowsApps{sep}", StringComparison.OrdinalIgnoreCase) ||
                          f.Name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase)))
            return (BgCategory.System, "");

        // 5) No publisher and no signature, running from a user folder
        if (f.Signer == "" && f.Company == "" && inUserFolder) return (BgCategory.Suspicious, "BgR_Unsigned");

        // 6) The user is using it
        if (f.HasWindow) return (BgCategory.Foreground, "");

        // 7) Background programs
        if (UpdaterName.IsMatch(f.Name)) return (BgCategory.Updater, signedInWindows ? "BgR_WindowsSigned" : "BgR_Updater");
        return (BgCategory.Background, signedInWindows ? "BgR_WindowsSigned" : "BgR_NoWindow");
    }

    // ───────────────────────── System facts ─────────────────────────

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int pid);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);

    private const uint GW_OWNER = 4;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x80;

    /// <summary>PIDs that own a visible, titled, top-level window (like the taskbar shows).</summary>
    public static HashSet<int> PidsWithWindows()
    {
        var set = new HashSet<int>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && GetWindowTextLength(h) > 0 && GetWindow(h, GW_OWNER) == IntPtr.Zero &&
                (GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) == 0)
            {
                GetWindowThreadProcessId(h, out int pid);
                set.Add(pid);
            }
            return true;
        }, IntPtr.Zero);
        return set;
    }

    /// <summary>The Authenticode signer (CN) embedded in the file, or "".</summary>
    public static string GetSigner(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            var cn = cert.GetNameInfo(X509NameType.SimpleName, false);
            return string.IsNullOrWhiteSpace(cn) ? cert.Subject : cn;
        }
        catch { return ""; }
    }

    // ───────────────────────── Signature check (WinVerifyTrust) ─────────────────────────

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [In] ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    private static Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private const uint WTD_UI_NONE = 2, WTD_REVOKE_NONE = 0, WTD_CHOICE_FILE = 1,
                       WTD_STATEACTION_VERIFY = 1, WTD_STATEACTION_CLOSE = 2,
                       WTD_REVOCATION_CHECK_NONE = 0x10, WTD_CACHE_ONLY_URL_RETRIEVAL = 0x1000;

    /// <summary>
    /// True when the file's embedded Authenticode signature is intact and chains to a trusted root.
    /// Offline (no revocation download), so it never waits for the network.
    /// </summary>
    public static bool IsSignatureValid(string path)
    {
        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = path
        };
        IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        bool marshaled = false;
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            marshaled = true;
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = WTD_REVOKE_NONE,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = pFile,
                dwStateAction = WTD_STATEACTION_VERIFY,
                dwProvFlags = WTD_REVOCATION_CHECK_NONE | WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            int result = WinVerifyTrust(IntPtr.Zero, ref GenericVerifyV2, ref data);
            data.dwStateAction = WTD_STATEACTION_CLOSE;
            WinVerifyTrust(IntPtr.Zero, ref GenericVerifyV2, ref data);
            return result == 0;
        }
        catch { return false; }
        finally
        {
            if (marshaled) Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);   // frees the path string
            Marshal.FreeHGlobal(pFile);
        }
    }

    public static List<string> UserFolders()
    {
        string Get(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var profile = Get(Environment.SpecialFolder.UserProfile);
        return new List<string>
        {
            Get(Environment.SpecialFolder.ApplicationData),
            Get(Environment.SpecialFolder.LocalApplicationData),
            Get(Environment.SpecialFolder.CommonApplicationData),
            Path.GetTempPath(),
            profile == "" ? "" : Path.Combine(profile, "Downloads"),
            profile == "" ? "" : Path.Combine(Path.GetDirectoryName(profile) ?? profile, "Public"),
            Get(Environment.SpecialFolder.DesktopDirectory),
        }.Where(p => !string.IsNullOrEmpty(p)).ToList();
    }

    // ───────────────────────── Analysis ─────────────────────────

    /// <summary>Samples CPU over ~1.5 s, then classifies every program (grouped by exe path).</summary>
    public static List<BackgroundFinding> Analyze(List<(string dir, InstalledProgram program)> owners, IProgress<string>? progress = null)
    {
        progress?.Report(Loc.T("BgMeasuring"));
        var self = Environment.ProcessPath ?? "";
        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var userFolders = UserFolders();
        var withWindows = PidsWithWindows();

        // 1st sample
        var first = new Dictionary<int, (TimeSpan cpu, string path, string name, long mem)>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                if (p.Id <= 4 || p.Id == Environment.ProcessId) continue;
                string path;
                try { path = ProcessHelper.GetPath(p) ?? ""; } catch { path = ""; }
                if (path == "") continue;
                TimeSpan cpu = TimeSpan.Zero;
                try { cpu = p.TotalProcessorTime; } catch { }
                long mem = 0;
                try { mem = p.WorkingSet64; } catch { }
                string name;
                try { name = p.ProcessName; } catch { name = Path.GetFileNameWithoutExtension(path); }
                first[p.Id] = (cpu, path, name, mem);
            }

        var start = DateTime.UtcNow;
        Thread.Sleep(1500);

        // 2nd sample → CPU % per process
        var cpuPct = new Dictionary<int, double>();
        int cores = Environment.ProcessorCount;
        foreach (var (pid, info) in first)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                var elapsed = (DateTime.UtcNow - start).TotalMilliseconds;
                cpuPct[pid] = Math.Clamp((p.TotalProcessorTime - info.cpu).TotalMilliseconds / elapsed / cores * 100, 0, 100);
            }
            catch { cpuPct[pid] = 0; }
        }

        progress?.Report(Loc.T("BgStartup"));
        var startup = StartupService.BuildMap();

        progress?.Report(Loc.T("BgClassifying"));
        var findings = new List<BackgroundFinding>();
        foreach (var group in first.GroupBy(kv => kv.Value.path, StringComparer.OrdinalIgnoreCase))
        {
            var path = group.Key;
            if (!string.IsNullOrEmpty(self) && path.Equals(self, StringComparison.OrdinalIgnoreCase)) continue;

            string company = "", desc = "";
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(path);
                company = vi.CompanyName?.Trim() ?? "";
                desc = vi.FileDescription?.Trim() ?? "";
            }
            catch { }

            var name = group.First().Value.name;
            bool hasWindow = group.Any(kv => withWindows.Contains(kv.Key));
            var signer = GetSigner(path);
            bool valid = signer != "" && IsSignatureValid(path);

            var (cat, reason) = Classify(new BgFacts(name, path, company, signer, hasWindow, windowsDir, userFolders, valid));
            if (!IsListed(cat)) continue;

            var full = SafetyGuard.Norm(path);
            startup.TryGetValue(full, out var refs);
            var owner = owners.FirstOrDefault(o => SafetyGuard.IsSameOrInside(full, o.dir)).program;

            findings.Add(new BackgroundFinding
            {
                Path = path,
                Name = name,
                Description = desc,
                Company = company,
                Signer = signer,
                SignatureValid = valid,
                Category = cat,
                ReasonKey = refs is { Count: > 0 } && cat == BgCategory.Background ? "BgR_Autostart" : reason,
                Pids = group.Select(kv => kv.Key).ToList(),
                Cpu = group.Sum(kv => cpuPct.GetValueOrDefault(kv.Key)),
                Memory = group.Sum(kv => kv.Value.mem),
                Owner = owner,
                Startup = refs ?? new List<StartupRef>(),
                Icon = IconHelper.GetFileIcon(path)
            });
        }

        return findings
            .OrderBy(f => f.Category)
            .ThenByDescending(f => f.Memory)
            .ToList();
    }
}

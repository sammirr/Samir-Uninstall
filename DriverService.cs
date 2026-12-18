using System.ComponentModel;
using System.IO;
using System.Text.Json;

namespace UpRoot.Services;

public enum DriverStatus { Current, InUse, Old, Unused, Skipped }

/// <summary>A third-party driver package in the Windows driver store (oemNN.inf).</summary>
public class DriverPackage : INotifyPropertyChanged
{
    private bool _isChecked;

    public string PublishedName { get; set; } = "";   // oem12.inf
    public string OriginalName { get; set; } = "";    // nv_dispi.inf
    public string StorePath { get; set; } = "";       // ...\FileRepository\nv_dispi.inf_amd64_xxx
    public string Provider { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string VersionText { get; set; } = "";
    public string DateText { get; set; } = "";
    public long Size { get; set; }
    public DriverStatus Status { get; set; }

    /// <summary>Old versions are offered (and pre-selected); unused drivers can be chosen by hand.</summary>
    public bool CanDelete => Status is DriverStatus.Old or DriverStatus.Unused;
    public bool IsChecked
    {
        get => _isChecked;
        set { if (_isChecked == value || (value && !CanDelete)) return; _isChecked = value; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); }
    }

    public string SizeText => Size <= 0 ? "" : Size >= 1024L * 1024 * 1024
        ? $"{Size / 1024.0 / 1024 / 1024:0.00} GB" : $"{Size / 1024.0 / 1024:0.0} MB";

    public string StatusText => Status switch
    {
        DriverStatus.Old => Loc.T("DrOld"),
        DriverStatus.Unused => Loc.T("DrUnused"),
        DriverStatus.InUse => Loc.T("DrInUse"),
        DriverStatus.Skipped => Loc.T("DrSkipped"),
        _ => Loc.T("DrCurrent")
    };

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// Finds old versions of third-party drivers that Windows keeps in the driver store.
/// Statuses:
///   Old     — a NEWER package of the same driver (same .inf name, provider and class) exists and no device uses it.
///             Offered and pre-selected.
///   Unused  — the only/newest version, but no connected device uses it right now (e.g. the driver of a phone or
///             gadget that is unplugged). Can be removed by hand, never pre-selected; the device needs its driver
///             again the next time it is connected. Core device classes are never offered this way.
///   InUse / Current / Skipped — never removed.
/// Removal uses "pnputil /delete-driver" WITHOUT /force, so Windows itself refuses packages that are in use.
/// </summary>
public static class DriverService
{
    // Classes left alone: printers are used by the spooler (not listed as devices)
    private static readonly HashSet<string> SkippedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Printer", "PrintQueue"
    };

    // Classes whose drivers are never offered as "Unused": the PC itself, storage, input, display, network, sound,
    // and INF types that are not bound to a device directly (extension / software component INFs)
    private static readonly HashSet<string> CoreClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Display", "Monitor", "HDC", "SCSIAdapter", "DiskDrive", "Volume", "VolumeSnapshot", "CDROM",
        "Processor", "Firmware", "Computer", "SecurityDevices", "SoftwareDevice", "SoftwareComponent", "Extension",
        "Keyboard", "Mouse", "HIDClass", "USB", "USBDevice", "Net", "NetService", "NetTrans", "NetClient",
        "Bluetooth", "MEDIA", "AudioEndpoint", "AudioProcessingObject", "Biometric", "Camera", "Image", "Battery",
        "SmartCardReader", "Sensor", "Infrared", "MTD", "FloppyDisk", "SDHost", "Ports", "Modem", "MultiPortSerial"
    };

    public static List<DriverPackage> Scan()
    {
        const string script =
            "$used=@(Get-CimInstance Win32_PnPSignedDriver -ErrorAction SilentlyContinue | Where-Object { $_.InfName } | ForEach-Object { $_.InfName.ToLower() });" +
            "$d=@(Get-WindowsDriver -Online -ErrorAction Stop | ForEach-Object { [pscustomobject]@{ " +
            "Inf=[string]$_.Driver; Original=[string]$_.OriginalFileName; Provider=[string]$_.ProviderName; " +
            "Class=[string]$_.ClassName; Version=[string]$_.Version; Date=$(if ($_.Date) { $_.Date.ToString('yyyy-MM-dd') } else { '' }) } });" +
            "ConvertTo-Json -InputObject ([pscustomobject]@{ used=$used; drivers=$d }) -Depth 4 -Compress";

        var (code, output, error) = PowerShellRunner.Run(script, 300_000);
        if (code != 0 || output == "")
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? Loc.T("DrScanFailed") : FirstLine(error));

        using var doc = JsonDocument.Parse(output);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (doc.RootElement.TryGetProperty("used", out var u) && u.ValueKind == JsonValueKind.Array)
            foreach (var e in u.EnumerateArray())
                if (e.ValueKind == JsonValueKind.String) used.Add(e.GetString() ?? "");

        var list = new List<DriverPackage>();
        if (doc.RootElement.TryGetProperty("drivers", out var d) && d.ValueKind == JsonValueKind.Array)
            foreach (var e in d.EnumerateArray())
            {
                var pkg = new DriverPackage
                {
                    PublishedName = Str(e, "Inf"),
                    StorePath = Str(e, "Original"),
                    Provider = Str(e, "Provider"),
                    ClassName = Str(e, "Class"),
                    VersionText = Str(e, "Version"),
                    DateText = Str(e, "Date")
                };
                if (!pkg.PublishedName.StartsWith("oem", StringComparison.OrdinalIgnoreCase)) continue; // inbox drivers
                pkg.OriginalName = Path.GetFileName(pkg.StorePath);
                pkg.StorePath = Path.GetDirectoryName(pkg.StorePath) ?? "";
                pkg.Size = FolderSize(pkg.StorePath);
                list.Add(pkg);
            }

        Classify(list, used);
        return list.OrderByDescending(p => p.Status == DriverStatus.Old)
                   .ThenByDescending(p => p.Status == DriverStatus.Unused)
                   .ThenBy(p => p.ClassName).ThenBy(p => p.OriginalName).ThenByDescending(p => ParseVersion(p.VersionText))
                   .ToList();
    }

    /// <summary>Marks the newest package of each driver as Current, the rest Old (unless in use).</summary>
    public static void Classify(List<DriverPackage> list, HashSet<string> used)
    {
        foreach (var g in list.GroupBy(p => $"{p.OriginalName}|{p.Provider}|{p.ClassName}".ToLowerInvariant()))
        {
            var ordered = g.OrderByDescending(p => ParseVersion(p.VersionText))
                           .ThenByDescending(p => p.DateText, StringComparer.Ordinal)
                           .ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                var p = ordered[i];
                if (SkippedClasses.Contains(p.ClassName) || p.OriginalName == "") p.Status = DriverStatus.Skipped;
                else if (used.Contains(p.PublishedName)) p.Status = DriverStatus.InUse;
                else if (i == 0) p.Status = CoreClasses.Contains(p.ClassName) ? DriverStatus.Current : DriverStatus.Unused;
                else p.Status = DriverStatus.Old;

                p.IsChecked = p.Status == DriverStatus.Old;
            }
        }
    }

    public static Version ParseVersion(string text) =>
        Version.TryParse(text, out var v) ? v : new Version(0, 0);

    /// <summary>Deletes a package with pnputil (no /force). Returns an error message or null.</summary>
    public static string? Delete(DriverPackage p)
    {
        if (!p.CanDelete) return Loc.T("DrInUse");
        // Only "oemNN.inf" names are ever passed to pnputil
        if (!System.Text.RegularExpressions.Regex.IsMatch(p.PublishedName, @"^oem\d+\.inf$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return "Invalid driver name";

        var (code, output) = PowerShellRunner.RunProgram("pnputil.exe", $"/delete-driver {p.PublishedName}", 120_000);
        Logger.Info($"pnputil /delete-driver {p.PublishedName} ({p.OriginalName} {p.VersionText}) → {code}");
        return code == 0 ? null : FirstLine(output);
    }

    public static long FolderSize(string dir)
    {
        try
        {
            if (dir == "" || !Directory.Exists(dir)) return 0;
            return new DirectoryInfo(dir)
                .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
                .Sum(f => { try { return f.Length; } catch { return 0L; } });
        }
        catch { return 0; }
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string FirstLine(string s) =>
        s.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? s;
}

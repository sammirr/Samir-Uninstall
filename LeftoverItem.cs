using System.ComponentModel;
using UpRoot.Services;

namespace UpRoot.Models;

public enum LeftoverKind
{
    Folder,
    File,
    RegistryKey,
    RegistryValue,   // Path = key, ValueName = value ("" = default value)
    Shortcut,
    StartupEntry,    // Path = Run key, ValueName = value
    Service,         // Path = service name
    ScheduledTask,   // Path = task path
    FirewallRule     // Path = rule id, ValueName = display text
}

/// <summary>What happened to a leftover when it was deleted.</summary>
public enum LeftoverState { Pending, Removed, AfterRestart, Failed }

public enum Confidence
{
    Low = 1,      // only the name is similar
    Medium = 2,   // name + publisher match / indirect evidence
    High = 3      // install folder, MSI data, trace or exact match
}

/// <summary>A leftover found for a program.</summary>
public class LeftoverItem : INotifyPropertyChanged
{
    private bool _isSelected;

    public LeftoverKind Kind { get; init; }
    public string Path { get; init; } = "";
    public string Reason { get; init; } = "";
    private Confidence _confidence;
    public Confidence Confidence
    {
        get => _confidence;
        set
        {
            _confidence = value;
            PropertyChanged?.Invoke(this, new(nameof(Confidence)));
            PropertyChanged?.Invoke(this, new(nameof(ConfidenceText)));
        }
    }

    /// <summary>Registry value name (StartupEntry, RegistryValue) or firewall rule display name.</summary>
    public string? ValueName { get; init; }

    /// <summary>The program this leftover belongs to (shown in batch uninstall).</summary>
    public string ProgramName { get; set; } = "";

    /// <summary>Unique key used to merge scans.</summary>
    public string Key => $"{Kind}|{Path}|{ValueName}".ToLowerInvariant();

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); }
    }

    public string ValueText => Kind == LeftoverKind.RegistryValue && ValueName == "" ? "(Default)" : ValueName ?? "";

    public string KindText => Kind switch
    {
        LeftoverKind.Folder => Loc.T("KindFolder"),
        LeftoverKind.File => Loc.T("KindFile"),
        LeftoverKind.RegistryKey => Loc.T("KindRegistry"),
        LeftoverKind.RegistryValue => Loc.T("KindRegValue"),
        LeftoverKind.Shortcut => Loc.T("KindShortcut"),
        LeftoverKind.StartupEntry => Loc.T("KindStartup"),
        LeftoverKind.Service => Loc.T("KindService"),
        LeftoverKind.ScheduledTask => Loc.T("KindTask"),
        LeftoverKind.FirewallRule => Loc.T("KindFirewall"),
        _ => Kind.ToString()
    };

    public string ConfidenceText => Confidence switch
    {
        Confidence.High => Loc.T("ConfHigh"),
        Confidence.Medium => Loc.T("ConfMedium"),
        _ => Loc.T("ConfLow")
    };

    // ───────── Deletion result (shown live in the leftovers window) ─────────

    private LeftoverState _state;
    public LeftoverState State
    {
        get => _state;
        set
        {
            _state = value;
            PropertyChanged?.Invoke(this, new(nameof(State)));
            PropertyChanged?.Invoke(this, new(nameof(StateText)));
            PropertyChanged?.Invoke(this, new(nameof(IsPending)));
            PropertyChanged?.Invoke(this, new(nameof(LockerLinkVisibility)));
        }
    }

    /// <summary>Why it could not be deleted (State = Failed).</summary>
    public string Error { get; set; } = "";

    public bool IsPending => _state == LeftoverState.Pending;

    /// <summary>A file / folder that couldn't be deleted now: "Who is using it?" can free it.</summary>
    public bool CanFindLocker => _state is LeftoverState.Failed or LeftoverState.AfterRestart &&
                                 Kind is LeftoverKind.File or LeftoverKind.Folder or LeftoverKind.Shortcut &&
                                 !Error.Contains(Loc.T("E_ProtectedPath"), StringComparison.Ordinal);   // protected: never deleted anyway

    public System.Windows.Visibility LockerLinkVisibility =>
        CanFindLocker ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    public string StateText => _state switch
    {
        LeftoverState.Removed => "✓ " + Loc.T("StRemoved"),
        LeftoverState.AfterRestart => "⟳ " + Loc.T("StAfterRestart"),
        LeftoverState.Failed => "✗ " + Loc.T("StFailed"),
        _ => ""
    };

    // ───────── Size (files and folders, measured in the background) ─────────

    private long _size = -1;
    /// <summary>Bytes on disk; -1 = not measured (registry, services, ...).</summary>
    public long Size
    {
        get => _size;
        set { _size = value; PropertyChanged?.Invoke(this, new(nameof(Size))); PropertyChanged?.Invoke(this, new(nameof(SizeText))); }
    }

    public string SizeText => _size < 0 ? "" : FormatSize(_size);

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        string[] units = { "KB", "MB", "GB", "TB" };
        double v = bytes;
        int u = -1;
        do { v /= 1024; u++; } while (v >= 1024 && u < units.Length - 1);
        return (v >= 100 ? v.ToString("0") : v.ToString("0.#")) + " " + units[u];
    }

    /// <summary>Program name shown on the row (batch uninstall only; empty otherwise).</summary>
    public string ProgramLabel { get; set; } = "";

    /// <summary>Second line of a row: "program · why it was found".</summary>
    public string DetailText => string.IsNullOrEmpty(ProgramLabel) ? Reason : $"{ProgramLabel} · {Reason}";

    // ───────── Grouping and display ─────────

    /// <summary>0 files and folders · 1 shortcuts · 2 registry · 3 firewall · 4 startup, services and tasks.</summary>
    public int CategoryOrder => Kind switch
    {
        LeftoverKind.Folder or LeftoverKind.File => 0,
        LeftoverKind.Shortcut => 1,
        LeftoverKind.RegistryKey or LeftoverKind.RegistryValue => 2,
        LeftoverKind.FirewallRule => 3,
        _ => 4
    };

    public static readonly string[] CategoryKeys = { "CatFiles", "CatShortcuts", "CatRegistry", "CatFirewall", "CatStartup" };

    public string Category => Loc.T(CategoryKeys[CategoryOrder]);

    /// <summary>Segoe MDL2 icon of the kind.</summary>
    public string KindGlyph => Kind switch
    {
        LeftoverKind.Folder => "\uE8B7",
        LeftoverKind.File => "\uE8A5",
        LeftoverKind.Shortcut => "\uE71B",
        LeftoverKind.RegistryKey or LeftoverKind.RegistryValue => "\uE943",
        LeftoverKind.FirewallRule => "\uEA18",
        LeftoverKind.Service => "\uE912",
        LeftoverKind.ScheduledTask => "\uE823",
        _ => "\uE7E8"
    };

    /// <summary>Full location as one line (registry value → "key → value", firewall → its name).</summary>
    public string FullText => Kind switch
    {
        LeftoverKind.RegistryValue or LeftoverKind.StartupEntry => $"{Path} → {ValueText}",
        LeftoverKind.FirewallRule => string.IsNullOrEmpty(ValueName) ? Path : $"{ValueName}  ({Path})",
        LeftoverKind.Service => $"{Loc.T("KindService")}: {Path}",
        LeftoverKind.ScheduledTask => $"{Loc.T("KindTask")}: {Path}",
        _ => Path
    };

    /// <summary>Short location: the user's profile folder dropped, long registry paths shortened in the middle.</summary>
    public string ShortText => ShortenLocation(FullText);

    private static readonly string Profile = SafeProfile();

    private static string SafeProfile()
    {
        try { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\') + "\\"; }
        catch { return ""; }
    }

    public static string ShortenLocation(string text)
    {
        var s = text ?? "";
        if (Profile.Length > 3 && s.StartsWith(Profile, StringComparison.OrdinalIgnoreCase)) s = s[Profile.Length..];
        s = s.Replace("HKEY_CURRENT_USER", "HKCU").Replace("HKEY_LOCAL_MACHINE", "HKLM")
             .Replace("HKEY_CLASSES_ROOT", "HKCR").Replace("HKEY_USERS", "HKU");
        const int max = 80;
        if (s.Length <= max) return s;
        // Keep the start (drive / hive + first folder) and the end (the interesting part)
        var parts = s.Split('\\');
        if (parts.Length > 4)
        {
            var head = parts[0] + "\\" + parts[1];
            var tail = parts[^2] + "\\" + parts[^1];
            var shortened = head + "\\…\\" + tail;
            if (shortened.Length < s.Length) return shortened;
        }
        return s[..(max / 2)] + "…" + s[^(max / 2)..];
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

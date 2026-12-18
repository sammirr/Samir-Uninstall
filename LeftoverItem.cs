using System.ComponentModel;
using SamirUninstaller.Services;

namespace SamirUninstaller.Models;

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
    public Confidence Confidence { get; set; }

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

    public event PropertyChangedEventHandler? PropertyChanged;
}

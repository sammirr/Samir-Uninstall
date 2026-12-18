using System.ComponentModel;
using SamirUninstaller.Services;

namespace SamirUninstaller.Models;

public enum LeftoverKind
{
    Folder,
    File,
    RegistryKey,
    Shortcut,
    StartupEntry,
    Service,
    ScheduledTask
}

public enum Confidence
{
    Low = 1,      // only the name is similar
    Medium = 2,   // name + publisher match
    High = 3      // install folder / exact name match
}

/// <summary>A leftover found after a program was uninstalled.</summary>
public class LeftoverItem : INotifyPropertyChanged
{
    private bool _isSelected;

    public LeftoverKind Kind { get; init; }
    public string Path { get; init; } = "";
    public string Reason { get; init; } = "";
    public Confidence Confidence { get; init; }

    /// <summary>For startup entries: the registry value name.</summary>
    public string? ValueName { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set { _isSelected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); }
    }

    public string KindText => Kind switch
    {
        LeftoverKind.Folder => Loc.T("KindFolder"),
        LeftoverKind.File => Loc.T("KindFile"),
        LeftoverKind.RegistryKey => Loc.T("KindRegistry"),
        LeftoverKind.Shortcut => Loc.T("KindShortcut"),
        LeftoverKind.StartupEntry => Loc.T("KindStartup"),
        LeftoverKind.Service => Loc.T("KindService"),
        LeftoverKind.ScheduledTask => Loc.T("KindTask"),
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

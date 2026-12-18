using System.ComponentModel;
using System.Windows.Media;
using Microsoft.Win32;
using SamirUninstaller.Services;

namespace SamirUninstaller.Models;

/// <summary>A program read from the registry "Uninstall" keys.</summary>
public class InstalledProgram : INotifyPropertyChanged
{
    private bool _isChecked;

    /// <summary>Checkbox in the list (batch uninstall).</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set { if (_isChecked == value) return; _isChecked = value; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>True for programs created by "Forced uninstall" (no registry entry).</summary>
    public bool IsForced { get; set; }

    public string Name { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Version { get; set; } = "";
    public string InstallLocation { get; set; } = "";
    public string InstallDateRaw { get; set; } = "";
    public string UninstallString { get; set; } = "";
    public string QuietUninstallString { get; set; } = "";
    public string DisplayIconPath { get; set; } = "";
    public long EstimatedSizeKb { get; set; }
    public bool Is64Bit { get; set; }
    public bool IsMsi { get; set; }
    public string MsiProductCode { get; set; } = "";

    /// <summary>Full registry key path (e.g. HKLM\SOFTWARE\...\Uninstall\{GUID}).</summary>
    public string RegistryKeyPath { get; set; } = "";
    public RegistryHive Hive { get; set; }
    public RegistryView View { get; set; }
    public string SubKeyName { get; set; } = "";

    public ImageSource? Icon { get; set; }

    public string Architecture => Is64Bit ? "64-bit" : "32-bit";
    public string Scope => Loc.T(Hive == RegistryHive.CurrentUser ? "ScopeUser" : "ScopeAll");

    public string SizeText
    {
        get
        {
            if (EstimatedSizeKb <= 0) return "";
            double mb = EstimatedSizeKb / 1024.0;
            return mb >= 1024 ? $"{mb / 1024.0:0.00} GB" : $"{mb:0.00} MB";
        }
    }

    public DateTime? InstallDate
    {
        get
        {
            if (DateTime.TryParseExact(InstallDateRaw, "yyyyMMdd", null,
                    System.Globalization.DateTimeStyles.None, out var d))
                return d;
            return null;
        }
    }

    public string InstallDateText => InstallDate?.ToString("yyyy-MM-dd") ?? "";
}

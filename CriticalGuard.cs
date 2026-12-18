using SamirUninstaller.Models;

namespace SamirUninstaller.Services;

public enum CriticalLevel { None, Runtime, Driver, System, Self }

/// <summary>Warns before removing things other programs or Windows depend on.</summary>
public static class CriticalGuard
{
    private static readonly string[] Runtimes =
    {
        "Microsoft Visual C++", "Microsoft .NET", ".NET Runtime", ".NET Desktop Runtime", "Windows Desktop Runtime",
        "ASP.NET Core", "Microsoft ASP.NET", "DirectX", "Microsoft Edge WebView2", "Java(TM)", "Java 8", "Java SE",
        "OpenJDK", "Microsoft GameInput", "Vulkan Run Time", "Vulkan RunTime", "OpenAL", "PhysX", "XNA Framework",
        "Microsoft Windows Desktop Runtime", "Microsoft XNA", "Visual Studio 20", "Microsoft Update Health Tools",
        "Windows Software Development Kit", "Windows SDK", "Python Launcher", "Microsoft ODBC Driver",
        "Microsoft OLE DB Driver", "Microsoft Access database engine", "Bonjour", "Apple Mobile Device Support"
    };

    private static readonly string[] DriverWords =
        { "Driver", "Chipset", "Graphics", "HD Audio", "High Definition Audio", "Management Engine", "Rapid Storage", "Bluetooth", "Wireless", "Ethernet", "Touchpad", "Synaptics", "ELAN" };

    private static readonly string[] DriverVendors =
        { "NVIDIA", "AMD", "Advanced Micro Devices", "Intel", "Realtek", "Qualcomm", "MediaTek", "Broadcom", "Synaptics", "ELAN", "Samsung", "ClockworkMod", "Google" };

    private static readonly string[] SystemApps =
    {
        "Microsoft Edge", "Windows PC Health Check", "Microsoft Windows Application Compatibility",
        "Microsoft OneDrive", "Windows Subsystem", "Microsoft Defender", "Microsoft Store"
    };

    public static CriticalLevel Check(InstalledProgram p)
    {
        var n = p.Name;
        var pub = p.Publisher;

        if (n.Contains("Samir Uninstaller", StringComparison.OrdinalIgnoreCase)) return CriticalLevel.Self;

        if (n.StartsWith("Microsoft Edge WebView2", StringComparison.OrdinalIgnoreCase)) return CriticalLevel.Runtime;
        if (SystemApps.Any(s => n.StartsWith(s, StringComparison.OrdinalIgnoreCase))) return CriticalLevel.System;
        if (Runtimes.Any(s => n.Contains(s, StringComparison.OrdinalIgnoreCase))) return CriticalLevel.Runtime;

        bool driverWord = DriverWords.Any(w => n.Contains(w, StringComparison.OrdinalIgnoreCase));
        bool driverVendor = DriverVendors.Any(v => pub.Contains(v, StringComparison.OrdinalIgnoreCase) ||
                                                   n.StartsWith(v, StringComparison.OrdinalIgnoreCase));
        if (n.Contains("Driver", StringComparison.OrdinalIgnoreCase) || (driverWord && driverVendor))
            return CriticalLevel.Driver;

        return CriticalLevel.None;
    }

    public static string MessageKey(CriticalLevel level) => level switch
    {
        CriticalLevel.Runtime => "WarnRuntime",
        CriticalLevel.Driver => "WarnDriver",
        CriticalLevel.System => "WarnSystem",
        CriticalLevel.Self => "WarnSelf",
        _ => ""
    };

    // Store apps that Windows or other apps rely on
    private static readonly string[] CriticalStoreApps =
    {
        "Microsoft.WindowsStore", "Microsoft.DesktopAppInstaller", "Microsoft.StorePurchaseApp",
        "Microsoft.SecHealthUI", "Microsoft.Windows.", "Microsoft.UI.Xaml", "Microsoft.VCLibs",
        "Microsoft.NET.", "Microsoft.WindowsAppRuntime", "Microsoft.WinAppRuntime", "Microsoft.HEIFImageExtension",
        "Microsoft.HEVCVideoExtension", "Microsoft.VP9VideoExtensions", "Microsoft.WebMediaExtensions",
        "Microsoft.WebpImageExtension", "Microsoft.RawImageExtension", "Microsoft.AV1VideoExtension",
        "Microsoft.AAD.BrokerPlugin", "Microsoft.AccountsControl", "Microsoft.LockApp", "Microsoft.Win32WebViewHost",
        "MicrosoftWindows.", "windows.immersivecontrolpanel", "Microsoft.Services.Store.Engagement",
        "Microsoft.WindowsTerminal", "Microsoft.Paint", "Microsoft.WindowsNotepad", "Microsoft.Windows.Photos"
    };

    public static bool IsCriticalStoreApp(string packageName) =>
        CriticalStoreApps.Any(c => packageName.StartsWith(c, StringComparison.OrdinalIgnoreCase));
}

using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace SamirUninstaller.Services;

/// <summary>A Microsoft Store (AppX / MSIX) app.</summary>
public class StoreApp : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isChecked;

    public string Name { get; set; } = "";            // e.g. king.com.CandyCrushSaga
    public string FullName { get; set; } = "";        // PackageFullName
    public string FamilyName { get; set; } = "";      // PackageFamilyName
    public string Publisher { get; set; } = "";
    public string Version { get; set; } = "";
    public string InstallLocation { get; set; } = "";
    public bool NonRemovable { get; set; }
    public string DisplayName { get; set; } = "";
    public string PublisherDisplayName { get; set; } = "";
    public ImageSource? Icon { get; set; }
    public bool IsCritical => CriticalGuard.IsCriticalStoreApp(Name);

    public bool IsChecked
    {
        get => _isChecked;
        set { if (_isChecked == value) return; _isChecked = value; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Lists and removes Store apps through PowerShell's Appx module.</summary>
public static class AppxService
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int size, IntPtr reserved);

    public static List<StoreApp> GetApps()
    {
        const string script =
            "[Console]::OutputEncoding=[Text.Encoding]::UTF8;" +
            "$p=@(Get-AppxPackage | Where-Object { -not $_.IsFramework -and $_.SignatureKind -ne 'System' -and -not $_.IsResourcePackage } | " +
            "Select-Object Name,PackageFullName,PackageFamilyName,Publisher,@{n='Version';e={$_.Version.ToString()}},InstallLocation,NonRemovable);" +
            "ConvertTo-Json -InputObject $p -Depth 3 -Compress";

        var (code, output, error) = RunPowerShell(script, 120_000);
        if (code != 0 || string.IsNullOrWhiteSpace(output))
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? Loc.T("E_Appx") : error.Trim());

        var list = new List<StoreApp>();
        using var doc = JsonDocument.Parse(output.Trim().TrimStart('\uFEFF'));
        var arr = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray().ToList()
            : new List<JsonElement> { doc.RootElement };

        foreach (var e in arr)
        {
            var app = new StoreApp
            {
                Name = Str(e, "Name"),
                FullName = Str(e, "PackageFullName"),
                FamilyName = Str(e, "PackageFamilyName"),
                Publisher = Str(e, "Publisher"),
                Version = Str(e, "Version"),
                InstallLocation = Str(e, "InstallLocation"),
                NonRemovable = e.TryGetProperty("NonRemovable", out var nr) && nr.ValueKind == JsonValueKind.True
            };
            if (app.FullName == "") continue;
            ReadManifest(app);
            list.Add(app);
        }

        return list.GroupBy(a => a.FullName).Select(g => g.First())
                   .OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Display name, publisher and logo from AppxManifest.xml.</summary>
    private static void ReadManifest(StoreApp app)
    {
        app.DisplayName = Prettify(app.Name);
        try
        {
            var manifest = Path.Combine(app.InstallLocation, "AppxManifest.xml");
            if (!File.Exists(manifest)) return;

            var x = XDocument.Load(manifest);
            var props = x.Descendants().FirstOrDefault(d => d.Name.LocalName == "Properties");
            var display = props?.Elements().FirstOrDefault(d => d.Name.LocalName == "DisplayName")?.Value;
            var pubDisplay = props?.Elements().FirstOrDefault(d => d.Name.LocalName == "PublisherDisplayName")?.Value;
            var logo = props?.Elements().FirstOrDefault(d => d.Name.LocalName == "Logo")?.Value;

            var name = Resolve(app, display);
            if (!string.IsNullOrWhiteSpace(name)) app.DisplayName = name;
            app.PublisherDisplayName = Resolve(app, pubDisplay) ?? "";

            if (!string.IsNullOrWhiteSpace(logo)) app.Icon = LoadLogo(app.InstallLocation, logo);
        }
        catch { }
    }

    /// <summary>Resolves "ms-resource:..." strings through Windows.</summary>
    private static string? Resolve(StoreApp app, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return value.Trim();

        var key = value["ms-resource:".Length..];
        var candidates = new List<string>();
        if (key.StartsWith("//")) candidates.Add(value);
        else
        {
            if (key.StartsWith("/")) candidates.Add($"ms-resource://{app.Name}{key}");
            else
            {
                candidates.Add($"ms-resource://{app.Name}/Resources/{key}");
                candidates.Add($"ms-resource://{app.Name}/{key}");
            }
        }

        foreach (var c in candidates)
        {
            var sb = new StringBuilder(512);
            var source = "@{" + app.FullName + "?" + c + "}";
            if (SHLoadIndirectString(source, sb, sb.Capacity, IntPtr.Zero) == 0 &&
                sb.Length > 0 && !sb.ToString().StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase))
                return sb.ToString();
        }
        return null;
    }

    /// <summary>"king.com.CandyCrushSaga" → "Candy Crush Saga"</summary>
    public static string Prettify(string packageName)
    {
        var last = packageName.Split('.').Last();
        var spaced = Regex.Replace(last, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
        return spaced.Trim().Length > 0 ? spaced.Trim() : packageName;
    }

    private static ImageSource? LoadLogo(string root, string relative)
    {
        try
        {
            var path = Path.Combine(root, relative);
            var dir = Path.GetDirectoryName(path) ?? root;
            var baseName = Path.GetFileNameWithoutExtension(path);
            var ext = Path.GetExtension(path);

            string? file = File.Exists(path) ? path : null;
            if (file == null && Directory.Exists(dir))
            {
                var variants = Directory.EnumerateFiles(dir, baseName + ".*" + ext).ToList();
                file = variants.FirstOrDefault(f => f.Contains("scale-100", StringComparison.OrdinalIgnoreCase))
                       ?? variants.FirstOrDefault(f => f.Contains("scale-200", StringComparison.OrdinalIgnoreCase))
                       ?? variants.FirstOrDefault();
            }
            if (file == null) return null;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(file);
            bmp.DecodePixelWidth = 32;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>Removes the app (for this user, or for all users + new users).</summary>
    public static (bool ok, string error) Remove(StoreApp app, bool allUsers)
    {
        var full = app.FullName.Replace("'", "''");
        var name = app.Name.Replace("'", "''");
        string script = allUsers
            ? $"$ErrorActionPreference='Stop';" +
              $"try {{ Remove-AppxPackage -Package '{full}' -AllUsers }} catch {{ Remove-AppxPackage -Package '{full}' }};" +
              $"Get-AppxProvisionedPackage -Online | Where-Object {{ $_.DisplayName -eq '{name}' }} | " +
              $"ForEach-Object {{ Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName -ErrorAction SilentlyContinue | Out-Null }}"
            : $"$ErrorActionPreference='Stop'; Remove-AppxPackage -Package '{full}'";

        var (code, _, error) = RunPowerShell(script, 300_000);
        Logger.Info($"Store app removed: {app.FullName} (all users: {allUsers}) → exit {code}");
        return (code == 0, error.Trim());
    }

    /// <summary>The app's data folder (%LocalAppData%\Packages\&lt;family&gt;), if it is still there.</summary>
    public static string? LeftoverDataFolder(StoreApp app)
    {
        if (string.IsNullOrEmpty(app.FamilyName)) return null;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", app.FamilyName);
        return Directory.Exists(dir) ? dir : null;
    }

    private static (int code, string output, string error) RunPowerShell(string script, int timeoutMs)
    {
        script = "$ProgressPreference='SilentlyContinue';" + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(true); } catch { }
            return (-1, "", "Timeout");
        }
        return (p.ExitCode, outTask.Result, errTask.Result);
    }
}

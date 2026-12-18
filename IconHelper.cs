using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SamirUninstaller.Models;

namespace SamirUninstaller.Services;

/// <summary>
/// Finds an icon for a program, trying in order:
/// DisplayIcon (exe/dll with index, or .ico) → MSI ProductIcon → exe in install folder
/// → the uninstaller exe → a generic application icon.
/// </summary>
public static class IconHelper
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static ImageSource? _generic;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ImageSource?> FileIconCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Icon of an exe (cached by path). Falls back to the generic application icon.</summary>
    public static ImageSource? GetFileIcon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Generic();
        return FileIconCache.GetOrAdd(path, p => FromFile(p) ?? Generic());
    }

    public static ImageSource? GetIcon(InstalledProgram p)
    {
        return FromIconSpec(p.DisplayIconPath)
               ?? FromMsiProduct(p)
               ?? FromInstallFolder(p.InstallLocation)
               ?? FromUninstaller(p.UninstallString)
               ?? Generic();
    }

    // "C:\app\app.exe,0" / "\"C:\app\app.exe\",-101" / "C:\app\app.ico"
    private static ImageSource? FromIconSpec(string spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        spec = Environment.ExpandEnvironmentVariables(spec.Trim());

        int index = 0;
        string path = spec;
        int comma = spec.LastIndexOf(',');
        if (comma > 2 && int.TryParse(spec[(comma + 1)..].Trim(), out var idx))
        {
            index = idx;
            path = spec[..comma];
        }
        path = path.Trim().Trim('"').Trim();
        return FromFile(path, index);
    }

    private static ImageSource? FromFile(string path, int index = 0)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            var ext = Path.GetExtension(path).ToLowerInvariant();

            if (ext == ".ico")
            {
                using var fs = File.OpenRead(path);
                var decoder = new IconBitmapDecoder(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                var frame = decoder.Frames
                    .OrderBy(f => Math.Abs(f.PixelWidth - 32))
                    .ThenByDescending(f => f.Format.BitsPerPixel)
                    .First();
                frame.Freeze();
                return frame;
            }

            if (ext is ".exe" or ".dll" or ".ocx" or ".cpl")
            {
                var large = new IntPtr[1];
                if (ExtractIconEx(path, index, large, null, 1) > 0 && large[0] != IntPtr.Zero)
                    return FromHIcon(large[0], destroy: true);

                // Index not found — try the first icon of the file
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
                return icon == null ? null : FromHIcon(icon.Handle, destroy: false);
            }
        }
        catch { }
        return null;
    }

    private static ImageSource? FromHIcon(IntPtr hIcon, bool destroy)
    {
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(32, 32));
            src.Freeze();
            return src;
        }
        finally
        {
            if (destroy) DestroyIcon(hIcon);
        }
    }

    /// <summary>MSI packages keep their icon in HKCR\Installer\Products\{packed GUID}\ProductIcon.</summary>
    private static ImageSource? FromMsiProduct(InstalledProgram p)
    {
        var code = p.SubKeyName;
        if (!(code.StartsWith('{') && code.EndsWith('}') && code.Length == 38)) return null;
        try
        {
            var packed = PackGuid(code);
            using var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var k = b.OpenSubKey(@"SOFTWARE\Classes\Installer\Products\" + packed);
            var iconPath = k?.GetValue("ProductIcon") as string;
            return iconPath == null ? null : FromIconSpec(iconPath);
        }
        catch { return null; }
    }

    // {12345678-ABCD-EF01-2345-6789ABCDEF01} → 87654321DCBA10FE32547698BADCFE10
    private static string PackGuid(string guid)
    {
        var g = guid.Trim('{', '}').Replace("-", "");
        static string Rev(string s) => new(s.Reverse().ToArray());
        var sb = new System.Text.StringBuilder();
        sb.Append(Rev(g[..8])).Append(Rev(g[8..12])).Append(Rev(g[12..16]));
        for (int i = 16; i < 32; i += 2) sb.Append(g[i + 1]).Append(g[i]);
        return sb.ToString();
    }

    private static ImageSource? FromInstallFolder(string folder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return null;
            var exe = Directory.EnumerateFiles(folder, "*.exe")
                .FirstOrDefault(f => !Path.GetFileName(f).StartsWith("unins", StringComparison.OrdinalIgnoreCase));
            return exe == null ? null : FromFile(exe);
        }
        catch { return null; }
    }

    private static ImageSource? FromUninstaller(string uninstallString)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(uninstallString)) return null;
            var (file, _) = UninstallRunner.SplitCommandLine(uninstallString);
            if (file.EndsWith("msiexec.exe", StringComparison.OrdinalIgnoreCase) ||
                file.Equals("msiexec", StringComparison.OrdinalIgnoreCase)) return null;
            return FromFile(file);
        }
        catch { return null; }
    }

    private static ImageSource? Generic()
    {
        if (_generic != null) return _generic;
        try
        {
            var shell32 = Path.Combine(Environment.SystemDirectory, "shell32.dll");
            _generic = FromFile(shell32, 2); // standard "application" icon
        }
        catch { }
        return _generic;
    }
}

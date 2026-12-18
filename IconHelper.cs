using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SamirUninstaller.Models;

namespace SamirUninstaller.Services;

public static class IconHelper
{
    public static ImageSource? GetIcon(InstalledProgram p)
    {
        try
        {
            var path = p.DisplayIconPath;

            // Strip the "C:\app\app.exe,0" icon index
            if (!string.IsNullOrWhiteSpace(path))
            {
                path = path.Trim().Trim('"');
                int comma = path.LastIndexOf(',');
                if (comma > 2) path = path[..comma];
                path = path.Trim().Trim('"');
            }

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                // Fall back to the first exe in the install folder
                if (!string.IsNullOrWhiteSpace(p.InstallLocation) && Directory.Exists(p.InstallLocation))
                    path = Directory.EnumerateFiles(p.InstallLocation, "*.exe").FirstOrDefault() ?? "";
            }

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            if (path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) return null;

            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon == null) return null;

            var src = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                BitmapSizeOptions.FromWidthAndHeight(32, 32));
            src.Freeze(); // allow use from another thread
            return src;
        }
        catch
        {
            return null;
        }
    }
}

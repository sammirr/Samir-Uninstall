using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace UpRoot.Services;

/// <summary>
/// Applies a colour theme to the running app:
///  • every theme colour is an application resource that the XAML reads with DynamicResource,
///    so replacing the brushes recolours every open window at once;
///  • the change cross-fades (a snapshot of the old look fades out over the new one) unless animations are off;
///  • the logo (sidebar, About, window icons) is re-coloured to the theme;
///  • "use the Windows accent colour" follows Windows when the user changes it there.
/// </summary>
public static class ThemeService
{
    public static ThemeDef Current { get; private set; } = ThemeMath.Themes[0];
    public static Rgb CurrentBrand { get; private set; } = ThemeMath.Themes[0].Brand;
    public static bool AnimationsEnabled { get; private set; } = true;

    /// <summary>Raised after a theme was applied (on the UI thread).</summary>
    public static event Action? Changed;

    private static bool _systemHooked;
    private static ImageSource? _logo;

    public static Color ToColor(Rgb c) => Color.FromRgb(c.R, c.G, c.B);

    // ───────────────────────── Applying ─────────────────────────

    /// <summary>Reads the settings and applies them. Call once at start-up (before any window) and after a settings change.</summary>
    public static void ApplyFromSettings(bool animate = false)
    {
        var s = AppSettings.Load();
        AnimationsEnabled = s.Animations;
        Apply(ThemeMath.Find(s.Theme), s.UseWindowsAccent ? ReadWindowsAccent() : null, animate && s.Animations);

        if (s.UseWindowsAccent && !_systemHooked)
        {
            _systemHooked = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
        else if (!s.UseWindowsAccent && _systemHooked)
        {
            _systemHooked = false;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
    }

    public static void Apply(ThemeDef theme, Rgb? accent, bool animate)
    {
        var app = Application.Current;
        if (app == null) return;

        var colors = ThemeMath.Build(theme, accent);
        var snapshots = animate ? TakeSnapshots() : new();

        foreach (var (key, c) in colors)
        {
            var brush = new SolidColorBrush(ToColor(c));
            brush.Freeze();
            app.Resources[key] = brush;
        }
        // Colour resources (for effects and gradients that need a Color, not a Brush)
        app.Resources["BrandColor"] = ToColor(colors["BrandBrush"]);
        app.Resources["AccentColor"] = ToColor(colors["AccentBrush"]);

        // Sidebar item without its small animation when animations are off
        if (app.Resources.Contains("SideItemAnimated") && app.Resources.Contains("SideItemStatic"))
            app.Resources["SideItem"] = AnimationsEnabled ? app.Resources["SideItemAnimated"] : app.Resources["SideItemStatic"];

        Current = theme;
        CurrentBrand = colors["BrandBrush"];
        _logo = null;   // re-coloured on next use

        foreach (Window w in app.Windows) ApplyIcon(w);
        FadeOut(snapshots);
        Changed?.Invoke();
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)) return;
        var app = Application.Current;
        if (app == null) return;
        app.Dispatcher.BeginInvoke(() =>
        {
            var s = AppSettings.Load();
            if (!s.UseWindowsAccent) return;
            var accent = ReadWindowsAccent();
            if (accent.HasValue && ThemeMath.Readable(accent.Value, Current.Bg) == CurrentBrand) return;   // nothing changed
            Apply(ThemeMath.Find(s.Theme), accent, s.Animations);
        });
    }

    /// <summary>The Windows accent colour, or null if Windows doesn't say.</summary>
    public static Rgb? ReadWindowsAccent()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (k?.GetValue("AccentColor") is int abgr) return ThemeMath.FromAbgr(unchecked((uint)abgr));
            if (k?.GetValue("ColorizationColor") is int argb)
            {
                uint v = unchecked((uint)argb);
                return new Rgb((byte)((v >> 16) & 0xFF), (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF));
            }
        }
        catch { }
        return null;
    }

    // ───────────────────────── Cross-fade ─────────────────────────

    private sealed class SnapshotAdorner : Adorner
    {
        private readonly ImageSource _image;
        public SnapshotAdorner(UIElement e, ImageSource image) : base(e) { _image = image; IsHitTestVisible = false; }
        protected override void OnRender(DrawingContext dc) =>
            dc.DrawImage(_image, new Rect(new Point(0, 0), ((UIElement)AdornedElement).RenderSize));
    }

    private static List<(AdornerLayer layer, SnapshotAdorner adorner)> TakeSnapshots()
    {
        var list = new List<(AdornerLayer, SnapshotAdorner)>();
        var app = Application.Current;
        if (app == null) return list;
        foreach (Window w in app.Windows)
        {
            try
            {
                if (!w.IsVisible || w.Content is not FrameworkElement root || root.ActualWidth < 1 || root.ActualHeight < 1) continue;
                var layer = AdornerLayer.GetAdornerLayer(root);
                if (layer == null) continue;
                var dpi = VisualTreeHelper.GetDpi(root);
                var bmp = new RenderTargetBitmap(
                    (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
                    dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                bmp.Render(root);
                bmp.Freeze();
                var adorner = new SnapshotAdorner(root, bmp);
                layer.Add(adorner);
                list.Add((layer, adorner));
            }
            catch (Exception ex) { Logger.Error("Theme snapshot: " + ex.Message); }
        }
        return list;
    }

    private static void FadeOut(List<(AdornerLayer layer, SnapshotAdorner adorner)> snapshots)
    {
        foreach (var (layer, adorner) in snapshots)
        {
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(380))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
            };
            fade.Completed += (_, _) => { try { layer.Remove(adorner); } catch { } };
            adorner.BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }

    // ───────────────────────── Logo ─────────────────────────

    /// <summary>The logo in the theme's colour (the original for Graphite Mint).</summary>
    public static ImageSource? Logo
    {
        get
        {
            if (_logo != null) return _logo;
            var original = LoadOriginalLogo();
            if (original == null) return null;
            bool untouched = Current.Id == ThemeMath.DefaultId && CurrentBrand == Current.Brand;
            try { _logo = untouched ? original : Recolor(original, CurrentBrand); }
            catch (Exception ex) { Logger.Error("Logo recolour: " + ex.Message); _logo = original; }
            return _logo;
        }
    }

    private static BitmapSource? LoadOriginalLogo()
    {
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.UriSource = new Uri("pack://application:,,,/logo.png");
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch (Exception ex)
        {
            Logger.Error("Logo: " + ex.Message);
            return null;
        }
    }

    public static BitmapSource Recolor(BitmapSource src, Rgb target)
    {
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        var outp = ThemeMath.RecolorBgra(pixels, target);
        var result = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, src.DpiX, src.DpiY, PixelFormats.Bgra32, null, outp, stride);
        result.Freeze();
        return result;
    }

    /// <summary>Gives a window the theme-coloured logo as its icon (title bar / taskbar).</summary>
    public static void ApplyIcon(Window w)
    {
        try
        {
            // Windows without an icon of their own (splash) are left alone
            if (w.Icon == null && w is not Views.MainWindow) return;
            if (Logo is { } logo) w.Icon = logo;
        }
        catch (Exception ex) { Logger.Error("Window icon: " + ex.Message); }
    }

    /// <summary>A small icon handle in the theme's colour for the tray (caller destroys it), or IntPtr.Zero.</summary>
    public static IntPtr CreateTrayIcon()
    {
        try
        {
            if (Logo is not BitmapSource logo) return IntPtr.Zero;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(logo));
            using var ms = new MemoryStream();
            enc.Save(ms);
            ms.Position = 0;
            using var full = new System.Drawing.Bitmap(ms);
            using var small = new System.Drawing.Bitmap(full, new System.Drawing.Size(32, 32));
            return small.GetHicon();
        }
        catch (Exception ex)
        {
            Logger.Error("Tray icon: " + ex.Message);
            return IntPtr.Zero;
        }
    }
}

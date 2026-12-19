using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>
/// Settings → Appearance: the theme line opens 12 theme colour dots (click one to apply it; the
/// list closes by itself, also on Esc or a click elsewhere), the Windows accent colour, animations on/off.
/// </summary>
public partial class MainWindow
{
    private bool _themeOpen;
    private readonly List<(Border card, ThemeDef theme)> _themeCards = new();

    private void InitThemeSection()
    {
        var s = AppSettings.Load();
        WinAccentCheck.IsChecked = s.UseWindowsAccent;
        AnimCheck.IsChecked = s.Animations;

        foreach (var t in ThemeMath.Themes)
        {
            var card = BuildThemeCard(t);
            _themeCards.Add((card, t));
            ThemeGrid.Children.Add(card);
        }
        RefreshThemeSection();
        ThemeService.Changed += RefreshThemeSection;

        // Esc or a click outside the opened list closes it
        PreviewKeyDown += (_, e) =>
        {
            if (_themeOpen && e.Key == Key.Escape) { SetThemeOpen(false); e.Handled = true; }
        };
        PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!_themeOpen || e.OriginalSource is not DependencyObject d) return;
            if (IsInside(d, ThemeHeader) || IsInside(d, ThemeBody)) return;
            SetThemeOpen(false);
        };
    }

    private static bool IsInside(DependencyObject d, DependencyObject container)
    {
        for (var x = d; x != null; x = x is Visual || x is System.Windows.Media.Media3D.Visual3D
                 ? VisualTreeHelper.GetParent(x) : LogicalTreeHelper.GetParent(x))
            if (ReferenceEquals(x, container)) return true;
        return false;
    }

    /// <summary>A round colour dot of the theme (its accent on its background); the name is the tooltip.</summary>
    private Border BuildThemeCard(ThemeDef t)
    {
        SolidColorBrush B(Rgb c) { var b = new SolidColorBrush(ThemeService.ToColor(c)); b.Freeze(); return b; }

        var inner = new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = B(t.Brand),
            BorderBrush = B(t.Bg), BorderThickness = new Thickness(2.5)   // a ring of the theme's background
        };
        var ring = new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(2),
            Padding = new Thickness(1), Margin = new Thickness(0, 0, 6, 6), Child = inner,
            Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = t.Name, Focusable = true
        };
        ring.MouseLeftButtonUp += (_, _) => SelectTheme(t);
        ring.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { SelectTheme(t); e.Handled = true; } };
        return ring;
    }

    /// <summary>Colours of the cards and of the collapsed line, after any theme change.</summary>
    private void RefreshThemeSection()
    {
        var cur = ThemeService.Current;
        ThemeNameText.Text = cur.Name;

        foreach (var (card, t) in _themeCards)
        {
            // The chosen one gets a ring in the text colour
            if (t.Id == cur.Id) card.SetResourceReference(Border.BorderBrushProperty, "TextBrush");
            else card.BorderBrush = Brushes.Transparent;
        }
        ThemeAccentNote.Visibility = AppSettings.Load().UseWindowsAccent ? Visibility.Visible : Visibility.Collapsed;

        // Theme-coloured logo in the sidebar and in About
        if (ThemeService.Logo is { } logo)
        {
            SidebarLogo.Source = logo;
            AboutLogo.Source = logo;
        }
    }

    private void SelectTheme(ThemeDef t)
    {
        var s = AppSettings.Load();
        if (!t.Id.Equals(s.Theme, StringComparison.OrdinalIgnoreCase))
        {
            s.Theme = t.Id;
            AppSettings.Save(s);
            ThemeService.ApplyFromSettings(animate: true);
        }
        // Close a moment later, so the choice is seen
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ThemeService.AnimationsEnabled ? 260 : 0) };
        timer.Tick += (_, _) => { timer.Stop(); SetThemeOpen(false); };
        timer.Start();
    }

    private void ThemeHeader_Click(object sender, MouseButtonEventArgs e) => SetThemeOpen(!_themeOpen);

    private void ThemeHeader_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space) { SetThemeOpen(!_themeOpen); e.Handled = true; }
    }

    /// <summary>Opens / closes the theme cards (slides when animations are on).</summary>
    private void SetThemeOpen(bool open)
    {
        if (_themeOpen == open) return;
        _themeOpen = open;

        ThemeBodyContent.Measure(new Size(ThemeBody.ActualWidth > 0 ? ThemeBody.ActualWidth : 600, double.PositiveInfinity));
        double full = ThemeBodyContent.DesiredSize.Height;
        double from = ThemeBody.ActualHeight;
        double to = open ? full : 0;

        if (!ThemeService.AnimationsEnabled)
        {
            ThemeBody.BeginAnimation(HeightProperty, null);
            ThemeBody.Height = open ? double.NaN : 0;
            ThemeChevronRotate.Angle = open ? 180 : 0;
            return;
        }

        var time = TimeSpan.FromMilliseconds(open ? 280 : 200);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var grow = new DoubleAnimation(from, to, time) { EasingFunction = ease };
        grow.Completed += (_, _) =>
        {
            if (_themeOpen != open) return;   // toggled again meanwhile
            ThemeBody.BeginAnimation(HeightProperty, null);
            ThemeBody.Height = open ? double.NaN : 0;   // open: follow the content (language change, resize)
        };
        ThemeBody.BeginAnimation(HeightProperty, grow);
        ThemeChevronRotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(open ? 180 : 0, time) { EasingFunction = ease });
    }

    private void WinAccent_Changed(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading) return;
        var s = AppSettings.Load();
        s.UseWindowsAccent = WinAccentCheck.IsChecked == true;
        AppSettings.Save(s);
        ThemeService.ApplyFromSettings(animate: true);
    }

    private void Anim_Changed(object sender, RoutedEventArgs e)
    {
        if (_settingsLoading) return;
        var s = AppSettings.Load();
        s.Animations = AnimCheck.IsChecked == true;
        AppSettings.Save(s);
        ThemeService.ApplyFromSettings(animate: false);
    }
}

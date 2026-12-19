using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>
/// Settings → Appearance: the theme line opens a grid of 12 theme cards (click one to apply it; the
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

    /// <summary>A small picture of the theme: sidebar with an accent bar, a panel, a selected row.</summary>
    private Border BuildThemeCard(ThemeDef t)
    {
        SolidColorBrush B(Rgb c) { var b = new SolidColorBrush(ThemeService.ToColor(c)); b.Freeze(); return b; }

        var mini = new Grid { Height = 38 };
        mini.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28, GridUnitType.Star) });
        mini.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72, GridUnitType.Star) });

        var side = new StackPanel { Background = B(t.Sidebar) };
        side.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(4, 6, 6, 0), Background = B(t.Brand) });
        side.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(4, 4, 8, 0), Background = B(t.Muted), Opacity = 0.5 });
        Grid.SetColumn(side, 0);

        var main = new StackPanel { Background = B(t.Bg) };
        main.Children.Add(new Border { Height = 7, CornerRadius = new CornerRadius(2), Margin = new Thickness(5, 5, 5, 0), Background = B(t.Panel) });
        main.Children.Add(new Border { Height = 5, CornerRadius = new CornerRadius(2), Margin = new Thickness(5, 4, 5, 0), Background = B(t.BrandSoft) });
        main.Children.Add(new Border { Height = 5, CornerRadius = new CornerRadius(2), Margin = new Thickness(5, 3, 5, 0), Background = B(t.Panel) });
        Grid.SetColumn(main, 1);
        mini.Children.Add(side);
        mini.Children.Add(main);

        var name = new TextBlock { Text = t.Name, FontSize = 11.5, Margin = new Thickness(2, 5, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        var check = new TextBlock
        {
            FontFamily = new FontFamily("Segoe MDL2 Assets"), Text = "\uE73E", FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 5, 0),
            Foreground = B(t.Brand), Visibility = Visibility.Collapsed
        };

        var stack = new StackPanel();
        stack.Children.Add(new Border { CornerRadius = new CornerRadius(4), ClipToBounds = true, Child = mini });
        stack.Children.Add(name);
        var content = new Grid();
        content.Children.Add(stack);
        content.Children.Add(check);

        var card = new Border
        {
            CornerRadius = new CornerRadius(7), Padding = new Thickness(5), Margin = new Thickness(0, 0, 7, 7),
            BorderThickness = new Thickness(2), Cursor = Cursors.Hand, Child = content, Tag = check,
            ToolTip = t.Name
        };
        card.MouseLeftButtonUp += (_, _) => SelectTheme(t);
        return card;
    }

    /// <summary>Colours of the cards and of the collapsed line, after any theme change.</summary>
    private void RefreshThemeSection()
    {
        var cur = ThemeService.Current;
        ThemeNameText.Text = cur.Name;

        var swatch = new Grid();
        swatch.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(35, GridUnitType.Star) });
        swatch.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(65, GridUnitType.Star) });
        var left = new Border { Background = new SolidColorBrush(ThemeService.ToColor(cur.Sidebar)) };
        var right = new Border { Background = new SolidColorBrush(ThemeService.ToColor(ThemeService.CurrentBrand)) };
        Grid.SetColumn(right, 1);
        swatch.Children.Add(left);
        swatch.Children.Add(right);
        ThemeSwatch.Child = swatch;

        foreach (var (card, t) in _themeCards)
        {
            bool sel = t.Id == cur.Id;
            if (sel)
            {
                card.SetResourceReference(Border.BorderBrushProperty, "BrandBrush");
                card.SetResourceReference(Border.BackgroundProperty, "BrandSoftBrush");
            }
            else
            {
                card.BorderBrush = Brushes.Transparent;
                card.SetResourceReference(Border.BackgroundProperty, "BgBrush");
            }
            ((TextBlock)card.Tag).Visibility = sel ? Visibility.Visible : Visibility.Collapsed;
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

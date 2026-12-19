using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using System.Windows.Threading;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>
/// Opening animation ("Arc toss"):
///   1. the neon bin pops in, closed;
///   2. the lid swings open;
///   3. apps, folders and files are tossed in from both sides — the lid flaps and the bin squashes on each one;
///   4. the bin fills up (its final look is the logo), "UpRoot" fades in and "Samir" is written like a signature.
/// Click anywhere to skip.
/// </summary>
public partial class SplashWindow : Window
{
    public event Action? Finished;

    // Timeline (milliseconds)
    private const int LidOpenStart = 260;
    private const int LidOpenEnd = 740;
    private const int FirstThrow = 650;
    private const int ThrowGap = 190;
    private const int ThrowDuration = 780;
    private const int ItemCount = 7;
    private const double MouthX = 50, MouthY = 42;     // bin opening, in artwork units
    private const double LidOpenAngle = -105;

    private static int ArrivalOf(int k) => FirstThrow + k * ThrowGap + (int)(ThrowDuration * 0.9);
    private static int EndTime => ArrivalOf(ItemCount - 1) + 200;

    private readonly List<DispatcherTimer> _timers = new();
    private bool _finished;

    public SplashWindow()
    {
        InitializeComponent();
        ApplyThemeColors();
        VersionText.Text = "v" + UpdateService.CurrentVersionText;
        PrefixText.Text = Loc.T("CreatedByPrefix");
        SuffixText.Text = Loc.T("CreatedBySuffix");
        if (PrefixText.Text.Length == 0) PrefixText.Visibility = Visibility.Collapsed;
        if (SuffixText.Text.Length == 0) SuffixText.Visibility = Visibility.Collapsed;

        Loaded += (_, _) => Animate();
        MouseLeftButtonDown += (_, _) => Finish();
    }

    /// <summary>The glows and the card's inner light follow the colour theme (the original mint stays exact).</summary>
    private void ApplyThemeColors()
    {
        var t = ThemeService.Current;
        if (t.Id == ThemeMath.DefaultId && ThemeService.CurrentBrand == t.Brand) return;
        var brand = ThemeService.CurrentBrand;
        NameGlow.Color = ThemeService.ToColor(ThemeMath.Mix(brand, t.Bg, 0.35));
        SamirGlow.Color = ThemeService.ToColor(brand);
        CardGlowInner.Color = ThemeService.ToColor(ThemeMath.Mix(t.Bg, brand, 0.08));
    }

    private void Animate()
    {
        int end = EndTime;

        // 1) Card and bin appear
        Fade(Root, 0, 1, 0, 250);
        var pop = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 };
        BinScale.BeginAnimation(ScaleTransform.ScaleXProperty, BinSquash(true, pop));
        BinScale.BeginAnimation(ScaleTransform.ScaleYProperty, BinSquash(false, pop));

        // 2) + 3) Lid: opens, then flaps on every item that lands
        LidRotate.BeginAnimation(RotateTransform.AngleProperty, LidTimeline());
        At(LidOpenStart, () => SoundService.Play(SoundKind.Open));

        for (int k = 0; k < ItemCount; k++)
        {
            ThrowItem(k);
            At(ArrivalOf(k), () => SoundService.Play(SoundKind.Click));
        }

        // 4) Bin fills up (= logo), glow pulse, name, signature
        var soft = new CubicEase { EasingMode = EasingMode.EaseOut };
        Fade(Inside, 0, 1, end, 450, soft);
        InsideShift.BeginAnimation(TranslateTransform.YProperty, Anim(26, 0, end, 450, soft));
        At(end, () => SoundService.Play(SoundKind.Done));

        var glow = new DoubleAnimationUsingKeyFrames { BeginTime = Ms(end + 300) };
        glow.KeyFrames.Add(new LinearDoubleKeyFrame(16, KeyTime.FromTimeSpan(Ms(0))));
        glow.KeyFrames.Add(new LinearDoubleKeyFrame(34, KeyTime.FromTimeSpan(Ms(300))));
        glow.KeyFrames.Add(new LinearDoubleKeyFrame(18, KeyTime.FromTimeSpan(Ms(700))));
        BinGlow.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty, glow);

        Fade(NameText, 0, 1, end + 350, 450, soft);
        NameShift.BeginAnimation(TranslateTransform.YProperty, Anim(8, 0, end + 350, 450, soft));

        Fade(PrefixText, 0, 1, end + 700, 400);
        At(end + 900, WriteSignature);
        Fade(SuffixText, 0, 1, end + 1500, 400);
        Fade(VersionText, 0, 1, end + 900, 400);

        // Out
        At(end + 2300, () =>
        {
            var fadeOut = Anim(1, 0, 0, 300);
            fadeOut.Completed += (_, _) => Finish();
            Root.BeginAnimation(OpacityProperty, fadeOut);
        });
    }

    /// <summary>Bin scale: pop-in at the start, a small squash each time an item lands.</summary>
    private static DoubleAnimationUsingKeyFrames BinSquash(bool horizontal, IEasingFunction pop)
    {
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0.6, KeyTime.FromTimeSpan(Ms(0))));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(Ms(420)), pop));
        for (int k = 0; k < ItemCount; k++)
        {
            int t = ArrivalOf(k);
            a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(Ms(t))));
            a.KeyFrames.Add(new LinearDoubleKeyFrame(horizontal ? 1.06 : 0.94, KeyTime.FromTimeSpan(Ms(t + 80))));
            a.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(Ms(t + 160))));
        }
        return a;
    }

    private static DoubleAnimationUsingKeyFrames LidTimeline()
    {
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(Ms(0))));
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(Ms(LidOpenStart))));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(LidOpenAngle, KeyTime.FromTimeSpan(Ms(LidOpenEnd)),
            new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 }));
        for (int k = 0; k < ItemCount; k++)
        {
            int t = ArrivalOf(k);   // gaps between arrivals (190 ms) are longer than a flap (160 ms)
            a.KeyFrames.Add(new LinearDoubleKeyFrame(LidOpenAngle, KeyTime.FromTimeSpan(Ms(t))));
            a.KeyFrames.Add(new LinearDoubleKeyFrame(LidOpenAngle - 10, KeyTime.FromTimeSpan(Ms(t + 80))));
            a.KeyFrames.Add(new LinearDoubleKeyFrame(LidOpenAngle, KeyTime.FromTimeSpan(Ms(t + 160))));
        }
        return a;
    }

    /// <summary>One app / folder / file thrown in an arc from the left or right into the bin.</summary>
    private void ThrowItem(int k)
    {
        const double size = 16;
        var item = MakeItem(k, size);
        Canvas.SetLeft(item, MouthX - size / 2);
        Canvas.SetTop(item, MouthY - size / 2);
        item.Opacity = 0;

        var scale = new ScaleTransform(1, 1, size / 2, size / 2);
        var rotate = new RotateTransform(0, size / 2, size / 2);
        var move = new TranslateTransform();
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(rotate);
        group.Children.Add(move);
        item.RenderTransform = group;
        FlyLayer.Children.Add(item);

        double side = k % 2 == 1 ? 1 : -1;
        double sx = side * 135, sy = 70 + (k % 3) * 12;
        var begin = Ms(FirstThrow + k * ThrowGap);

        move.BeginAnimation(TranslateTransform.XProperty, Keys(begin, (0, sx), (0.5, sx * 0.45), (0.88, 0), (1, 0)));
        move.BeginAnimation(TranslateTransform.YProperty, Keys(begin, (0, sy), (0.5, -58), (0.88, -4), (1, 14)));
        rotate.BeginAnimation(RotateTransform.AngleProperty, Keys(begin, (0, 0), (0.5, side * 180), (0.88, side * 330), (1, side * 360)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Keys(begin, (0, 1), (0.88, 0.9), (1, 0.3)));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Keys(begin, (0, 1), (0.88, 0.9), (1, 0.3)));
        item.BeginAnimation(OpacityProperty, Keys(begin, (0, 0), (0.08, 1), (0.88, 1), (1, 0)));
    }

    private static readonly Color[] TileColors =
    {
        Color.FromRgb(0x58, 0x65, 0xF2), Color.FromRgb(0x42, 0x85, 0xF4), Color.FromRgb(0xE2, 0x4B, 0x4A),
        Color.FromRgb(0xEF, 0x9F, 0x27), Color.FromRgb(0x1D, 0x9E, 0x75), Color.FromRgb(0xD4, 0x53, 0x7E),
        Color.FromRgb(0x7F, 0x77, 0xDD)
    };

    /// <summary>Item k: an app tile, a folder or a file (cycling).</summary>
    private static FrameworkElement MakeItem(int k, double size)
    {
        var host = new Canvas { Width = size, Height = size };
        double u = size / 18.0;   // drawings below use an 18 x 18 grid

        switch (k % 3)
        {
            case 0: // app tile
                host.Children.Add(MakeRect(1 * u, 1 * u, 16 * u, 16 * u, 4 * u, new SolidColorBrush(TileColors[k % TileColors.Length])));
                host.Children.Add(MakeRect(5 * u, 5 * u, 8 * u, 8 * u, 2 * u, new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF))));
                break;
            case 1: // folder
                host.Children.Add(new Path
                {
                    Data = Geometry.Parse("M1,4 Q1,2 3,2 H7 L9,4 H15 Q17,4 17,6 V14 Q17,16 15,16 H3 Q1,16 1,14 Z"),
                    Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x9F, 0x27)),
                    RenderTransform = new ScaleTransform(u, u)
                });
                host.Children.Add(new Path
                {
                    Data = Geometry.Parse("M1,7 H17"),
                    Stroke = new SolidColorBrush(Color.FromRgb(0xFA, 0xC7, 0x75)),
                    StrokeThickness = 1.5,
                    RenderTransform = new ScaleTransform(u, u)
                });
                break;
            default: // file
                host.Children.Add(new Path
                {
                    Data = Geometry.Parse("M3,1 H11 L15,5 V17 H3 Z"),
                    Fill = new SolidColorBrush(Color.FromRgb(0xE6, 0xE8, 0xEC)),
                    RenderTransform = new ScaleTransform(u, u)
                });
                host.Children.Add(new Path
                {
                    Data = Geometry.Parse("M5.5,9 H12.5 M5.5,12 H12.5"),
                    Stroke = new SolidColorBrush(Color.FromRgb(0x88, 0x87, 0x80)),
                    StrokeThickness = 1.3,
                    RenderTransform = new ScaleTransform(u, u)
                });
                break;
        }
        return host;
    }

    private static Rectangle MakeRect(double x, double y, double w, double h, double r, Brush fill)
    {
        var rect = new Rectangle { Width = w, Height = h, RadiusX = r, RadiusY = r, Fill = fill };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        return rect;
    }

    /// <summary>"Samir" is revealed left to right, like a pen writing it.</summary>
    private void WriteSignature()
    {
        double w = Math.Max(1, SamirText.ActualWidth), h = Math.Max(1, SamirText.ActualHeight);
        var clip = new RectangleGeometry(new Rect(0, -6, 0, h + 12));
        SamirText.Clip = clip;
        SamirText.Opacity = 1;
        clip.BeginAnimation(RectangleGeometry.RectProperty,
            new RectAnimation(new Rect(0, -6, 0, h + 12), new Rect(0, -6, w + 4, h + 12), TimeSpan.FromMilliseconds(900))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            });
    }

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        foreach (var t in _timers) t.Stop();
        _timers.Clear();
        Finished?.Invoke();
    }

    // ── helpers ──

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    private void At(int ms, Action action)
    {
        var timer = new DispatcherTimer { Interval = Ms(Math.Max(1, ms)) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_finished) action();
        };
        _timers.Add(timer);
        timer.Start();
    }

    private static DoubleAnimation Anim(double from, double to, int beginMs, int durMs, IEasingFunction? ease = null) =>
        new(from, to, Ms(durMs)) { BeginTime = Ms(beginMs), EasingFunction = ease };

    private static void Fade(UIElement target, double from, double to, int beginMs, int durMs, IEasingFunction? ease = null) =>
        target.BeginAnimation(OpacityProperty, Anim(from, to, beginMs, durMs, ease));

    /// <summary>Key frames over one throw; offsets are fractions of <see cref="ThrowDuration"/>.</summary>
    private static DoubleAnimationUsingKeyFrames Keys(TimeSpan begin, params (double at, double value)[] frames)
    {
        var a = new DoubleAnimationUsingKeyFrames { BeginTime = begin, FillBehavior = FillBehavior.HoldEnd };
        foreach (var (at, value) in frames)
            a.KeyFrames.Add(new LinearDoubleKeyFrame(value, KeyTime.FromTimeSpan(Ms(at * ThrowDuration))));
        return a;
    }
}

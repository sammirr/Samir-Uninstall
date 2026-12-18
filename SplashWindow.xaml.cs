using System.Windows;
using System.Windows.Media.Animation;
using SamirUninstaller.Services;

namespace SamirUninstaller.Views;

/// <summary>Opening animation: the logo pops in with a swoosh, then the main window opens.</summary>
public partial class SplashWindow : Window
{
    public event Action? Finished;

    public SplashWindow()
    {
        InitializeComponent();
        VersionText.Text = "v" + UpdateService.CurrentVersionText;
        Loaded += (_, _) => Animate();
    }

    private void Animate()
    {
        SoundService.Play(SoundKind.Open);

        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 };
        var sb = new Storyboard();

        Add(sb, Root, "Opacity", 0, 1, 0, 250);
        Add(sb, Logo, "(UIElement.RenderTransform).(ScaleTransform.ScaleX)", 0.6, 1, 0, 550, ease);
        Add(sb, Logo, "(UIElement.RenderTransform).(ScaleTransform.ScaleY)", 0.6, 1, 0, 550, ease);
        Add(sb, TitleText, "Opacity", 0, 1, 300, 350);
        Add(sb, VersionText, "Opacity", 0, 1, 450, 350);
        Add(sb, Root, "Opacity", 1, 0, 1250, 250);

        sb.Completed += (_, _) => Finished?.Invoke();
        sb.Begin();
    }

    private static void Add(Storyboard sb, DependencyObject target, string path,
        double from, double to, int beginMs, int durMs, IEasingFunction? ease = null)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(durMs))
        {
            BeginTime = TimeSpan.FromMilliseconds(beginMs),
            EasingFunction = ease
        };
        Storyboard.SetTarget(a, target);
        Storyboard.SetTargetProperty(a, new PropertyPath(path));
        sb.Children.Add(a);
    }
}

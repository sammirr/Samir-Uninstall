using System.Windows;
using System.Windows.Threading;
using UpRoot.Models;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>
/// One confirmation before an uninstall (single, batch or "cut the root").
///  • the restore-point box is never ticked in advance and not remembered — a hurried Enter can't create one by accident;
///  • risky programs (runtimes, drivers, system parts) show their warning inside the dialog, Cancel is the default
///    button and Uninstall unlocks after a short pause, so Enter or a double click can't remove them by mistake.
/// </summary>
public partial class ConfirmUninstallWindow : Window
{
    private const int RiskPauseSeconds = 3;
    private readonly DispatcherTimer? _timer;
    private int _left;
    private readonly string _okText;

    /// <summary>True when the user ticked "create a restore point".</summary>
    public bool CreateRestorePoint { get; private set; }

    /// <summary>True when at least one program needs attention.</summary>
    public bool Risky { get; }

    public ConfirmUninstallWindow(IReadOnlyList<InstalledProgram> targets, bool rootCut)
    {
        InitializeComponent();
        bool batch = targets.Count > 1;

        var risks = targets
            .Select(p => (p, level: CriticalGuard.Check(p)))
            .Where(t => t.level != CriticalLevel.None && t.level != CriticalLevel.Self)
            .ToList();
        Risky = risks.Count > 0;

        if (batch)
        {
            Title = Loc.T("BatchTitle");
            HeadText.Text = Loc.F("CdBatchHead", targets.Count);
            SubText.Text = Loc.T("CdBatchSub");
            ListBorder.Visibility = Visibility.Visible;
            ListText.Text = string.Join("\n", targets.Select(p => "• " + p.Name));
            StepsText.Text = Loc.T("CdBatchSteps");
            if (Risky)
                WarnText.Text = Loc.T("CdAttention") + "\n" +
                                string.Join("\n", risks.Select(t => $"• {t.p.Name} — {Loc.T("WarnShort_" + t.level)}"));
        }
        else
        {
            var p = targets[0];
            if (rootCut)
            {
                Title = Loc.T("RootCutTitle");
                HeadIcon.Text = "\uE8BB";
                HeadText.Text = Loc.F("CdRootHead", p.Name);
                SubText.Text = Loc.T("CdRootSub");
                StepsText.Text = Loc.T("CdRootSteps");
            }
            else
            {
                HeadText.Text = Loc.F("CdHead", p.Name);
                SubText.Text = string.IsNullOrWhiteSpace(p.Publisher) ? "" : p.Publisher;
                StepsText.Text = Loc.T("CdSteps");
            }
            if (Risky)
            {
                // The shared warning texts end with "Remove anyway?" — the buttons already ask that
                var w = Loc.F(CriticalGuard.MessageKey(risks[0].level), p.Name);
                int cut = w.LastIndexOf("\n\n", StringComparison.Ordinal);
                WarnText.Text = cut > 0 ? w[..cut] : w;
            }
        }
        if (SubText.Text == "") SubText.Visibility = Visibility.Collapsed;

        _okText = rootCut ? Loc.T("CdRootOk") : Loc.T("CdOk");
        OkButton.Content = _okText;

        if (Risky)
        {
            // Cancel is the safe default; Uninstall waits a moment
            WarnBorder.Visibility = Visibility.Visible;
            CancelButton.IsDefault = true;
            CancelButton.Style = (Style)FindResource("AccentButton");
            OkButton.IsEnabled = false;
            _left = RiskPauseSeconds;
            OkButton.Content = $"{_okText} ({_left})";
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) =>
            {
                if (--_left > 0) { OkButton.Content = $"{_okText} ({_left})"; return; }
                _timer!.Stop();
                OkButton.Content = _okText;
                OkButton.IsEnabled = true;
            };
            Loaded += (_, _) => { CancelButton.Focus(); _timer.Start(); };
        }
        else
        {
            OkButton.IsDefault = true;
            OkButton.Style = (Style)FindResource("DangerButton");
            Loaded += (_, _) => OkButton.Focus();
        }
        Closed += (_, _) => _timer?.Stop();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!OkButton.IsEnabled) return;
        CreateRestorePoint = RestoreCheck.IsChecked == true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

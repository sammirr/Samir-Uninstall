using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UpRoot.Models;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>One program in a "Hidden installs" group.</summary>
public sealed class BundleRow
{
    public InstalledProgram Program { get; init; } = null!;
    public string Name => Program.Name;
    public string Detail { get; init; } = "";
    public string TagText { get; init; } = "";
    public Brush TagBg { get; init; } = Brushes.Transparent;
    public Brush TagFg { get; init; } = Brushes.Transparent;
    public Visibility TagVisibility => TagText == "" ? Visibility.Collapsed : Visibility.Visible;
}

/// <summary>A group of programs that came the same way (e.g. "uTorrent's installer also added …").</summary>
public sealed class BundleGroup
{
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public Brush Accent { get; init; } = Brushes.Transparent;
    public List<BundleRow> Rows { get; init; } = new();
}

/// <summary>One entry of the "cut the root" list as shown on the page.</summary>
public sealed class GuardRow
{
    public GuardEntry Entry { get; init; } = null!;
    public string Name => Entry.Name;
    public string Detail { get; init; } = "";
    public string Stats { get; init; } = "";
}

public partial class MainWindow
{
    private bool _bnBusy;
    private bool _bnLoaded;
    private bool _cdmLoading;

    private static Brush Hex(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private static readonly Brush TagPupBg = Hex("#501313"), TagPupFg = Hex("#F7C1C1");
    private static readonly Brush TagOfferBg = Hex("#412402"), TagOfferFg = Hex("#FAC775");
    private static readonly Brush TagBackBg = Hex("#4B1528"), TagBackFg = Hex("#F4C0D1");

    /// <summary>Called when the page opens.</summary>
    private void OnBundlesPageShown()
    {
        LoadGuardList();
        if (!_bnLoaded) _ = ScanBundlesAsync();
    }

    private async void BnScan_Click(object sender, RoutedEventArgs e) => await ScanBundlesAsync();

    private async Task ScanBundlesAsync()
    {
        if (_bnBusy) return;
        if (_all.Count == 0)
        {
            BnStatusText.Text = Loc.T("BnWait");   // the program list is still loading
            return;
        }
        _bnBusy = true;
        BnScanButton.IsEnabled = false;
        BnStatusText.Text = Loc.T("BnScanning");
        try
        {
            var programs = _all.ToList();
            var progress = new Progress<string>(t => BnStatusText.Text = t);
            var links = await Task.Run(() => BundleDetector.Scan(programs, progress));
            var guard = RootGuard.Load();

            var byId = programs.GroupBy(BundleDetector.IdOf).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var groups = new List<BundleGroup>();

            // 1) Programs whose root was cut, but that are installed again
            var returned = programs
                .Select(p => (p, entry: RootGuard.FindMatch(guard, new GuardCandidate(p.Name, p.Publisher, "", InstallerLike: true))))
                .Where(t => t.entry != null)
                .Select(t => new BundleRow
                {
                    Program = t.p,
                    Detail = Loc.F("BnReturnedDetail", t.entry!.Added.ToString("yyyy-MM-dd")),
                    TagText = Loc.T("BnTagReturned"), TagBg = TagBackBg, TagFg = TagBackFg
                })
                .ToList();
            if (returned.Count > 0)
                groups.Add(new BundleGroup
                {
                    Title = Loc.T("BnGroupReturned"), Subtitle = Loc.T("BnGroupReturnedSub"),
                    Accent = (Brush)FindResource("DangerBrush"), Rows = returned
                });
            var returnedIds = returned.Select(r => BundleDetector.IdOf(r.Program)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 2) Bundled programs, grouped by how they came and with what
            foreach (var g in links.Where(l => byId.ContainsKey(l.ChildId) && !returnedIds.Contains(l.ChildId))
                                   .GroupBy(l => (l.Evidence, l.ParentName, l.Installer))
                                   .OrderBy(g => g.Key.Evidence))
            {
                var (evidence, parent, installer) = g.Key;
                var rows = g.Select(l => MakeRow(byId[l.ChildId], l)).OrderBy(r => r.Name).ToList();
                groups.Add(evidence switch
                {
                    BundleEvidence.Traced => new BundleGroup
                    {
                        Title = Loc.F("BnGroupTraced", installer ?? parent), Subtitle = Loc.T("BnGroupTracedSub"),
                        Accent = (Brush)FindResource("BrandBrush"), Rows = rows
                    },
                    BundleEvidence.Likely => new BundleGroup
                    {
                        Title = Loc.F("BnGroupLikely", parent), Subtitle = Loc.T("BnGroupLikelySub"),
                        Accent = (Brush)FindResource("WarnBrush"), Rows = rows
                    },
                    BundleEvidence.Possible => new BundleGroup
                    {
                        Title = Loc.F("BnGroupPossible", parent), Subtitle = Loc.T("BnGroupPossibleSub"),
                        Accent = (Brush)FindResource("BorderBrush"), Rows = rows
                    },
                    _ => new BundleGroup
                    {
                        Title = Loc.T("BnGroupKnown"), Subtitle = Loc.T("BnGroupKnownSub"),
                        Accent = (Brush)FindResource("BorderBrush"), Rows = rows
                    }
                });
            }

            BnGroups.ItemsSource = groups;
            int count = groups.Sum(x => x.Rows.Count);
            BnEmptyText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            BnStatusText.Text = count == 0 ? Loc.T("BnNothing") : Loc.F("BnSummary", count);
            _bnLoaded = true;
        }
        catch (Exception ex)
        {
            BnStatusText.Text = Loc.F("ErrorPrefix", ex.Message);
            Logger.Error("Hidden installs scan: " + ex);
        }
        finally
        {
            _bnBusy = false;
            BnScanButton.IsEnabled = true;
        }
    }

    private static BundleRow MakeRow(InstalledProgram p, BundleLink l)
    {
        var parts = new List<string>();
        if (p.Publisher != "") parts.Add(p.Publisher);
        if (p.SizeText != "") parts.Add(p.SizeText);
        if (l.Evidence == BundleEvidence.Traced && l.Installer != null) parts.Add(Loc.F("BnInstaller", l.Installer));
        if (l.Gap.HasValue)
            parts.Add(l.Gap.Value.TotalMinutes < 1 ? Loc.T("BnGapUnder1") : Loc.F("BnGapMin", (int)Math.Round(l.Gap.Value.TotalMinutes)));

        var known = KnownBundleware.Match(p.Name, p.Publisher);
        return new BundleRow
        {
            Program = p,
            Detail = string.Join("  •  ", parts),
            TagText = known == null ? "" : Loc.T(known.Tier == BundleTier.Pup ? "BnTagPup" : "BnTagOffer"),
            TagBg = known?.Tier == BundleTier.Pup ? TagPupBg : TagOfferBg,
            TagFg = known?.Tier == BundleTier.Pup ? TagPupFg : TagOfferFg
        };
    }

    private void BnUninstall_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BundleRow row)
            _ = RunUninstallAsync(new List<InstalledProgram> { row.Program });
    }

    private void BnRootCut_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BundleRow row)
            _ = RunUninstallAsync(new List<InstalledProgram> { row.Program }, rootCut: true);
    }

    private void CmRootCut_Click(object sender, RoutedEventArgs e)
    {
        if (Selected != null) _ = RunUninstallAsync(new List<InstalledProgram> { Selected }, rootCut: true);
    }

    // ───────────── "Cut the root" list ─────────────

    private void LoadGuardList()
    {
        if (GuardList == null) return;
        var entries = RootGuard.Load();
        RootGuard.FillStats(entries);
        GuardList.ItemsSource = entries
            .OrderByDescending(x => x.Added)
            .Select(x => new GuardRow
            {
                Entry = x,
                Detail = Loc.F("GuardDetail", x.Keyword) + (x.Signer != "" ? Loc.F("GuardSigner", x.Signer) : "") +
                         "  •  " + x.Added.ToString("yyyy-MM-dd"),
                Stats = x.BlockedCount == 0
                    ? Loc.T("GuardNever")
                    : Loc.F("GuardStats", x.BlockedCount, x.LastBlocked?.ToString("yyyy-MM-dd HH:mm") ?? "", x.LastBlockedWhat)
            })
            .ToList();
        GuardEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        GuardStatusText.Text = entries.Count == 0 ? "" :
            MonitorManager.IsRunning ? Loc.T("GuardStatusOn") : Loc.T("GuardStatusStarting");
        GuardStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, MonitorManager.IsRunning ? "SuccessBrush" : "MutedBrush");

        _cdmLoading = true;
        BnCdmCheck.IsChecked = RootGuard.WindowsSuggestedAppsBlocked;
        _cdmLoading = false;
    }

    private async void GuardRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GuardRow row) return;
        if (MessageBox.Show(this, Loc.F("GuardRemoveConfirm", row.Name), Loc.T("ConfirmTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        RootGuard.Remove(row.Entry.Id);
        LoadGuardList();
        await Task.Run(MonitorManager.Apply);   // stops the monitor if nothing is left for it
        LoadGuardList();
    }

    private void BnCdm_Changed(object sender, RoutedEventArgs e)
    {
        if (_cdmLoading) return;
        try { RootGuard.SetWindowsSuggestedAppsBlocked(BnCdmCheck.IsChecked == true); }
        catch (Exception ex)
        {
            MessageBox.Show(this, Loc.F("ErrorPrefix", ex.Message), Loc.T("WarningTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            LoadGuardList();
        }
    }
}

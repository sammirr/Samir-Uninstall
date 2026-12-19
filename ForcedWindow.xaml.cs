using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UpRoot.Models;
using UpRoot.Services;

namespace UpRoot.Views;

/// <summary>Forced uninstall: the user points to a program folder (or exe) that is not in the list.</summary>
public partial class ForcedWindow : Window
{
    private readonly List<InstalledProgram> _installed;
    private string _publisher = "";
    private bool _nameEdited;

    /// <summary>A synthetic program to scan (when no registry entry matches).</summary>
    public InstalledProgram? Result { get; private set; }

    /// <summary>An installed program that owns the chosen folder — its normal uninstall should be used.</summary>
    public InstalledProgram? MatchedProgram { get; private set; }

    public ForcedWindow(List<InstalledProgram> installed)
    {
        InitializeComponent();
        _installed = installed;
        NameBox.TextChanged += (_, _) => { if (NameBox.IsKeyboardFocusWithin) _nameEdited = true; ClearError(); };
    }

    /// <summary>Filled in from the Explorer right-click menu.</summary>
    public void Prefill(string folder, string? exe) => SetFolder(folder, exe);

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog();
        if (dlg.ShowDialog(this) != true) return;
        SetFolder(dlg.FolderName, null);
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("ExeFilter"), CheckFileExists = true };
        if (dlg.ShowDialog(this) != true) return;
        SetFolder(Path.GetDirectoryName(dlg.FileName) ?? "", dlg.FileName);
    }

    private void SetFolder(string folder, string? exe)
    {
        FolderBox.Text = folder;
        _publisher = "";
        string? name = null;

        try
        {
            exe ??= Directory.EnumerateFiles(folder, "*.exe").FirstOrDefault(f =>
                !Path.GetFileName(f).StartsWith("unins", StringComparison.OrdinalIgnoreCase));
            if (exe != null)
            {
                var info = FileVersionInfo.GetVersionInfo(exe);
                name = FirstNonEmpty(info.ProductName, info.FileDescription);
                _publisher = info.CompanyName?.Trim() ?? "";
            }
        }
        catch { }

        if (!_nameEdited || string.IsNullOrWhiteSpace(NameBox.Text))
            NameBox.Text = name ?? Path.GetFileName(folder.TrimEnd('\\'));
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private void FolderBox_TextChanged(object sender, TextChangedEventArgs e) => ClearError();

    private void Scan_Click(object sender, RoutedEventArgs e)
    {
        var folder = FolderBox.Text.Trim().Trim('"');
        var name = NameBox.Text.Trim();

        if (folder == "" || !Directory.Exists(folder)) { ShowError(Loc.T("ForcedNeedFolder")); return; }
        if (name == "") { ShowError(Loc.T("ForcedNeedName")); return; }

        string norm;
        try { norm = SafetyGuard.Norm(folder); } catch { ShowError(Loc.T("ForcedNeedFolder")); return; }
        if (!SafetyGuard.IsPathSafeToDelete(norm)) { ShowError(Loc.T("ForcedUnsafeFolder")); return; }

        // Already in the list? Then its own uninstaller should run first.
        var owner = _installed.FirstOrDefault(p =>
        {
            try { return p.InstallLocation != "" && SafetyGuard.Norm(p.InstallLocation).Equals(norm, StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        });
        if (owner != null &&
            MessageBox.Show(this, Loc.F("ForcedFoundEntry", owner.Name), Loc.T("ForcedTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            MatchedProgram = owner;
            DialogResult = true;
            return;
        }

        Result = new InstalledProgram
        {
            Name = name,
            Publisher = _publisher,
            InstallLocation = norm,
            IsForced = true,
            Hive = RegistryHive.LocalMachine,
            View = RegistryView.Registry64
        };
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ShowError(string text)
    {
        ErrorText.Text = text;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        if (ErrorText != null) ErrorText.Visibility = Visibility.Collapsed;
    }
}

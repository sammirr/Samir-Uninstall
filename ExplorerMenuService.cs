using Microsoft.Win32;

namespace UpRoot.Services;

/// <summary>
/// "UpRoot" in the Explorer right-click menu (files, shortcuts, programs, folders), with two commands:
///   • Remove with UpRoot — the program the file / shortcut / folder belongs to (only on .exe / .lnk and folders)
///   • Unlock (who is using it?)
/// Machine-wide (HKLM\Software\Classes), so it works for every user; the uninstaller of UpRoot removes it.
/// Windows 11 shows it under "Show more options" (or Shift + right-click), like every classic menu entry.
/// </summary>
public static class ExplorerMenuService
{
    public static readonly string[] Roots = { @"Software\Classes\*\shell\UpRoot", @"Software\Classes\Directory\shell\UpRoot" };
    public const string UninstallArg = "--uninstall-path";
    public const string UnlockArg = "--unlock";

    private static RegistryKey Hklm() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    /// <summary>The registry values for one root (pure; unit-tested).</summary>
    public static List<(string subKey, string name, string value)> Entries(string root, string exe, string uninstallText, string unlockText)
    {
        bool files = root.Contains(@"\*\", StringComparison.Ordinal);
        var icon = $"\"{exe}\",0";
        var list = new List<(string, string, string)>
        {
            ("", "MUIVerb", "UpRoot"),
            ("", "Icon", icon),
            ("", "SubCommands", ""),
            (@"shell\1uninstall", "MUIVerb", uninstallText),
            (@"shell\1uninstall", "Icon", icon),
            (@"shell\1uninstall\command", "", $"\"{exe}\" {UninstallArg} \"%1\""),
            (@"shell\2unlock", "MUIVerb", unlockText),
            (@"shell\2unlock", "Icon", "shell32.dll,47"),
            (@"shell\2unlock\command", "", $"\"{exe}\" {UnlockArg} \"%1\""),
        };
        // On files, "Remove" only for programs and shortcuts
        if (files) list.Add((@"shell\1uninstall", "AppliesTo", "System.FileExtension:=.exe OR System.FileExtension:=.lnk"));
        return list;
    }

    public static void Register(string exe)
    {
        using var hklm = Hklm();
        foreach (var root in Roots)
        {
            try { hklm.DeleteSubKeyTree(root, false); } catch { }   // no stale entries from another language / path
            foreach (var (sub, name, value) in Entries(root, exe, Loc.T("CtxUninstall"), Loc.T("CtxUnlock")))
            {
                using var k = hklm.CreateSubKey(sub == "" ? root : root + "\\" + sub, true);
                k.SetValue(name, value, RegistryValueKind.String);
            }
        }
        Logger.Info("Explorer menu registered for " + exe);
    }

    public static void Unregister()
    {
        using var hklm = Hklm();
        foreach (var root in Roots)
            try { hklm.DeleteSubKeyTree(root, false); } catch (Exception ex) { Logger.Error("Explorer menu remove: " + ex.Message); }
    }

    /// <summary>Puts the menu in line with the setting, the exe's current path and the language.</summary>
    private static readonly object SyncLock = new();

    public static void Sync()
    {
        lock (SyncLock)
        try
        {
            var exe = Environment.ProcessPath;
            if (AppSettings.Load().ExplorerMenu && !string.IsNullOrEmpty(exe)) Register(exe);
            else Unregister();
        }
        catch (Exception ex) { Logger.Error("Explorer menu: " + ex.Message); }
    }
}

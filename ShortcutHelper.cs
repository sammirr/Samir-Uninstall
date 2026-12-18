namespace SamirUninstaller.Services;

/// <summary>Reads the target path of a .lnk shortcut (via WScript.Shell COM).</summary>
public static class ShortcutHelper
{
    private static readonly Type? ShellType = Type.GetTypeFromProgID("WScript.Shell");

    public static string GetTarget(string lnkPath)
    {
        if (ShellType == null) return "";
        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(ShellType);
            dynamic sh = shell!;
            dynamic lnk = sh.CreateShortcut(lnkPath);
            string target = lnk.TargetPath ?? "";
            return target;
        }
        catch
        {
            return "";
        }
        finally
        {
            if (shell != null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }
}

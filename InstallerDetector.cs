using System.IO;
using System.Text.RegularExpressions;

namespace UpRoot.Services;

/// <summary>Facts about a newly started process, used to decide if it is an installer.</summary>
public record ProcessFacts(
    string Path,
    string? CommandLine,
    string? Description,
    string? ProductName,
    string? Comments,
    string? OriginalFileName,
    bool BuilderSignature = false,    // WiX / NSIS / Inno binary signature (see PeInspector)
    string? Company = null);

/// <summary>
/// Decides whether a new process is a program installer (pure logic — no system calls, unit-tested).
/// </summary>
public static class InstallerDetector
{
    private static readonly Regex InstallerName = new(
        @"(setup|install|installer|_inst\b|redist|vcredist|dotnet-?runtime|windowsdesktop-runtime|aspnetcore-runtime)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UninstallerName = new(
        @"(unins|uninst|uninstall|remove)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Auto-updaters re-run setups silently all the time — they never create a new program
    private static readonly Regex UpdaterName = new(
        @"(update|updater|upgrade|patch|helper|crash|repair)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // msiexec install switches: /i /package (not /x /f /a /v /uninstall)
    private static readonly Regex MsiInstallArgs = new(
        @"(^|\s)[/-](i|package)(\s|""|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MsiNonInstallArgs = new(
        @"(^|\s)[/-](x|uninstall|f[a-z]*|v|y|z|unregserver|regserver|embedding)(\s|""|$)|-Embedding",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Folders whose programs are never treated as new installers (updates, repairs, Windows itself).</summary>
    public static List<string> DefaultExcludedFolders()
    {
        string Get(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var list = new List<string>
        {
            Get(Environment.SpecialFolder.ProgramFiles),
            Get(Environment.SpecialFolder.ProgramFilesX86),
            Get(Environment.SpecialFolder.Windows),
            Path.Combine(Get(Environment.SpecialFolder.CommonApplicationData), "Package Cache"),
            Path.Combine(Get(Environment.SpecialFolder.CommonApplicationData), "Microsoft"),
            Path.Combine(Get(Environment.SpecialFolder.LocalApplicationData), "Microsoft"),
            Path.Combine(Path.GetTempPath(), "UpRoot-update"),   // our own updates
        };
        var self = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(self)) list.Add(Path.GetDirectoryName(self) ?? "");
        return list.Where(p => !string.IsNullOrEmpty(p)).Select(SafetyGuard.Norm).Where(p => p != "").ToList();
    }

    public static bool IsMsiInstall(ProcessFacts f)
    {
        var name = Path.GetFileName(f.Path);
        if (!name.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)) return false;
        var cmd = f.CommandLine ?? "";
        return MsiInstallArgs.IsMatch(cmd) && !MsiNonInstallArgs.IsMatch(cmd);
    }

    /// <summary>Is this a program installer started by the user?</summary>
    public static bool IsInstaller(ProcessFacts f, IReadOnlyList<string> excludedFolders, string? tempFolder = null)
    {
        if (string.IsNullOrWhiteSpace(f.Path)) return false;
        if (IsMsiInstall(f)) return true;

        string full;
        try { full = SafetyGuard.Norm(f.Path); } catch { return false; }
        var file = Path.GetFileName(full);
        var bare = Path.GetFileNameWithoutExtension(full);

        var ext = Path.GetExtension(full).ToLowerInvariant();
        if (ext is not (".exe" or ".tmp")) return false;

        if (excludedFolders.Any(d => SafetyGuard.IsSameOrInside(full, d))) return false;
        if (UninstallerName.IsMatch(bare)) return false;
        if (UpdaterName.IsMatch(bare)) return false;

        // Inno Setup runs its wizard as "<name>.tmp" from a Temp sub-folder
        if (ext == ".tmp")
            return tempFolder != null && SafetyGuard.IsSameOrInside(full, SafetyGuard.Norm(tempFolder));

        if (InstallerName.IsMatch(bare)) return true;
        if (f.BuilderSignature) return true;

        // Version info written by installer builders
        string Text(string? s) => s ?? "";
        var info = $"{Text(f.Description)} | {Text(f.ProductName)} | {Text(f.OriginalFileName)}";
        if (UninstallerName.IsMatch(info)) return false;
        if (Regex.IsMatch(info, @"\b(setup|installer|install)\b", RegexOptions.IgnoreCase)) return true;
        if (Regex.IsMatch(Text(f.Comments), @"(Inno Setup|Nullsoft|NSIS|InstallShield|Advanced Installer|WiX|Squirrel)", RegexOptions.IgnoreCase))
            return true;

        return false;
    }

    /// <summary>During a session, helper processes in Temp also belong to the installation.</summary>
    public static bool IsSessionHelper(ProcessFacts f, string tempFolder)
    {
        if (string.IsNullOrWhiteSpace(f.Path)) return false;
        if (IsMsiInstall(f)) return true;
        string full;
        try { full = SafetyGuard.Norm(f.Path); } catch { return false; }
        return SafetyGuard.IsSameOrInside(full, SafetyGuard.Norm(tempFolder));
    }
}

using SamirUninstaller.Models;

namespace SamirUninstaller.Services;

/// <summary>
/// One uninstall = fingerprint BEFORE the uninstaller + scan AFTER it.
/// Everything from the fingerprint that still exists afterwards is a leftover.
/// </summary>
public class UninstallSession
{
    public InstalledProgram Program { get; }
    public string InstallDir => _scanner.InstallDir;
    private readonly LeftoverScanner _scanner;
    private List<LeftoverItem> _before = new();

    public UninstallSession(InstalledProgram program, IEnumerable<InstalledProgram>? others)
    {
        Program = program;
        _scanner = new LeftoverScanner(program, others);
    }

    /// <summary>Step 1 — while the program is still installed.</summary>
    public void Fingerprint(IProgress<string>? progress = null)
    {
        _before = _scanner.Scan(progress);
        Logger.Info($"Fingerprint of {Program.Name}: {_before.Count} items, install folder \"{_scanner.InstallDir}\"");
    }

    /// <summary>Step 2 — after the uninstaller finished.</summary>
    public List<LeftoverItem> FindLeftovers(IProgress<string>? progress = null)
    {
        var after = _scanner.Scan(progress);
        var merged = after.ToDictionary(i => i.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var item in _before)
        {
            if (merged.ContainsKey(item.Key)) continue;
            if (!LeftoverScanner.Exists(item)) continue;   // the uninstaller removed it
            merged[item.Key] = item;
        }

        var list = merged.Values
            .Where(LeftoverScanner.Exists)
            .OrderByDescending(i => i.Confidence).ThenBy(i => i.Kind).ThenBy(i => i.Path)
            .ToList();

        foreach (var i in list)
        {
            i.ProgramName = Program.Name;
            i.IsSelected = i.Confidence >= Confidence.Medium;
        }
        Logger.Info($"Leftovers of {Program.Name}: {list.Count}");
        return list;
    }
}

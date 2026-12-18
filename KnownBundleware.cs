using System.Text.RegularExpressions;

namespace UpRoot.Services;

/// <summary>How a known program usually ends up on a PC without the user asking for it.</summary>
public enum BundleTier
{
    /// <summary>A real, legitimate product that is often pushed as an "offer" inside other installers
    /// (antivirus trials, browsers). Not harmful — just often unwanted.</summary>
    Offer,

    /// <summary>Potentially unwanted program (PUP): adware, "optimizers", search hijackers, fake cleaners.</summary>
    Pup
}

public sealed record BundlewareInfo(string Vendor, BundleTier Tier);

/// <summary>
/// Programs that are well known for arriving together with other software (pure logic, unit-tested).
/// Matching is done on the program's display name (and publisher for a few short names), never on vague words.
/// </summary>
public static class KnownBundleware
{
    private sealed record Rule(Regex Name, Regex? Publisher, string Vendor, BundleTier Tier);

    private static Rule R(string name, string vendor, BundleTier tier, string? publisher = null) =>
        new(new Regex(name, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            publisher == null ? null : new Regex(publisher, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            vendor, tier);

    private static readonly Rule[] Rules =
    {
        // ── Offers: legitimate products bundled as "recommended" extras ──
        R(@"^avast\b", "Avast", BundleTier.Offer),
        R(@"^avg\b", "AVG", BundleTier.Offer, publisher: @"\bavg\b|avast|gen digital"),
        R(@"^avira\b", "Avira", BundleTier.Offer),
        R(@"^norton\b", "Norton", BundleTier.Offer),
        R(@"^mcafee\b", "McAfee", BundleTier.Offer),
        R(@"^ccleaner\b", "CCleaner", BundleTier.Offer),
        R(@"^opera(\s+gx)?(\s+stable|\s+browser)?(\s+[\d.]+)?$", "Opera", BundleTier.Offer),
        R(@"^yandex\b", "Yandex", BundleTier.Offer),
        R(@"^(bing\s+bar|ask\s+toolbar)\b", "Toolbar", BundleTier.Offer),
        R(@"^(totalav|total\s+av)\b", "TotalAV", BundleTier.Offer),

        // ── Potentially unwanted programs ──
        R(@"^web\s*companion\b", "Adaware Web Companion", BundleTier.Pup),
        R(@"^bytefence\b", "ByteFence", BundleTier.Pup),
        R(@"^(segurazo|santivirus)\b", "Segurazo", BundleTier.Pup),
        R(@"^rav\s+(antivirus|endpoint)", "RAV", BundleTier.Pup),
        R(@"^wave\s*browser\b", "Wave Browser", BundleTier.Pup),
        R(@"^onelaunch\b", "OneLaunch", BundleTier.Pup),
        R(@"^shift\s*browser\b", "Shift", BundleTier.Pup),
        R(@"^(360\s+total\s+security|360\s+safe)\b", "Qihoo 360", BundleTier.Pup),
        R(@"^baidu\b", "Baidu", BundleTier.Pup),
        R(@"^driver\s*(support|booster|easy|updater|reviver)\b", "Driver updater", BundleTier.Pup),
        R(@"^(advanced\s+systemcare|iobit\s+(advanced|malware))\b", "IObit", BundleTier.Pup),
        R(@"^(reimage|restoro|fortect)\b", "Restoro / Reimage", BundleTier.Pup),
        R(@"^(pc\s+accelerate|pc\s+optimizer\s+pro|mypc\s+backup|speedupmypc|winzip\s+(driver|system))\b", "PC optimizer", BundleTier.Pup),
        R(@"^(conduit|mindspark|webdiscover|search\s+protect|searchbar)\b", "Search toolbar", BundleTier.Pup),
        R(@"^hola\b", "Hola", BundleTier.Pup),
        R(@"^(pc\s+app\s+store|app\s+gallery\s+store)\b", "App store adware", BundleTier.Pup),
    };

    public static BundlewareInfo? Match(string name, string publisher)
    {
        var n = (name ?? "").Trim();
        var pub = publisher ?? "";
        if (n.Length == 0) return null;
        foreach (var r in Rules)
        {
            if (!r.Name.IsMatch(n)) continue;
            if (r.Publisher != null && !r.Publisher.IsMatch(pub)) continue;
            return new BundlewareInfo(r.Vendor, r.Tier);
        }
        return null;
    }
}

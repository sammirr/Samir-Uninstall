namespace UpRoot.Services;

/// <summary>A colour without any WPF type (so the theme logic can be unit-tested anywhere).</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static Rgb Hex(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length != 6) throw new FormatException("Colour must be #RRGGBB: " + hex);
        return new Rgb(Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..], 16));
    }

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>One colour theme: the seven colours a user can see differ; everything else is derived.</summary>
public sealed record ThemeDef(string Id, string Name,
    Rgb Bg, Rgb Sidebar, Rgb Panel, Rgb Brand, Rgb BrandSoft, Rgb Text, Rgb Muted)
{
    /// <summary>Exact values for keys that must not be derived (the original Graphite Mint look).</summary>
    public IReadOnlyDictionary<string, Rgb>? Exact { get; init; }
}

/// <summary>
/// Theme colours: the 12 built-in themes, the derived colours of every resource key,
/// the Windows accent colour, and the hue shift that re-colours the logo.
/// Pure (no WPF) — unit-tested.
/// </summary>
public static class ThemeMath
{
    public const string DefaultId = "graphite-mint";

    /// <summary>Resource keys the theme sets (DangerBrush, SuccessBrush and WarnBrush keep their meaning in every theme).</summary>
    public static readonly string[] Keys =
    {
        "BgBrush", "SidebarBrush", "PanelBrush", "RowBrush", "RowAltBrush", "BorderBrush", "TextBrush", "MutedBrush",
        "AccentBrush", "OnAccentBrush", "BrandBrush", "BrandSoftBrush",
        "SideHoverBrush", "SideActiveTextBrush", "SideGroupBrush", "MenuBrush", "MenuBorderBrush",
        "ButtonBrush", "HeaderBrush", "SelectedRowBrush", "TitleBrush", "CreditBrush", "SplashBorderBrush", "SoftTextBrush"
    };

    private static ThemeDef T(string id, string name, string bg, string sd, string pn, string ac, string acs, string tx, string mu) =>
        new(id, name, Rgb.Hex(bg), Rgb.Hex(sd), Rgb.Hex(pn), Rgb.Hex(ac), Rgb.Hex(acs), Rgb.Hex(tx), Rgb.Hex(mu));

    public static readonly IReadOnlyList<ThemeDef> Themes = new List<ThemeDef>
    {
        // The look of 1.9 – 2.5, value for value
        T(DefaultId, "Graphite Mint", "#101415", "#161D1E", "#171D1E", "#5DCAA5", "#163A32", "#E6ECEA", "#93A3A0") with
        {
            Exact = new Dictionary<string, Rgb>
            {
                ["RowBrush"] = Rgb.Hex("#1A2122"), ["RowAltBrush"] = Rgb.Hex("#1E2627"), ["BorderBrush"] = Rgb.Hex("#2A3436"),
                ["AccentBrush"] = Rgb.Hex("#1D9E75"), ["OnAccentBrush"] = Rgb.Hex("#FFFFFF"),
                ["SideHoverBrush"] = Rgb.Hex("#1A2324"), ["SideActiveTextBrush"] = Rgb.Hex("#E1F5EE"),
                ["SideGroupBrush"] = Rgb.Hex("#5F7A74"), ["MenuBrush"] = Rgb.Hex("#1A2223"), ["MenuBorderBrush"] = Rgb.Hex("#2E3A3B"),
                ["ButtonBrush"] = Rgb.Hex("#243032"), ["HeaderBrush"] = Rgb.Hex("#151B1C"), ["SelectedRowBrush"] = Rgb.Hex("#1D4A3F"),
                ["TitleBrush"] = Rgb.Hex("#EAF7F2"), ["CreditBrush"] = Rgb.Hex("#4E7A70"), ["SplashBorderBrush"] = Rgb.Hex("#1F3330"),
                ["SoftTextBrush"] = Rgb.Hex("#CFF5E8")
            }
        },
        T("midnight-indigo", "Midnight Indigo", "#10121C", "#0B0D16", "#171A28", "#8E87F0", "#26214F", "#E7E8F3", "#8A8FAE"),
        T("obsidian-amber", "Obsidian Amber", "#121110", "#0D0C0B", "#1A1816", "#E0A050", "#3B2A14", "#EDE7DF", "#998F83"),
        T("slate-ice", "Slate Ice", "#0F1418", "#0B0F13", "#161D23", "#5CC8E8", "#133542", "#E4EDF2", "#8798A4"),
        T("carbon-crimson", "Carbon Crimson", "#0F0F10", "#0A0A0B", "#17171A", "#E2555F", "#3D1519", "#EDEDEF", "#909098"),
        T("forest-moss", "Forest Moss", "#111410", "#0C0F0B", "#181C16", "#A9C47F", "#2A3520", "#E8ECE2", "#8F9885"),
        T("royal-plum", "Royal Plum", "#141017", "#0E0B11", "#1C1720", "#C784D6", "#3A2142", "#EEE6F0", "#988C9F"),
        T("ocean-teal", "Ocean Teal", "#0D1516", "#091011", "#141E20", "#3FB8AF", "#12373A", "#E2EFEF", "#859D9F"),
        T("desert-sand", "Desert Sand", "#14120F", "#0F0D0B", "#1C1915", "#D4B483", "#3A3021", "#EFE9DE", "#99907F"),
        T("steel-blue", "Steel Blue", "#0F1217", "#0A0D11", "#161B22", "#6E9EEB", "#1A2D4D", "#E4EAF3", "#8893A3"),
        T("mono-pro", "Mono Pro", "#0E0E0E", "#090909", "#161616", "#F2F2F2", "#2A2A2A", "#E9E9E9", "#898989"),
        T("neon-lime", "Neon Lime", "#0E100C", "#0A0B08", "#161913", "#B8E04A", "#2E3A14", "#EAF0DE", "#909882"),
    };

    public static ThemeDef Find(string? id) =>
        Themes.FirstOrDefault(t => t.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase)) ?? Themes[0];

    // ───────────────────────── Colour maths ─────────────────────────

    public static Rgb Mix(Rgb a, Rgb b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        byte L(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return new Rgb(L(a.R, b.R), L(a.G, b.G), L(a.B, b.B));
    }

    /// <summary>Relative luminance (WCAG), 0 = black, 1 = white.</summary>
    public static double Luminance(Rgb c)
    {
        static double Ch(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
    }

    public static double Contrast(Rgb a, Rgb b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// <summary>Text colour for a filled button: whichever of near-black / white reads better on it.</summary>
    public static Rgb OnFill(Rgb fill)
    {
        var dark = new Rgb(0x10, 0x10, 0x10);
        var white = new Rgb(0xFF, 0xFF, 0xFF);
        return Contrast(fill, white) >= Contrast(fill, dark) ? white : dark;
    }

    /// <summary>Every resource colour of a theme; with <paramref name="accent"/> the brand colour is replaced (Windows accent).</summary>
    public static Dictionary<string, Rgb> Build(ThemeDef t, Rgb? accent = null)
    {
        var brand = accent.HasValue ? Readable(accent.Value, t.Bg) : t.Brand;
        var soft = accent.HasValue ? Mix(t.Bg, brand, 0.22) : t.BrandSoft;
        var muted = t.Muted;

        var c = new Dictionary<string, Rgb>
        {
            ["BgBrush"] = t.Bg,
            ["SidebarBrush"] = t.Sidebar,
            ["PanelBrush"] = t.Panel,
            ["RowBrush"] = Mix(t.Panel, t.Text, 0.015),
            ["RowAltBrush"] = Mix(t.Panel, t.Text, 0.04),
            ["BorderBrush"] = Mix(t.Panel, t.Text, 0.11),
            ["TextBrush"] = t.Text,
            ["MutedBrush"] = muted,
            ["AccentBrush"] = Mix(brand, t.Bg, 0.35),
            ["BrandBrush"] = brand,
            ["BrandSoftBrush"] = soft,
            ["SideHoverBrush"] = Mix(t.Bg, t.Text, 0.05),
            ["SideActiveTextBrush"] = Mix(t.Text, brand, 0.2),
            ["SideGroupBrush"] = Mix(muted, t.Bg, 0.35),
            ["MenuBrush"] = Mix(t.Panel, t.Text, 0.02),
            ["MenuBorderBrush"] = Mix(t.Panel, t.Text, 0.14),
            ["ButtonBrush"] = Mix(t.Panel, t.Text, 0.07),
            ["HeaderBrush"] = Mix(t.Bg, t.Panel, 0.5),
            ["SelectedRowBrush"] = Mix(soft, brand, 0.15),
            ["TitleBrush"] = Mix(t.Text, brand, 0.1),
            ["CreditBrush"] = Mix(muted, t.Bg, 0.4),
            ["SplashBorderBrush"] = Mix(t.Bg, brand, 0.12),
            ["SoftTextBrush"] = Mix(t.Text, brand, 0.3),
        };
        c["OnAccentBrush"] = OnFill(c["AccentBrush"]);

        // The original theme keeps its exact values (unless the Windows accent replaces its colour)
        if (t.Exact != null && !accent.HasValue)
            foreach (var (k, v) in t.Exact) c[k] = v;
        return c;
    }

    /// <summary>Lightens an accent until it stands out on the background (Windows accents are often dark blue).</summary>
    public static Rgb Readable(Rgb accent, Rgb bg)
    {
        var c = accent;
        var white = new Rgb(0xFF, 0xFF, 0xFF);
        for (int i = 0; i < 20 && Contrast(c, bg) < 4.5; i++) c = Mix(c, white, 0.12);
        return c;
    }

    /// <summary>Windows stores the accent in DWM\AccentColor as 0xAABBGGRR.</summary>
    public static Rgb FromAbgr(uint abgr) => new((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));

    // ───────────────────────── Logo re-colouring ─────────────────────────

    private static (double h, double s, double l) ToHsl(double r, double g, double b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, d = max - min;
        if (d < 1e-9) return (0, 0, l);
        double s = d / (1 - Math.Abs(2 * l - 1));
        double h = max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, s, l);
    }

    private static (double r, double g, double b) FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x)
        };
        return (r + m, g + m, b + m);
    }

    /// <summary>The mint of the artwork (#5DCAA5).</summary>
    private static readonly (double h, double s, double l) Mint = ToHsl(0x5D / 255.0, 0xCA / 255.0, 0xA5 / 255.0);

    /// <summary>True for the artwork's mint family (the bin outline, its glow, the dark mint fill).</summary>
    public static bool IsMint(byte r, byte g, byte b)
    {
        var (h, s, l) = ToHsl(r / 255.0, g / 255.0, b / 255.0);
        return s > 0.15 && l > 0.06 && l < 0.97 && h >= 135 && h <= 190;
    }

    /// <summary>
    /// Re-colours the mint parts of a BGRA image to <paramref name="target"/> (hue, saturation and brightness follow it);
    /// every other colour (the folders, white sparkles, transparency) stays as it is.
    /// </summary>
    public static byte[] RecolorBgra(byte[] bgra, Rgb target)
    {
        var (th, ts, tl) = ToHsl(target.R / 255.0, target.G / 255.0, target.B / 255.0);
        var outp = (byte[])bgra.Clone();
        for (int i = 0; i + 3 < outp.Length; i += 4)
        {
            byte b = outp[i], g = outp[i + 1], r = outp[i + 2], a = outp[i + 3];
            if (a == 0 || !IsMint(r, g, b)) continue;
            var (_, s, l) = ToHsl(r / 255.0, g / 255.0, b / 255.0);
            double ns = Math.Clamp(s * (ts / Mint.s), 0, 1);
            double nl = Math.Clamp(l + (tl - Mint.l) * (l / Mint.l), 0.02, 0.98);
            var (nr, ng, nb) = FromHsl(th, ns, nl);
            outp[i] = (byte)Math.Round(Math.Clamp(nb, 0, 1) * 255);
            outp[i + 1] = (byte)Math.Round(Math.Clamp(ng, 0, 1) * 255);
            outp[i + 2] = (byte)Math.Round(Math.Clamp(nr, 0, 1) * 255);
        }
        return outp;
    }
}

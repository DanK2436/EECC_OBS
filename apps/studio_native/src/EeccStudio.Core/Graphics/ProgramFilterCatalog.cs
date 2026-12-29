namespace EeccStudio.Core.Graphics;

/// <summary>Réglages d'un filtre de l'image du programme. Tout à zéro = image intacte.</summary>
public sealed record ProgramFilterLook
{
    /// <summary>Exposition en diaphragmes.</summary>
    public double Exposure { get; init; }
    public double Contrast { get; init; }
    public double Shadows { get; init; }
    public double Highlights { get; init; }
    /// <summary>Noirs relevés (rendu mat).</summary>
    public double Fade { get; init; }
    /// <summary>-1 = gris, +1 = saturation doublée.</summary>
    public double Saturation { get; init; }
    /// <summary>Positif = plus chaud.</summary>
    public double Temperature { get; init; }
    /// <summary>Positif = vers le magenta, négatif = vers le vert.</summary>
    public double Tint { get; init; }
    /// <summary>0 à 1 : passage au noir et blanc.</summary>
    public double Mono { get; init; }
    public double Vignette { get; init; }
    public string DarkColor { get; init; } = "#808080";
    public double DarkAmount { get; init; }
    public string LightColor { get; init; } = "#808080";
    public double LightAmount { get; init; }
    public double MixRed { get; init; } = 0.21;
    public double MixGreen { get; init; } = 0.72;
    public double MixBlue { get; init; } = 0.07;

    /// <summary>Dose le filtre entre l'image d'origine (0) et le réglage complet (1).</summary>
    public ProgramFilterLook Blend(double amount)
    {
        var k = Math.Clamp(amount, 0, 1);
        return Scale(k) with { Mono = Mono * k };
    }

    /// <summary>Multiplie la force des réglages ; un noir et blanc reste noir et blanc.</summary>
    public ProgramFilterLook Scale(double k) => this with
    {
        Exposure = Exposure * k,
        Contrast = Contrast * k,
        Shadows = Shadows * k,
        Highlights = Highlights * k,
        Fade = Fade * k,
        Saturation = Math.Max(-1, Saturation * k),
        Temperature = Temperature * k,
        Tint = Tint * k,
        Mono = Mono >= 0.99 ? 1 : Math.Min(1, Mono * k),
        Vignette = Math.Min(0.9, Vignette * k),
        DarkAmount = Math.Min(1, DarkAmount * k),
        LightAmount = Math.Min(1, LightAmount * k),
    };
}

public sealed record ProgramFilter(string Id, string Name, string Category, bool IsPro, ProgramFilterLook Look);

/// <summary>
/// Filtres de la sortie programme : 74 ambiances, chacune en 8 variantes.
/// </summary>
public static class ProgramFilterCatalog
{
    public const string Natural = "Naturel";
    public const string Church = "Église et scène";
    public const string Cinema = "Cinéma";
    public const string Warm = "Chaud";
    public const string Cold = "Froid";
    public const string BlackAndWhite = "Noir et blanc";
    public const string Retro = "Sépia et rétro";
    public const string Pastel = "Pastel";
    public const string Vivid = "Vif";
    public const string Duotone = "Teintes";

    private static readonly (string Slug, string Label, Func<ProgramFilterLook, ProgramFilterLook> Apply)[] Variants =
    [
        ("", "", look => look),
        ("leger", "léger", look => look.Scale(0.5) with { Contrast = look.Contrast * 0.5 - 0.06 }),
        ("intense", "intense", look =>
        {
            var strong = look.Scale(1.35);
            return strong with
            {
                Contrast = strong.Contrast + 0.12,
                Saturation = strong.Mono >= 0.99 ? strong.Saturation : strong.Saturation + 0.08,
            };
        }),
        ("lumineux", "lumineux", look => look with { Exposure = look.Exposure + 0.22, Shadows = look.Shadows + 0.10 }),
        ("profond", "profond", look => look with
        {
            Exposure = look.Exposure - 0.16,
            Contrast = look.Contrast + 0.10,
            Shadows = look.Shadows - 0.12,
        }),
        ("contraste", "contrasté", look => look with { Contrast = look.Contrast + 0.24 }),
        ("mat", "mat", look => look with { Fade = look.Fade + 0.09, Contrast = look.Contrast - 0.10 }),
        ("vignette", "vignetté", look => look with { Vignette = Math.Min(0.9, look.Vignette + 0.45) }),
    ];

    private static readonly Dictionary<string, ProgramFilter> ById;

    static ProgramFilterCatalog()
    {
        All = Build();
        ById = All.ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);
        Categories = All.Select(f => f.Category).Distinct().ToList();
    }

    public static IReadOnlyList<ProgramFilter> All { get; }

    public static IReadOnlyList<string> Categories { get; }

    public static ProgramFilter? Find(string? id) =>
        !string.IsNullOrWhiteSpace(id) && ById.TryGetValue(id, out var filter) ? filter : null;

    private static List<ProgramFilter> Build()
    {
        var filters = new List<ProgramFilter>();

        void Add(string category, string slug, string name, ProgramFilterLook look, bool pro = false)
        {
            foreach (var variant in Variants)
            {
                var id = variant.Slug.Length == 0 ? $"flt_{slug}" : $"flt_{slug}_{variant.Slug}";
                var label = variant.Label.Length == 0 ? name : $"{name} · {variant.Label}";
                filters.Add(new ProgramFilter(id, label, category, pro && variant.Slug.Length == 0, variant.Apply(look)));
            }
        }

        // Naturel
        Add(Natural, "clarte", "Clarté", L(con: .10, sat: .06, shad: .08), pro: true);
        Add(Natural, "eclat", "Éclat", L(exp: .10, con: .12, sat: .12, high: .08), pro: true);
        Add(Natural, "douceur", "Douceur", L(con: -.10, shad: .12, high: -.10, sat: -.04));
        Add(Natural, "equilibre", "Équilibre", L(shad: .14, high: -.16, con: .05), pro: true);
        Add(Natural, "nettete", "Netteté", L(con: .24, sat: .04, shad: -.05));
        Add(Natural, "jour", "Lumière du jour", L(temp: -.06, exp: .08, sat: .08, high: .06));
        Add(Natural, "peau", "Peau naturelle", L(temp: .08, tint: .04, sat: -.04, shad: .08, high: -.06), pro: true);
        Add(Natural, "hd_douce", "Détail doux", L(con: .14, high: -.20, shad: .18, sat: .10));

        // Église et scène
        Add(Church, "corrige_jaune", "Éclairage jaune corrigé", L(temp: -.35, tint: .05, sat: .02), pro: true);
        Add(Church, "corrige_orange", "Éclairage orange corrigé", L(temp: -.55, tint: .08), pro: true);
        Add(Church, "corrige_neon", "Néons verts corrigés", L(tint: .35, temp: .05), pro: true);
        Add(Church, "corrige_bleu", "Projecteurs bleus corrigés", L(temp: .40, tint: -.05), pro: true);
        Add(Church, "contre_jour", "Contre-jour", L(shad: .45, high: -.25, exp: .12, con: -.04), pro: true);
        Add(Church, "salle_sombre", "Salle sombre", L(exp: .45, shad: .30, high: -.12, con: .08), pro: true);
        Add(Church, "estrade", "Estrade trop claire", L(exp: -.25, high: -.35, con: .14), pro: true);
        Add(Church, "louange", "Louange", L(con: .16, sat: .18, temp: .10, vig: .22, light: "#FFC870", lightAmt: .18), pro: true);

        // Cinéma
        Add(Cinema, "sarcelle_orange", "Sarcelle et orange",
            L(con: .18, sat: .05, dark: "#0A6E7A", darkAmt: .45, light: "#FF9C4A", lightAmt: .36), pro: true);
        Add(Cinema, "grand_ecran", "Grand écran", L(con: .22, sat: -.10, vig: .30, temp: .05), pro: true);
        Add(Cinema, "drame", "Drame", L(con: .30, sat: -.25, exp: -.08, vig: .35, dark: "#203060", darkAmt: .30));
        Add(Cinema, "epopee", "Épopée",
            L(con: .20, sat: .12, temp: .18, light: "#FFC066", lightAmt: .26, dark: "#2A1D4A", darkAmt: .24));
        Add(Cinema, "documentaire", "Documentaire", L(con: .08, sat: -.18, fade: .04, temp: -.05));
        Add(Cinema, "argentique", "Argentique 35 mm",
            L(fade: .07, con: .10, sat: -.08, light: "#FFE2B0", lightAmt: .22, dark: "#1F4038", darkAmt: .22));
        Add(Cinema, "sans_blanchiment", "Sans blanchiment", L(sat: -.45, con: .36, high: .10));
        Add(Cinema, "nuit_americaine", "Nuit américaine",
            L(exp: -.35, temp: -.45, sat: -.20, con: .12, dark: "#102050", darkAmt: .36));

        // Chaud
        Add(Warm, "dore", "Doré", L(temp: .25, sat: .08, light: "#FFCF6B", lightAmt: .32), pro: true);
        Add(Warm, "ambre", "Ambre", L(temp: .40, sat: .04, con: .06, dark: "#5A2E00", darkAmt: .22));
        Add(Warm, "couchant", "Coucher de soleil",
            L(temp: .32, tint: .10, sat: .14, light: "#FF8A50", lightAmt: .32, dark: "#4B1E5E", darkAmt: .24));
        Add(Warm, "miel", "Miel", L(temp: .18, exp: .08, fade: .03, light: "#FFD98A", lightAmt: .30), pro: true);
        Add(Warm, "terre_cuite", "Terre cuite", L(temp: .28, sat: -.06, con: .12, dark: "#4A1C10", darkAmt: .34));
        Add(Warm, "cuivre", "Cuivre", L(temp: .22, con: .18, sat: -.15, light: "#E8966A", lightAmt: .34));
        Add(Warm, "automne", "Automne",
            L(temp: .20, sat: .10, tint: .06, dark: "#3B2A06", darkAmt: .30, light: "#F2A43A", lightAmt: .24));
        Add(Warm, "aube", "Aube", L(temp: .12, tint: .14, exp: .10, fade: .05, light: "#FFC2B0", lightAmt: .28));

        // Froid
        Add(Cold, "arctique", "Arctique", L(temp: -.35, exp: .10, sat: -.10, light: "#CFE8FF", lightAmt: .30));
        Add(Cold, "acier", "Acier", L(temp: -.22, sat: -.30, con: .18));
        Add(Cold, "bleu_nuit", "Bleu nuit", L(temp: -.40, exp: -.14, con: .10, dark: "#14246B", darkAmt: .42));
        Add(Cold, "menthe", "Menthe", L(tint: -.20, temp: -.10, exp: .06, light: "#BFF5DD", lightAmt: .28));
        Add(Cold, "ocean", "Océan", L(temp: -.25, sat: .10, dark: "#00455E", darkAmt: .42), pro: true);
        Add(Cold, "glacier", "Glacier", L(temp: -.28, exp: .14, con: -.06, fade: .05, sat: -.15));
        Add(Cold, "crepuscule", "Crépuscule",
            L(temp: -.18, tint: .18, dark: "#2C1F66", darkAmt: .40, light: "#C9A7FF", lightAmt: .20));
        Add(Cold, "ardoise", "Ardoise", L(temp: -.14, sat: -.45, con: .14, fade: .04));

        // Noir et blanc
        Add(BlackAndWhite, "nb_classique", "Classique", L(mono: 1, con: .08), pro: true);
        Add(BlackAndWhite, "nb_contraste", "Contraste fort", L(mono: 1, con: .36, shad: -.08), pro: true);
        Add(BlackAndWhite, "nb_velours", "Velours", L(mono: 1, con: -.06, shad: .16, high: -.12, fade: .02));
        Add(BlackAndWhite, "nb_argent", "Argent", L(mono: 1, exp: .10, con: .16, light: "#DCE6F0", lightAmt: .18));
        Add(BlackAndWhite, "nb_charbon", "Charbon", L(mono: 1, exp: -.18, con: .30, vig: .30));
        Add(BlackAndWhite, "nb_journal", "Journal", L(mono: 1, con: .22, fade: .10, exp: .06));
        Add(BlackAndWhite, "nb_rouge", "Filtre rouge", L(mono: 1, con: .18, mix: (.60, .35, .05)));
        Add(BlackAndWhite, "nb_vert", "Filtre vert", L(mono: 1, con: .12, mix: (.12, .80, .08)));

        // Sépia et rétro
        Add(Retro, "sepia", "Sépia",
            L(mono: 1, dark: "#5A3A1A", darkAmt: .80, light: "#E8C28A", lightAmt: .80), pro: true);
        Add(Retro, "annees_70", "Années 70", L(fade: .08, temp: .22, sat: -.08, tint: .06, dark: "#3A2A00", darkAmt: .28));
        Add(Retro, "annees_90", "Années 90", L(fade: .06, sat: .10, tint: -.10, con: .08, light: "#E8FFF0", lightAmt: .20));
        Add(Retro, "instantane", "Instantané",
            L(fade: .12, exp: .10, con: -.10, temp: .08, vig: .18, light: "#FFF0C8", lightAmt: .28));
        Add(Retro, "carte_postale", "Carte postale", L(sat: .22, con: .12, temp: .10, fade: .05, vig: .20));
        Add(Retro, "chrome", "Chrome",
            L(sat: -.12, con: .24, dark: "#00323C", darkAmt: .30, light: "#FFE0C0", lightAmt: .20));
        Add(Retro, "vieux_film", "Vieux film",
            L(mono: .85, fade: .10, vig: .55, con: .10, light: "#E6CF9E", lightAmt: .50), pro: true);
        Add(Retro, "delave", "Délavé", L(fade: .16, sat: -.30, con: -.14, exp: .06));

        // Pastel
        Add(Pastel, "rose_poudre", "Rose poudré",
            L(exp: .14, con: -.16, fade: .08, tint: .14, light: "#FFD6E4", lightAmt: .34));
        Add(Pastel, "lavande", "Lavande",
            L(exp: .10, con: -.14, fade: .09, light: "#E2D4FF", lightAmt: .34, dark: "#3C2E6E", darkAmt: .22));
        Add(Pastel, "peche", "Pêche", L(exp: .12, con: -.14, fade: .08, temp: .14, light: "#FFD3B5", lightAmt: .34));
        Add(Pastel, "ciel", "Ciel", L(exp: .12, con: -.12, fade: .07, temp: -.14, light: "#CDE9FF", lightAmt: .34));
        Add(Pastel, "sauge", "Sauge",
            L(exp: .08, con: -.12, fade: .09, tint: -.14, sat: -.14, light: "#DCEFD6", lightAmt: .30));
        Add(Pastel, "creme", "Crème",
            L(exp: .14, con: -.18, fade: .11, temp: .10, sat: -.08, light: "#FFF2D0", lightAmt: .36));

        // Vif
        Add(Vivid, "pop", "Pop", L(sat: .40, con: .18), pro: true);
        Add(Vivid, "tropical", "Tropical", L(sat: .34, temp: .08, tint: -.08, con: .10, dark: "#005060", darkAmt: .24));
        Add(Vivid, "arc_en_ciel", "Arc-en-ciel", L(sat: .55, con: .06));
        Add(Vivid, "neon", "Néon",
            L(sat: .45, con: .22, dark: "#3A0070", darkAmt: .34, light: "#30F0FF", lightAmt: .18));
        Add(Vivid, "fete", "Fête", L(sat: .30, exp: .10, tint: .10, con: .10, light: "#FFB0E0", lightAmt: .22));
        Add(Vivid, "ete", "Été", L(sat: .24, exp: .12, temp: .16, high: -.06, shad: .10), pro: true);

        // Teintes (deux couleurs sur une image en noir et blanc)
        Add(Duotone, "duo_rouge", "Rouge royal",
            L(mono: 1, dark: "#5A0010", darkAmt: .90, light: "#FFB0A0", lightAmt: .80));
        Add(Duotone, "duo_bleu", "Bleu roi", L(mono: 1, dark: "#001A66", darkAmt: .90, light: "#A8C8FF", lightAmt: .80));
        Add(Duotone, "duo_emeraude", "Émeraude",
            L(mono: 1, dark: "#00422E", darkAmt: .90, light: "#B8F5D0", lightAmt: .80));
        Add(Duotone, "duo_pourpre", "Pourpre",
            L(mono: 1, dark: "#34005C", darkAmt: .90, light: "#E8BFFF", lightAmt: .80));
        Add(Duotone, "duo_or", "Or", L(mono: 1, dark: "#3A2600", darkAmt: .90, light: "#FFD870", lightAmt: .90));
        Add(Duotone, "duo_turquoise", "Turquoise",
            L(mono: 1, dark: "#00363F", darkAmt: .90, light: "#9EF2F0", lightAmt: .85));

        return filters;
    }

    private static ProgramFilterLook L(double exp = 0, double con = 0, double shad = 0, double high = 0,
        double fade = 0, double sat = 0, double temp = 0, double tint = 0, double mono = 0, double vig = 0,
        string dark = "#808080", double darkAmt = 0, string light = "#808080", double lightAmt = 0,
        (double Red, double Green, double Blue)? mix = null)
    {
        var (red, green, blue) = mix ?? (0.21, 0.72, 0.07);
        return new ProgramFilterLook
        {
            Exposure = exp,
            Contrast = con,
            Shadows = shad,
            Highlights = high,
            Fade = fade,
            Saturation = sat,
            Temperature = temp,
            Tint = tint,
            Mono = mono,
            Vignette = vig,
            DarkColor = dark,
            DarkAmount = darkAmt,
            LightColor = light,
            LightAmount = lightAmt,
            MixRed = red,
            MixGreen = green,
            MixBlue = blue,
        };
    }
}

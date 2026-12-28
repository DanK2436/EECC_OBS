using System;
using System.Collections.Generic;
using System.Linq;

namespace EeccStudio.Core.Models
{
    /// <summary>Bande d'accent dessinée sur un bord de l'habillage.</summary>
    public enum AccentBarSide
    {
        None,
        Left,
        Right,
        Top,
        Bottom,
        TopBottom,
    }

    /// <summary>Ombre de l'habillage.</summary>
    public enum OverlayShadow
    {
        None,
        Soft,
        Glow,
        Hard,
    }

    /// <summary>
    /// Style d'habillage. Les paramètres d'apparence (dégradé, bordure, bande d'accent,
    /// ombre, typographie) sont lus à l'identique par l'aperçu et par l'antenne.
    /// </summary>
    public sealed record GraphicStylePreset(
        string Id,
        string Name,
        string Category,
        string BgStartHex,
        string BgEndHex,
        string BorderHex,
        string TextHex,
        string AccentHex,
        string FontFamily,
        GraphicTextStyle BaseStyle,
        bool HasGlow,
        double GlassOpacity)
    {
        public bool IsPro { get; init; }
        public string Family { get; init; } = "";
        public string FamilyLabel { get; init; } = "";
        public string PaletteName { get; init; } = "";
        /// <summary>Angle du dégradé de fond, en degrés (0 = gauche → droite, 90 = haut → bas).</summary>
        public double GradientAngle { get; init; }
        public bool NoBackground { get; init; }
        public double BorderWidth { get; init; }
        public AccentBarSide AccentBar { get; init; }
        public double AccentWidth { get; init; } = 4;
        public OverlayShadow Shadow { get; init; }
        public string SubTextHex { get; init; } = "#CBD5E1";
        public bool Bold { get; init; } = true;
        public bool Italic { get; init; }
        public bool Uppercase { get; init; }
        public bool CenterText { get; init; }
        public bool TextShadow { get; init; }
    }

    /// <summary>Animation d'entrée ; rejouée à l'envers, elle sert aussi de sortie.</summary>
    public sealed record GraphicMotionPreset(
        string Id,
        string Name,
        string Category,
        GraphicMotion BaseMotion,
        int DurationMs,
        string EasingKind,
        double ScaleFrom,
        double AngleDeg)
    {
        public bool IsPro { get; init; }
        /// <summary>Mouvement réel (voir OverlayMotion.Kinds).</summary>
        public string Kind { get; init; } = "fade";
    }

    /// <summary>Découpe d'habillage (voir OverlayGeometry.Kinds).</summary>
    public sealed record GraphicShapePreset(
        string Id,
        string Name,
        string Category,
        GraphicShape BaseShape,
        string GeometryKind,
        double CornerRadius,
        double SkewDeg)
    {
        public bool IsPro { get; init; }
    }

    public sealed record TickerTemplatePreset(
        string Id,
        string Name,
        string Category,
        string SampleText,
        string StylePresetId,
        string MotionPresetId,
        string ShapePresetId,
        double DefaultSpeed);

    /// <summary>
    /// Catalogue d'habillage EECC Studio.
    ///   - Sélection « Pro » : styles, animations et formes tous visuellement différents,
    ///     nommés clairement, aux couleurs EECC par défaut.
    ///   - Grand catalogue : les mêmes familles déclinées en couleurs, polices, courbes,
    ///     durées et proportions (500+ styles, 200+ animations, 100+ formes).
    /// </summary>
    public static class GraphicPresetCatalog
    {
        public const string EeccBlue = "#2089E6";

        public static IReadOnlyList<GraphicStylePreset> Styles { get; }
        public static IReadOnlyList<GraphicMotionPreset> Motions { get; }
        public static IReadOnlyList<GraphicShapePreset> Shapes { get; }
        public static IReadOnlyList<TickerTemplatePreset> TickerTemplates { get; }

        public static IEnumerable<GraphicStylePreset> ProStyles => Styles.Where(s => s.IsPro);
        public static IEnumerable<GraphicMotionPreset> ProMotions => Motions.Where(m => m.IsPro);
        public static IEnumerable<GraphicShapePreset> ProShapes => Shapes.Where(s => s.IsPro);

        private static readonly Dictionary<string, GraphicStylePreset> StyleById;
        private static readonly Dictionary<string, GraphicMotionPreset> MotionById;
        private static readonly Dictionary<string, GraphicShapePreset> ShapeById;

        static GraphicPresetCatalog()
        {
            Styles = BuildStyles();
            Motions = BuildMotions();
            Shapes = BuildShapes();
            TickerTemplates = BuildTickerTemplates(Styles, Motions, Shapes);

            StyleById = Styles.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            MotionById = Motions.GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            ShapeById = Shapes.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        }

        public static GraphicStylePreset FindStyle(string? id, GraphicTextStyle fallback) =>
            !string.IsNullOrWhiteSpace(id) && StyleById.TryGetValue(id, out var found)
                ? found
                : Styles.FirstOrDefault(s => s.IsPro && s.BaseStyle == fallback) ?? Styles[0];

        public static GraphicMotionPreset FindMotion(string? id, GraphicMotion fallback) =>
            !string.IsNullOrWhiteSpace(id) && MotionById.TryGetValue(id, out var found)
                ? found
                : Motions.FirstOrDefault(m => m.IsPro && m.BaseMotion == fallback) ?? Motions[0];

        public static GraphicShapePreset FindShape(string? id, GraphicShape fallback) =>
            !string.IsNullOrWhiteSpace(id) && ShapeById.TryGetValue(id, out var found)
                ? found
                : Shapes.FirstOrDefault(s => s.IsPro && s.BaseShape == fallback) ?? Shapes[0];

        /// <summary>Animation de sortie choisie, sinon le miroir de l'entrée.</summary>
        public static GraphicMotionPreset FindExitMotion(StudioSource source)
        {
            if (!string.IsNullOrWhiteSpace(source.ExitMotionPresetId) && MotionById.TryGetValue(source.ExitMotionPresetId, out var exit))
                return exit;
            var entry = FindMotion(source.MotionPresetId, source.Motion);
            // Une sortie reste brève, même après une longue entrée.
            return entry with { DurationMs = Math.Min(entry.DurationMs, 450) };
        }

        // ------------------------------------------------------------------
        // Styles
        // ------------------------------------------------------------------

        private sealed record Palette(string Name, string Dark, string Primary, string Accent, bool Light = false);

        private static readonly Palette[] Palettes =
        [
            new("Bleu EECC", "#0C192C", EeccBlue, "#38BDF8"),
            new("Bleu Nuit", "#0A1628", "#1E40AF", "#60A5FA"),
            new("Or Sacré", "#1A1405", "#B45309", "#FBBF24"),
            new("Émeraude", "#052E16", "#047857", "#34D399"),
            new("Pourpre Royal", "#2E1065", "#6D28D9", "#C084FC"),
            new("Rubis", "#450A0A", "#B91C1C", "#F87171"),
            new("Anthracite", "#0F172A", "#334155", "#CBD5E1"),
            new("Cyan", "#083344", "#0E7490", "#22D3EE"),
            new("Cuivre", "#27120B", "#9A3412", "#FB923C"),
            new("Onyx", "#09090B", "#27272A", EeccBlue),
            new("Indigo", "#1E1B4B", "#3730A3", "#818CF8"),
            new("Turquoise", "#042F2E", "#0F766E", "#2DD4BF"),
            new("Rose Louange", "#4C0519", "#BE123C", "#FB7185"),
            new("Blanc Studio", "#F8FAFC", "#E2E8F0", EeccBlue, Light: true),
            new("Ivoire", "#FFFBEB", "#FEF3C7", "#B45309", Light: true),
        ];

        private sealed record Family(
            string Id,
            string Label,
            string Category,
            GraphicTextStyle BaseStyle,
            string Font,
            string AltFont,
            string[] ProPalettes,
            Func<Palette, GraphicStylePreset, GraphicStylePreset> Apply);

        private static readonly Family[] Families =
        [
            new("broadcast", "Bandeau Broadcast", "Broadcast", GraphicTextStyle.LowerThird, "Segoe UI Semibold", "Bahnschrift",
                ["Bleu EECC", "Bleu Nuit", "Rubis", "Émeraude", "Anthracite"],
                (p, s) => s with
                {
                    BgStartHex = A(p.Dark, "F0"), BgEndHex = A(p.Primary, "E6"), GradientAngle = 0,
                    AccentBar = AccentBarSide.Left, AccentWidth = 6, Shadow = OverlayShadow.Soft,
                }),
            new("flash", "Flash Info", "Actualités", GraphicTextStyle.InfoRibbon, "Bahnschrift", "Arial Black",
                ["Bleu EECC", "Rubis", "Cuivre", "Pourpre Royal"],
                (p, s) => s with
                {
                    BgStartHex = A(p.Primary, "F5"), BgEndHex = A(p.Primary, "F5"),
                    AccentBar = AccentBarSide.Bottom, AccentWidth = 4, AccentHex = p.Dark,
                    Uppercase = true, Shadow = OverlayShadow.Hard,
                }),
            new("glass", "Verre Dépoli", "Glassmorphism", GraphicTextStyle.Glass, "Segoe UI", "Segoe UI Light",
                ["Bleu EECC", "Cyan", "Anthracite", "Pourpre Royal"],
                (p, s) => s with
                {
                    BgStartHex = "#40FFFFFF", BgEndHex = A(p.Primary, "33"), GradientAngle = 135,
                    BorderWidth = 1, BorderHex = "#80FFFFFF", Shadow = OverlayShadow.Soft, TextHex = "#FFFFFF",
                    SubTextHex = "#E2E8F0",
                }),
            new("neon", "Néon", "Moderne", GraphicTextStyle.NeonModern, "Bahnschrift", "Consolas",
                ["Bleu EECC", "Rose Louange", "Émeraude", "Pourpre Royal"],
                (p, s) => s with
                {
                    BgStartHex = "#EE07090E", BgEndHex = A(p.Dark, "EE"), BorderWidth = 2, BorderHex = p.Accent,
                    Shadow = OverlayShadow.Glow, TextHex = "#F0F9FF", SubTextHex = p.Accent,
                }),
            new("cinema", "Titre Cinéma", "Cinéma", GraphicTextStyle.Title, "Arial Black", "Cambria",
                ["Bleu EECC", "Or Sacré", "Anthracite", "Blanc Studio"],
                (p, s) => s with
                {
                    NoBackground = true, TextShadow = true, Uppercase = true, CenterText = true,
                    TextHex = p.Light ? "#FFFFFF" : "#FFFFFF", SubTextHex = p.Accent,
                }),
            new("verse", "Verset Solennel", "Culte & Bible", GraphicTextStyle.Verse, "Georgia", "Palatino Linotype",
                ["Or Sacré", "Bleu EECC", "Pourpre Royal", "Ivoire", "Bleu Nuit"],
                (p, s) => s with
                {
                    BgStartHex = A(p.Dark, "F0"), BgEndHex = A(p.Primary, p.Light ? "F0" : "66"), GradientAngle = 90,
                    AccentBar = AccentBarSide.TopBottom, AccentWidth = 2, Bold = false, Italic = true,
                    CenterText = true, Shadow = OverlayShadow.Soft, SubTextHex = p.Accent,
                }),
            new("minimal", "Minimaliste", "Éditorial", GraphicTextStyle.MinimalClean, "Segoe UI", "Segoe UI Light",
                ["Bleu EECC", "Anthracite", "Onyx", "Blanc Studio"],
                (p, s) => s with
                {
                    BgStartHex = A(p.Dark, "B8"), BgEndHex = A(p.Dark, "B8"),
                    AccentBar = AccentBarSide.Bottom, AccentWidth = 2, Bold = false,
                }),
            new("cartouche", "Cartouche EECC", "EECC Officiel", GraphicTextStyle.EeccCartouche, "Segoe UI Semibold", "Franklin Gothic Medium",
                ["Bleu EECC", "Bleu Nuit", "Turquoise", "Indigo"],
                (p, s) => s with
                {
                    BgStartHex = A(p.Primary, "F2"), BgEndHex = A(p.Primary, "F2"),
                    AccentBar = AccentBarSide.Bottom, AccentWidth = 5, AccentHex = p.Accent, Shadow = OverlayShadow.Soft,
                }),
            new("ribbon", "Ruban Info", "Actualités", GraphicTextStyle.InfoRibbon, "Calibri", "Segoe UI",
                ["Bleu EECC", "Rubis", "Anthracite", "Émeraude"],
                (p, s) => s with
                {
                    BgStartHex = A(p.Dark, "F2"), BgEndHex = A(p.Dark, "F2"),
                    AccentBar = AccentBarSide.Top, AccentWidth = 3,
                }),
            new("outline", "Contour", "Essentiels", GraphicTextStyle.Outline, "Bahnschrift", "Segoe UI",
                ["Bleu EECC", "Blanc Studio", "Or Sacré", "Cyan"],
                (p, s) => s with
                {
                    NoBackground = true, BorderWidth = 2, BorderHex = p.Light ? "#FFFFFF" : p.Accent, TextShadow = true,
                    TextHex = "#FFFFFF",
                }),
            new("diagonal", "Dégradé Diagonal", "Moderne", GraphicTextStyle.RoyalGradient, "Trebuchet MS", "Segoe UI Semibold",
                ["Bleu EECC", "Pourpre Royal", "Cuivre", "Turquoise", "Rose Louange"],
                (p, s) => s with
                {
                    BgStartHex = A(p.Primary, "F2"), BgEndHex = A(p.Dark, "F2"), GradientAngle = 45,
                    Shadow = OverlayShadow.Soft,
                }),
            new("card", "Carte Claire", "Éditorial", GraphicTextStyle.Classic, "Segoe UI", "Calibri",
                ["Bleu EECC", "Rubis", "Émeraude", "Or Sacré"],
                (p, s) => s with
                {
                    BgStartHex = "#F8FFFFFF", BgEndHex = "#F2F1F5F9", GradientAngle = 90, TextHex = "#0F172A",
                    SubTextHex = p.Light ? "#334155" : p.Primary, AccentBar = AccentBarSide.Left, AccentWidth = 6,
                    AccentHex = p.Light ? EeccBlue : p.Primary, Shadow = OverlayShadow.Soft,
                }),
            new("frame", "Double Cadre", "Cérémonie", GraphicTextStyle.Classic, "Franklin Gothic Medium", "Georgia",
                ["Bleu EECC", "Or Sacré", "Pourpre Royal"],
                (p, s) => s with
                {
                    BgStartHex = A(p.Dark, "E6"), BgEndHex = A(p.Dark, "E6"), BorderWidth = 3,
                    BorderHex = p.Light ? EeccBlue : p.Primary, AccentBar = AccentBarSide.TopBottom, AccentWidth = 1,
                }),
            new("flat", "Aplat Plein", "Essentiels", GraphicTextStyle.Classic, "Segoe UI Semibold", "Bahnschrift",
                ["Bleu EECC", "Anthracite", "Rubis", "Émeraude", "Cuivre"],
                (p, s) => s with
                {
                    BgStartHex = A(p.Primary, "FA"), BgEndHex = A(p.Primary, "FA"),
                }),
            new("spotlight", "Projecteur", "Cinéma", GraphicTextStyle.Title, "Cambria", "Georgia",
                ["Bleu EECC", "Onyx", "Or Sacré"],
                (p, s) => s with
                {
                    BgStartHex = A(p.Dark, "00"), BgEndHex = A(p.Dark, "F2"), GradientAngle = 90,
                    TextShadow = true, CenterText = true,
                }),
            new("editorial", "Éditorial", "Éditorial", GraphicTextStyle.Classic, "Georgia", "Cambria",
                ["Bleu EECC", "Bleu Nuit", "Rubis"],
                (p, s) => s with
                {
                    BgStartHex = "#FAFFFFFF", BgEndHex = "#FAFFFFFF", TextHex = "#111827",
                    SubTextHex = p.Light ? "#334155" : p.Primary, AccentBar = AccentBarSide.Left, AccentWidth = 3,
                    AccentHex = p.Light ? EeccBlue : p.Primary, Bold = false,
                }),
            new("sport", "Dynamique", "Jeunesse", GraphicTextStyle.LowerThird, "Impact", "Bahnschrift",
                ["Bleu EECC", "Cuivre", "Rubis", "Émeraude"],
                (p, s) => s with
                {
                    BgStartHex = A(p.Primary, "F5"), BgEndHex = A(p.Accent, "F5"), GradientAngle = 0,
                    Italic = true, Uppercase = true, Shadow = OverlayShadow.Hard, TextHex = "#FFFFFF",
                }),
            new("solemn", "Solennel", "Culte & Bible", GraphicTextStyle.Verse, "Palatino Linotype", "Georgia",
                ["Or Sacré", "Bleu EECC", "Ivoire"],
                (p, s) => s with
                {
                    BgStartHex = "#F2050505", BgEndHex = "#F2111111", BorderWidth = 1, BorderHex = p.Accent,
                    Uppercase = true, CenterText = true, Bold = false, SubTextHex = p.Accent,
                }),
        ];

        /// <summary>Couleur #RRGGBB avec une opacité #AA.</summary>
        private static string A(string hex, string alpha)
        {
            var h = hex.TrimStart('#');
            if (h.Length == 8)
                h = h[2..];
            return "#" + alpha + h;
        }

        private static GraphicStylePreset MakeStyle(Family f, Palette p, string font, string id, string name, bool pro)
        {
            var light = p.Light;
            var baseStyle = new GraphicStylePreset(
                Id: id,
                Name: name,
                Category: pro ? "★ Pro · " + f.Category : f.Category,
                BgStartHex: A(p.Dark, "EE"),
                BgEndHex: A(p.Primary, "EE"),
                BorderHex: p.Accent,
                TextHex: light ? "#0F172A" : "#FFFFFF",
                AccentHex: p.Accent,
                FontFamily: font,
                BaseStyle: f.BaseStyle,
                HasGlow: false,
                GlassOpacity: 1.0)
            {
                IsPro = pro,
                Family = f.Id,
                FamilyLabel = f.Label,
                PaletteName = p.Name,
                SubTextHex = light ? "#334155" : "#CBD5E1",
            };
            var styled = f.Apply(p, baseStyle);
            return styled with { HasGlow = styled.Shadow == OverlayShadow.Glow };
        }

        private static List<GraphicStylePreset> BuildStyles()
        {
            var list = new List<GraphicStylePreset>(700);
            var byName = Palettes.ToDictionary(p => p.Name);

            // Sélection Pro, aux couleurs EECC en premier.
            foreach (var f in Families)
            {
                foreach (var paletteName in f.ProPalettes)
                {
                    var p = byName[paletteName];
                    list.Add(MakeStyle(f, p, f.Font, $"pro_{f.Id}_{Slug(p.Name)}", $"{f.Label} — {p.Name}", pro: true));
                }
            }

            // Grand catalogue : chaque famille dans chaque couleur, avec deux polices.
            foreach (var f in Families)
            {
                foreach (var p in Palettes)
                {
                    list.Add(MakeStyle(f, p, f.Font, $"cat_{f.Id}_{Slug(p.Name)}", $"{f.Label} · {p.Name}", pro: false));
                    list.Add(MakeStyle(f, p, f.AltFont, $"cat_{f.Id}_{Slug(p.Name)}_alt", $"{f.Label} · {p.Name} · {f.AltFont}", pro: false));
                }
            }
            return list;
        }

        private static string Slug(string text)
        {
            var normalized = text.ToLowerInvariant()
                .Replace("é", "e").Replace("è", "e").Replace("ê", "e").Replace("ô", "o").Replace("î", "i")
                .Replace("à", "a").Replace("ç", "c");
            return new string(normalized.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
        }

        // ------------------------------------------------------------------
        // Animations
        // ------------------------------------------------------------------

        private static GraphicMotion LegacyMotion(string kind) => kind switch
        {
            "none" => GraphicMotion.Still,
            "fade" => GraphicMotion.Fade,
            "slide-left" => GraphicMotion.Slide,
            "slide-right" => GraphicMotion.SlideRight,
            "slide-up" or "rise" => GraphicMotion.SlideUp,
            "zoom-in" or "zoom-out" or "pop" => GraphicMotion.SoftZoom,
            "wipe-right" or "wipe-left" or "wipe-center" => GraphicMotion.CurtainReveal,
            "typewriter" => GraphicMotion.Type,
            _ => GraphicMotion.Fade,
        };

        private static GraphicMotionPreset MakeMotion(string id, string name, string category, string kind, int ms, string ease, bool pro) =>
            new(id, name, category, LegacyMotion(kind), ms, ease, 1.0, 0)
            {
                IsPro = pro,
                Kind = kind,
            };

        private static List<GraphicMotionPreset> BuildMotions()
        {
            var list = new List<GraphicMotionPreset>(300)
            {
                MakeMotion("pro_cut", "Coupe sèche", "★ Pro · Essentiels", "none", 0, "Linear", true),
                MakeMotion("pro_fade", "Fondu", "★ Pro · Essentiels", "fade", 450, "SineInOut", true),
                MakeMotion("pro_fade_slow", "Fondu lent", "★ Pro · Essentiels", "fade", 1100, "SineInOut", true),
                MakeMotion("pro_slide_left", "Glissement gauche", "★ Pro · Glissements", "slide-left", 550, "CubicOut", true),
                MakeMotion("pro_slide_left_back", "Glissement gauche avec élan", "★ Pro · Glissements", "slide-left", 650, "BackOut", true),
                MakeMotion("pro_slide_right", "Glissement droite", "★ Pro · Glissements", "slide-right", 550, "CubicOut", true),
                MakeMotion("pro_slide_right_back", "Glissement droite avec élan", "★ Pro · Glissements", "slide-right", 650, "BackOut", true),
                MakeMotion("pro_slide_up", "Montée", "★ Pro · Glissements", "slide-up", 550, "QuintOut", true),
                MakeMotion("pro_slide_down", "Descente", "★ Pro · Glissements", "slide-down", 550, "QuintOut", true),
                MakeMotion("pro_rise", "Élévation douce", "★ Pro · Glissements", "rise", 700, "SineInOut", true),
                MakeMotion("pro_drop", "Chute rebondie", "★ Pro · Dynamiques", "drop", 900, "BounceOut", true),
                MakeMotion("pro_zoom_in", "Zoom avant", "★ Pro · Zooms", "zoom-in", 600, "CubicOut", true),
                MakeMotion("pro_zoom_out", "Zoom arrière cinéma", "★ Pro · Zooms", "zoom-out", 800, "ExpoOut", true),
                MakeMotion("pro_pop", "Pop", "★ Pro · Dynamiques", "pop", 550, "BackOut", true),
                MakeMotion("pro_pop_elastic", "Pop élastique", "★ Pro · Dynamiques", "pop", 900, "ElasticOut", true),
                MakeMotion("pro_stretch", "Étirement", "★ Pro · Dynamiques", "stretch", 600, "QuintOut", true),
                MakeMotion("pro_flip_x", "Retournement horizontal", "★ Pro · 3D", "flip-x", 650, "CubicOut", true),
                MakeMotion("pro_flip_y", "Retournement vertical", "★ Pro · 3D", "flip-y", 650, "CubicOut", true),
                MakeMotion("pro_rotate", "Rotation", "★ Pro · 3D", "rotate", 700, "BackOut", true),
                MakeMotion("pro_swing", "Balancier", "★ Pro · 3D", "swing", 1000, "ElasticOut", true),
                MakeMotion("pro_wipe_right", "Volet gauche → droite", "★ Pro · Volets", "wipe-right", 600, "CubicOut", true),
                MakeMotion("pro_wipe_left", "Volet droite → gauche", "★ Pro · Volets", "wipe-left", 600, "CubicOut", true),
                MakeMotion("pro_wipe_up", "Volet bas → haut", "★ Pro · Volets", "wipe-up", 550, "CubicOut", true),
                MakeMotion("pro_wipe_down", "Volet haut → bas", "★ Pro · Volets", "wipe-down", 550, "CubicOut", true),
                MakeMotion("pro_wipe_center", "Ouverture centrale", "★ Pro · Volets", "wipe-center", 650, "QuintOut", true),
                MakeMotion("pro_wipe_center_slow", "Ouverture centrale lente", "★ Pro · Volets", "wipe-center", 1200, "SineInOut", true),
                MakeMotion("pro_typewriter", "Machine à écrire", "★ Pro · Texte", "typewriter", 1600, "Linear", true),
                MakeMotion("pro_typewriter_fast", "Machine à écrire rapide", "★ Pro · Texte", "typewriter", 800, "Linear", true),
                MakeMotion("pro_broadcast", "Entrée Broadcast", "★ Pro · Broadcast", "wipe-right", 450, "ExpoOut", true),
                MakeMotion("pro_news", "Entrée Journal", "★ Pro · Broadcast", "slide-up", 400, "ExpoOut", true),
                MakeMotion("pro_solemn", "Entrée solennelle", "★ Pro · Culte", "fade", 1500, "SineInOut", true),
                MakeMotion("pro_verse", "Verset révélé", "★ Pro · Culte", "wipe-center", 1400, "SineInOut", true),
            };

            // Grand catalogue : chaque mouvement × courbe × vitesse.
            var speeds = new (string Label, int Ms)[] { ("rapide", 350), ("normal", 600), ("lent", 1000) };
            foreach (var (kind, label) in OverlayMotionKinds())
            {
                if (kind == "none")
                    continue;
                foreach (var ease in new[] { "CubicOut", "QuintOut", "ExpoOut", "BackOut", "ElasticOut", "BounceOut", "SineInOut", "CircOut" })
                {
                    foreach (var (speedLabel, ms) in speeds)
                    {
                        if (kind == "typewriter" && ease != "SineInOut" && ease != "CubicOut")
                            continue;
                        list.Add(MakeMotion(
                            $"cat_{kind}_{ease}_{ms}".ToLowerInvariant(),
                            $"{label} · {EaseLabel(ease)} · {speedLabel}",
                            label,
                            kind,
                            kind == "typewriter" ? ms * 2 : ms,
                            ease,
                            pro: false));
                    }
                }
            }
            return list;
        }

        // Copie locale pour éviter une dépendance circulaire d'initialisation statique.
        private static IEnumerable<(string Kind, string Label)> OverlayMotionKinds() =>
            EeccStudio.Core.Graphics.OverlayMotion.Kinds;

        private static string EaseLabel(string ease) => EeccStudio.Core.Graphics.OverlayEase.Label(ease);

        // ------------------------------------------------------------------
        // Formes
        // ------------------------------------------------------------------

        private static GraphicShape LegacyShape(string kind) => kind switch
        {
            "Rect" => GraphicShape.Rectangle,
            "Rounded" or "Squircle" or "TabTop" or "Leaf" or "Speech" => GraphicShape.Rounded,
            "Ellipse" => GraphicShape.Circle,
            "Pill" => GraphicShape.Pill,
            "Parallelogram" or "ChevronRight" or "ChevronLeft" or "Arrow" => GraphicShape.Parallelogram,
            "LeftTab" => GraphicShape.LeftTab,
            "Banner" or "Ticket" => GraphicShape.Ribbon,
            _ => GraphicShape.Chamfer,
        };

        private static GraphicShapePreset MakeShape(string id, string name, string category, string kind, double radius, double skew, bool pro) =>
            new(id, name, category, LegacyShape(kind), kind, radius, skew) { IsPro = pro };

        private static List<GraphicShapePreset> BuildShapes()
        {
            var list = new List<GraphicShapePreset>(160)
            {
                MakeShape("pro_rect", "Rectangle net", "★ Pro · Classiques", "Rect", 0, 0, true),
                MakeShape("pro_rounded_s", "Arrondi discret", "★ Pro · Classiques", "Rounded", 6, 0, true),
                MakeShape("pro_rounded", "Arrondi studio", "★ Pro · Classiques", "Rounded", 14, 0, true),
                MakeShape("pro_rounded_l", "Arrondi large", "★ Pro · Classiques", "Rounded", 28, 0, true),
                MakeShape("pro_pill", "Pilule", "★ Pro · Classiques", "Pill", 0, 0, true),
                MakeShape("pro_squircle", "Squircle", "★ Pro · Classiques", "Squircle", 0, 0, true),
                MakeShape("pro_ellipse", "Ovale / cercle", "★ Pro · Classiques", "Ellipse", 0, 0, true),
                MakeShape("pro_lefttab", "Onglet droit arrondi", "★ Pro · Broadcast", "LeftTab", 18, 0, true),
                MakeShape("pro_tabtop", "Onglet supérieur", "★ Pro · Broadcast", "TabTop", 16, 0, true),
                MakeShape("pro_leaf", "Feuille", "★ Pro · Moderne", "Leaf", 0, 0, true),
                MakeShape("pro_parallel", "Parallélogramme", "★ Pro · Broadcast", "Parallelogram", 0, 14, true),
                MakeShape("pro_parallel_strong", "Parallélogramme marqué", "★ Pro · Broadcast", "Parallelogram", 0, 24, true),
                MakeShape("pro_parallel_rev", "Parallélogramme inversé", "★ Pro · Broadcast", "Parallelogram", 0, -14, true),
                MakeShape("pro_chamfer", "Biseau 4 coins", "★ Pro · Broadcast", "Chamfer", 14, 0, true),
                MakeShape("pro_chamfer_l", "Biseau large", "★ Pro · Broadcast", "Chamfer", 28, 0, true),
                MakeShape("pro_cutdiag", "Coupe diagonale", "★ Pro · Broadcast", "CutDiag", 22, 0, true),
                MakeShape("pro_cutcorner", "Coin coupé", "★ Pro · Broadcast", "CutCorner", 24, 0, true),
                MakeShape("pro_trapezoid", "Trapèze", "★ Pro · Moderne", "Trapezoid", 0, 0, true),
                MakeShape("pro_trapezoid_down", "Trapèze inversé", "★ Pro · Moderne", "TrapezoidDown", 0, 0, true),
                MakeShape("pro_chevron_r", "Chevron droit", "★ Pro · Flèches", "ChevronRight", 0, 0, true),
                MakeShape("pro_chevron_l", "Chevron gauche", "★ Pro · Flèches", "ChevronLeft", 0, 0, true),
                MakeShape("pro_arrow", "Étiquette flèche", "★ Pro · Flèches", "Arrow", 0, 0, true),
                MakeShape("pro_banner", "Banderole", "★ Pro · Rubans", "Banner", 0, 0, true),
                MakeShape("pro_ticket", "Ticket", "★ Pro · Rubans", "Ticket", 0, 0, true),
                MakeShape("pro_speech", "Bulle de parole", "★ Pro · Moderne", "Speech", 14, 0, true),
                MakeShape("pro_wave", "Vague", "★ Pro · Moderne", "WaveBottom", 0, 0, true),
                MakeShape("pro_hexagon", "Hexagone", "★ Pro · Géométrie", "Hexagon", 0, 0, true),
                MakeShape("pro_octagon", "Octogone", "★ Pro · Géométrie", "Octagon", 0, 0, true),
                MakeShape("pro_diamond", "Cartouche losange", "★ Pro · Géométrie", "Diamond", 0, 0, true),
                MakeShape("pro_triangle", "Médaillon triangle", "★ Pro · Géométrie", "Triangle", 0, 0, true),
                MakeShape("pro_pentagon", "Médaillon pentagone", "★ Pro · Géométrie", "Pentagon", 0, 0, true),
                MakeShape("pro_shield", "Cartouche écusson", "★ Pro · Emblèmes", "Shield", 0, 0, true),
                MakeShape("pro_star", "Médaillon étoile", "★ Pro · Emblèmes", "Star", 0, 0, true),
                MakeShape("pro_star6", "Médaillon étoile à 6 branches", "★ Pro · Emblèmes", "Star6", 0, 0, true),
                MakeShape("pro_arch", "Arche", "★ Pro · Culte", "Arch", 0, 0, true),
                MakeShape("pro_cross", "Médaillon croix", "★ Pro · Culte", "Cross", 0, 0, true),
                MakeShape("pro_heart", "Médaillon cœur", "★ Pro · Culte", "Heart", 0, 0, true),
            };

            // Grand catalogue : proportions et arrondis variés pour chaque découpe réglable.
            foreach (var radius in new[] { 4, 10, 18, 24, 36, 48 })
            {
                list.Add(MakeShape($"cat_rounded_{radius}", $"Arrondi {radius} px", "Arrondis", "Rounded", radius, 0, false));
                list.Add(MakeShape($"cat_lefttab_{radius}", $"Onglet droit {radius} px", "Onglets", "LeftTab", radius, 0, false));
                list.Add(MakeShape($"cat_tabtop_{radius}", $"Onglet supérieur {radius} px", "Onglets", "TabTop", radius, 0, false));
                list.Add(MakeShape($"cat_leaf_{radius}", $"Feuille {radius} px", "Moderne", "Leaf", radius, 0, false));
                list.Add(MakeShape($"cat_chamfer_{radius}", $"Biseau {radius} px", "Biseaux", "Chamfer", radius, 0, false));
                list.Add(MakeShape($"cat_cutdiag_{radius}", $"Coupe diagonale {radius} px", "Biseaux", "CutDiag", radius, 0, false));
                list.Add(MakeShape($"cat_cutcorner_{radius}", $"Coin coupé {radius} px", "Biseaux", "CutCorner", radius, 0, false));
                list.Add(MakeShape($"cat_speech_{radius}", $"Bulle {radius} px", "Moderne", "Speech", radius, 0, false));
            }
            foreach (var skew in new[] { 6, 10, 18, 30, -6, -10, -18, -30 })
            {
                var dir = skew > 0 ? "" : " inversé";
                list.Add(MakeShape($"cat_parallel_{skew}", $"Parallélogramme {Math.Abs(skew)}°{dir}", "Parallélogrammes", "Parallelogram", 0, skew, false));
            }
            foreach (var inset in new[] { 12, 24, 40, 60 })
            {
                list.Add(MakeShape($"cat_trapezoid_{inset}", $"Trapèze {inset} px", "Trapèzes", "Trapezoid", inset, 0, false));
                list.Add(MakeShape($"cat_trapezoid_down_{inset}", $"Trapèze inversé {inset} px", "Trapèzes", "TrapezoidDown", inset, 0, false));
            }
            foreach (var kind in OverlayGeometryKinds())
            {
                if (list.Any(s => s.GeometryKind == kind && !s.IsPro))
                    continue;
                var label = list.FirstOrDefault(s => s.IsPro && s.GeometryKind == kind)?.Name ?? kind;
                list.Add(MakeShape($"cat_{kind.ToLowerInvariant()}", label, "Géométrie", kind, 0, 0, false));
            }
            return list;
        }

        private static IEnumerable<string> OverlayGeometryKinds() => EeccStudio.Core.Graphics.OverlayGeometry.Kinds;

        // ------------------------------------------------------------------
        // Modèles de textes défilants
        // ------------------------------------------------------------------

        private static List<TickerTemplatePreset> BuildTickerTemplates(
            IReadOnlyList<GraphicStylePreset> styles,
            IReadOnlyList<GraphicMotionPreset> motions,
            IReadOnlyList<GraphicShapePreset> shapes)
        {
            var list = new List<TickerTemplatePreset>(540);
            string[] cats =
            [
                "Annonce Culte", "Verset du Jour", "Programme Hebdomadaire",
                "Info Direct EECC TV", "Accueil & Bienvenue", "Offrandes & Dons",
                "Prière & Jeûne", "Chorale & Louange", "Jeunesse & Évangélisation", "Flash Info Église",
            ];
            string[] texts =
            [
                "Bienvenue au culte en direct de l'Église Évangélique les Cohéritiers du Christ (EECC) • Que Dieu vous bénisse abondamment !",
                "« Car Dieu a tant aimé le monde qu'il a donné son Fils unique… » — Jean 3:16",
                "Culte d'action de grâce et de louange tous les dimanches à partir de 08h30 • Invitez vos proches.",
                "Retrouvez tous nos enseignements, podcasts et la Bible audio sur l'application mobile EECC TV.",
                "Bienvenue à tous nos visiteurs : un accueil vous attend à la sortie du culte.",
                "Soutenez l'œuvre de Dieu par vos dîmes et offrandes depuis l'application EECC TV (Mobile Money & Carte).",
                "Marathon de prière et d'intercession chaque soir de 18h00 à 20h00 • Rejoignez-nous en direct.",
                "Répétition de la chorale chaque jeudi à 17h00 • Tous les choristes sont attendus.",
                "Réunion de jeunesse et louange chaque samedi à 15h00 dans le temple principal.",
                "Partagez ce direct autour de vous grâce au bouton Partager de l'application EECC TV !",
            ];

            // Combinaisons lisibles pour un bandeau : styles à fond plein et découpes horizontales.
            var tickerFamilies = new HashSet<string> { "broadcast", "flash", "ribbon", "cartouche", "minimal", "flat", "diagonal", "neon", "glass", "card", "sport" };
            var tickerStyles = styles.Where(s => tickerFamilies.Contains(s.Family)).ToList();
            var tickerShapes = shapes.Where(s => s.GeometryKind is "Rect" or "Rounded" or "Pill" or "Parallelogram"
                or "Chamfer" or "CutDiag" or "Banner" or "LeftTab" or "TabTop" or "Trapezoid").ToList();
            var entries = motions.Where(m => m.IsPro && m.Kind is "wipe-right" or "fade" or "slide-up" or "wipe-center").ToList();

            for (int i = 0; i < 520; i++)
            {
                var cat = cats[i % cats.Length];
                var st = tickerStyles[i % tickerStyles.Count];
                var sh = tickerShapes[(i / tickerStyles.Count + i) % tickerShapes.Count];
                var mo = entries[i % entries.Count];
                list.Add(new TickerTemplatePreset(
                    Id: $"tk_{i + 1:D3}",
                    Name: $"{cat} · {st.Name} · {sh.Name}",
                    Category: cat,
                    SampleText: texts[i % texts.Length],
                    StylePresetId: st.Id,
                    MotionPresetId: mo.Id,
                    ShapePresetId: sh.Id,
                    DefaultSpeed: 55 + (i % 6) * 10));
            }
            return list;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace EeccStudio.Core.Models
{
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
        double GlassOpacity);

    public sealed record GraphicMotionPreset(
        string Id,
        string Name,
        string Category,
        GraphicMotion BaseMotion,
        int DurationMs,
        string EasingKind,
        double ScaleFrom,
        double AngleDeg);

    public sealed record GraphicShapePreset(
        string Id,
        string Name,
        string Category,
        GraphicShape BaseShape,
        string GeometryKind,
        double CornerRadius,
        double SkewDeg);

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
    /// Catalogue professionnel d'habillage EECC Studio :
    ///   - 520+ styles studio & broadcast
    ///   - 100 animations professionnelles
    ///   - 55 formes géométriques à découpe exacte
    ///   - 520+ modèles de textes défilants
    /// </summary>
    public static class GraphicPresetCatalog
    {
        public static IReadOnlyList<GraphicStylePreset> Styles { get; }
        public static IReadOnlyList<GraphicMotionPreset> Motions { get; }
        public static IReadOnlyList<GraphicShapePreset> Shapes { get; }
        public static IReadOnlyList<TickerTemplatePreset> TickerTemplates { get; }

        private static readonly Dictionary<string, GraphicStylePreset> StyleById;
        private static readonly Dictionary<string, GraphicMotionPreset> MotionById;
        private static readonly Dictionary<string, GraphicShapePreset> ShapeById;

        static GraphicPresetCatalog()
        {
            Styles = BuildStyles();
            Motions = BuildMotions();
            Shapes = BuildShapes();
            TickerTemplates = BuildTickerTemplates(Styles, Motions, Shapes);

            StyleById = Styles.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
            MotionById = Motions.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
            ShapeById = Shapes.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        }

        public static GraphicStylePreset FindStyle(string? id, GraphicTextStyle fallback) =>
            !string.IsNullOrWhiteSpace(id) && StyleById.TryGetValue(id, out var found)
                ? found
                : Styles.FirstOrDefault(s => s.BaseStyle == fallback) ?? Styles[0];

        public static GraphicMotionPreset FindMotion(string? id, GraphicMotion fallback) =>
            !string.IsNullOrWhiteSpace(id) && MotionById.TryGetValue(id, out var found)
                ? found
                : Motions.FirstOrDefault(m => m.BaseMotion == fallback) ?? Motions[0];

        public static GraphicShapePreset FindShape(string? id, GraphicShape fallback) =>
            !string.IsNullOrWhiteSpace(id) && ShapeById.TryGetValue(id, out var found)
                ? found
                : Shapes.FirstOrDefault(s => s.BaseShape == fallback) ?? Shapes[0];

        private static List<GraphicStylePreset> BuildStyles()
        {
            var list = new List<GraphicStylePreset>(540)
            {
                new("classic", "Classique Studio", "Essentiels", "#CC111827", "#CC1F2937", "#475569", "#FFFFFF", "#2089E6", "Segoe UI", GraphicTextStyle.Classic, false, 0.92),
                new("lower_third", "Bandeau Broadcast", "Broadcast", "#E60F172A", "#E61E3A8A", "#2089E6", "#FFFFFF", "#38BDF8", "Segoe UI", GraphicTextStyle.LowerThird, true, 0.95),
                new("verse", "Verset Or Sacré", "Culte & Bible", "#E61A1408", "#E63B2C0A", "#D4AF37", "#FEF3C7", "#F59E0B", "Georgia", GraphicTextStyle.Verse, true, 0.94),
                new("title", "Titre Cinéma", "Cinéma", "#CC090D16", "#CC111827", "#E2E8F0", "#FFFFFF", "#2089E6", "Segoe UI", GraphicTextStyle.Title, true, 0.90),
                new("outline", "Contour Pro", "Essentiels", "#400F172A", "#401E293B", "#FFFFFF", "#FFFFFF", "#2089E6", "Segoe UI", GraphicTextStyle.Outline, false, 0.65),
                new("glass", "Verre Dépoli (Glass)", "Glassmorphism", "#881E293B", "#660F172A", "#88FFFFFF", "#FFFFFF", "#38BDF8", "Segoe UI", GraphicTextStyle.Glass, true, 0.78),
                new("royal", "Dégradé Royal", "Culte & Bible", "#EE1E1B4B", "#EE1D4ED8", "#93C5FD", "#FFFFFF", "#60A5FA", "Segoe UI", GraphicTextStyle.RoyalGradient, true, 0.95),
                new("neon", "Néon Moderne", "Moderne", "#E609090B", "#E60F172A", "#38BDF8", "#E0F2FE", "#38BDF8", "Segoe UI", GraphicTextStyle.NeonModern, true, 0.94),
                new("cartouche", "Cartouche EECC", "EECC Officiel", "#EE0C192C", "#EE164E63", "#2089E6", "#FFFFFF", "#2089E6", "Segoe UI", GraphicTextStyle.EeccCartouche, true, 0.96),
                new("ribbon", "Ruban Info", "Actualités", "#EE0F172A", "#EE1E293B", "#2089E6", "#F8FAFC", "#2089E6", "Segoe UI", GraphicTextStyle.InfoRibbon, false, 0.95),
                new("minimal", "Minimaliste Épuré", "Éditorial", "#B3111827", "#B3111827", "#33FFFFFF", "#F8FAFC", "#94A3B8", "Segoe UI", GraphicTextStyle.MinimalClean, false, 0.80),
            };

            string[] categories =
            [
                "Broadcast TV", "Culte & Louange", "Glassmorphism", "Cinéma & 4K",
                "Actualités & Flash", "Éditorial Épuré", "Néon & Futuriste", "Or & Solennel",
                "Jeunesse & Dynamique", "Conférence & Séminaire", "EECC Studio Pro", "Minimaliste"
            ];

            (string Name, string Bg1, string Bg2, string Border, string Text, string Accent)[] palettes =
            [
                ("Bleu Azur", "#EE0B1F3A", "#EE1D4ED8", "#38BDF8", "#FFFFFF", "#38BDF8"),
                ("Bleu EECC", "#EE0C192C", "#EE2089E6", "#60A5FA", "#FFFFFF", "#2089E6"),
                ("Or Impérial", "#EE1A1405", "#EE422006", "#FBBF24", "#FEF9C3", "#F59E0B"),
                ("Émeraude Live", "#EE052E16", "#EE047857", "#34D399", "#ECFDF5", "#10B981"),
                ("Pourpre Royal", "#EE2E1065", "#EE6D28D9", "#C084FC", "#F5F3FF", "#A855F7"),
                ("Rubis Urgent", "#EE450A0A", "#EEB91C1C", "#F87171", "#FEF2F2", "#EF4444"),
                ("Anthracite Pro", "#EE0F172A", "#EE334155", "#94A3B8", "#F8FAFC", "#CBD5E1"),
                ("Cyan Cristallin", "#CC083344", "#CC0E7490", "#22D3EE", "#ECFEFF", "#06B6D4"),
                ("Cuivre Chaud", "#EE27120B", "#EE9A3412", "#FB923C", "#FFF7ED", "#F97316"),
                ("Noir Onyx", "#F009090B", "#F018181B", "#52525B", "#FAFAFA", "#2089E6"),
                ("Indigo Nuit", "#EE1E1B4B", "#EE3730A3", "#818CF8", "#EEF2FF", "#6366F1"),
                ("Blanc Studio", "#EE F8FAFC", "#EE E2E8F0", "#2089E6", "#0F172A", "#2089E6"),
                ("Teal Broadcast", "#EE042F2E", "#EE0F766E", "#2DD4BF", "#F0FDFA", "#14B8A6"),
                ("Rose Louange", "#EE4C0519", "#EEBE123C", "#FB7185", "#FFF1F2", "#F43F5E"),
                ("Saphir Profond", "#EE0A1628", "#EE1E40AF", "#60A5FA", "#EFF6FF", "#3B82F6"),
            ];

            string[] fonts = ["Segoe UI", "Calibri", "Georgia", "Consolas", "Arial", "Trebuchet MS"];
            var baseStyles = (GraphicTextStyle[])Enum.GetValues(typeof(GraphicTextStyle));

            int idx = 1;
            for (int c = 0; c < categories.Length && list.Count < 530; c++)
            {
                for (int p = 0; p < palettes.Length && list.Count < 530; p++)
                {
                    for (int v = 0; v < 3 && list.Count < 530; v++)
                    {
                        var pal = palettes[p];
                        var bg1 = pal.Bg1.Replace(" ", "");
                        var bg2 = pal.Bg2.Replace(" ", "");
                        var font = fonts[(c + p + v) % fonts.Length];
                        var baseStyle = baseStyles[(c + p + v) % baseStyles.Length];
                        bool glow = (v % 2 == 0) || categories[c].Contains("Néon") || categories[c].Contains("Broadcast");
                        double glassOp = categories[c].Contains("Glass") ? 0.72 : (v == 2 ? 0.84 : 0.95);
                        string variantLabel = v == 0 ? "Standard" : v == 1 ? "Prestige" : "Translucide";

                        list.Add(new GraphicStylePreset(
                            Id: $"st_{idx:D3}",
                            Name: $"{categories[c]} · {pal.Name} ({variantLabel}) #{idx}",
                            Category: categories[c],
                            BgStartHex: bg1,
                            BgEndHex: bg2,
                            BorderHex: pal.Border,
                            TextHex: pal.Text,
                            AccentHex: pal.Accent,
                            FontFamily: font,
                            BaseStyle: baseStyle,
                            HasGlow: glow,
                            GlassOpacity: glassOp));
                        idx++;
                    }
                }
            }

            return list;
        }

        private static List<GraphicMotionPreset> BuildMotions()
        {
            var list = new List<GraphicMotionPreset>(100)
            {
                new("still", "Fixe", "Base", GraphicMotion.Still, 0, "None", 1.0, 0),
                new("scroll", "Défilement Continu", "Ticker", GraphicMotion.Scroll, 12000, "Linear", 1.0, 0),
                new("fade", "Fondu Doux", "Entrée", GraphicMotion.Fade, 450, "CubicOut", 1.0, 0),
                new("slide_l", "Glissement Gauche", "Entrée", GraphicMotion.Slide, 500, "CubicOut", 1.0, 0),
                new("slide_r", "Glissement Droite", "Entrée", GraphicMotion.SlideRight, 500, "CubicOut", 1.0, 0),
                new("slide_u", "Glissement Bas -> Haut", "Entrée", GraphicMotion.SlideUp, 500, "CubicOut", 1.0, 0),
                new("type", "Machine à écrire", "Texte", GraphicMotion.Type, 1800, "Linear", 1.0, 0),
                new("pulse", "Pulsation Douce", "Boucle", GraphicMotion.Pulse, 2000, "SineInOut", 1.04, 0),
                new("zoom", "Zoom Cinéma", "Entrée", GraphicMotion.SoftZoom, 550, "BackOut", 0.85, 0),
                new("curtain", "Révélation Rideau", "Entrée", GraphicMotion.CurtainReveal, 600, "CubicOut", 1.0, 0),
            };

            string[] motionCategories = ["Broadcast Entrée", "Cinéma Zoom", "Dynamique Bounce", "Élastique Studio", "Ticker Fluide", "Accentuation Boucle"];
            string[] easings = ["CubicOut", "QuintOut", "BackOut", "ElasticOut", "SineInOut", "ExpoOut"];
            var baseMotions = new[]
            {
                GraphicMotion.Fade, GraphicMotion.Slide, GraphicMotion.SlideRight,
                GraphicMotion.SlideUp, GraphicMotion.SoftZoom, GraphicMotion.CurtainReveal,
                GraphicMotion.Pulse, GraphicMotion.Type, GraphicMotion.Scroll, GraphicMotion.Still
            };

            int idx = 11;
            while (list.Count < 100)
            {
                var cat = motionCategories[(idx - 11) % motionCategories.Length];
                var easing = easings[(idx - 11) % easings.Length];
                var baseM = baseMotions[(idx - 11) % baseMotions.Length];
                int dur = 280 + ((idx * 45) % 900);
                double scale = baseM == GraphicMotion.SoftZoom ? 0.72 + ((idx % 4) * 0.05) : 1.0;
                double angle = (idx % 7 == 0) ? 2.5 : 0;

                list.Add(new GraphicMotionPreset(
                    Id: $"mo_{idx:D3}",
                    Name: $"{cat} · {easing} ({dur}ms) #{idx}",
                    Category: cat,
                    BaseMotion: baseM,
                    DurationMs: dur,
                    EasingKind: easing,
                    ScaleFrom: scale,
                    AngleDeg: angle));
                idx++;
            }

            return list;
        }

        private static List<GraphicShapePreset> BuildShapes()
        {
            var list = new List<GraphicShapePreset>(60)
            {
                new("rect", "Rectangle Net", "Classique", GraphicShape.Rectangle, "Rect", 0, 0),
                new("rounded", "Arrondi Studio", "Classique", GraphicShape.Rounded, "Rounded", 12, 0),
                new("circle", "Cercle / Ovale Parfait", "Géométrique", GraphicShape.Circle, "Ellipse", 0, 0),
                new("pill", "Pilule Complète", "Classique", GraphicShape.Pill, "Pill", 999, 0),
                new("chamfer", "Biseauté 4 Coins", "Broadcast", GraphicShape.Chamfer, "Chamfer", 0, 0),
                new("parallel", "Parallélogramme Broadcast", "Broadcast", GraphicShape.Parallelogram, "Parallelogram", 0, -12),
                new("left_tab", "Onglet Gauche", "Broadcast", GraphicShape.LeftTab, "LeftTab", 12, 0),
                new("accent", "Carte Accent", "Broadcast", GraphicShape.AccentCard, "Rounded", 10, 0),
                new("ribbon", "Ruban Horizontal", "Broadcast", GraphicShape.Ribbon, "Rect", 0, 0),
                new("hexagon", "Hexagone Régulier", "Géométrique", GraphicShape.Chamfer, "Hexagon", 0, 0),
                new("octagon", "Octogone Studio", "Géométrique", GraphicShape.Chamfer, "Octagon", 0, 0),
                new("diamond", "Losange (Diamant)", "Géométrique", GraphicShape.Chamfer, "Diamond", 0, 0),
                new("triangle", "Triangle Haut", "Géométrique", GraphicShape.Chamfer, "Triangle", 0, 0),
                new("shield", "Bouclier / Écusson", "Emblème", GraphicShape.Chamfer, "Shield", 0, 0),
                new("star5", "Étoile 5 Branches", "Emblème", GraphicShape.Chamfer, "Star", 0, 0),
                new("chevron_r", "Chevron Droit", "Broadcast", GraphicShape.Parallelogram, "ChevronRight", 0, 0),
                new("arch", "Arche Supérieure", "Culte & Architecture", GraphicShape.Rounded, "Arch", 0, 0),
                new("cut_tl_br", "Biseau Diagonal (HG/BD)", "Broadcast", GraphicShape.Chamfer, "CutDiag", 0, 0),
                new("pentagon", "Pentagone", "Géométrique", GraphicShape.Chamfer, "Pentagon", 0, 0),
                new("squircle", "Squircle (iOS Pro)", "Moderne", GraphicShape.Rounded, "Rounded", 24, 0),
            };

            string[] geoKinds = ["Rounded", "Chamfer", "Hexagon", "Octagon", "Diamond", "Shield", "ChevronRight", "CutDiag", "Parallelogram", "Arch", "Pill", "Ellipse"];
            string[] shapeCats = ["Broadcast Pro", "Cadre Caméra", "Badge Culte", "Découpe Studio", "Moderne Arrondi"];

            int idx = list.Count + 1;
            while (list.Count < 55)
            {
                var kind = geoKinds[idx % geoKinds.Length];
                var cat = shapeCats[idx % shapeCats.Length];
                double rad = kind == "Rounded" ? 6 + (idx % 5) * 6 : 0;
                double skew = kind == "Parallelogram" ? -8 - (idx % 3) * 4 : 0;
                var baseShape = kind switch
                {
                    "Ellipse" => GraphicShape.Circle,
                    "Pill" => GraphicShape.Pill,
                    "Rounded" => GraphicShape.Rounded,
                    "Parallelogram" => GraphicShape.Parallelogram,
                    _ => GraphicShape.Chamfer
                };

                list.Add(new GraphicShapePreset(
                    Id: $"sh_{idx:D2}",
                    Name: $"{cat} · {kind} #{idx}",
                    Category: cat,
                    BaseShape: baseShape,
                    GeometryKind: kind,
                    CornerRadius: rad,
                    SkewDeg: skew));
                idx++;
            }

            return list;
        }

        private static List<TickerTemplatePreset> BuildTickerTemplates(
            IReadOnlyList<GraphicStylePreset> styles,
            IReadOnlyList<GraphicMotionPreset> motions,
            IReadOnlyList<GraphicShapePreset> shapes)
        {
            var list = new List<TickerTemplatePreset>(520);
            string[] cats =
            [
                "Annonce Culte", "Verset du Jour", "Programme Hebdomadaire",
                "Info Direct EECC TV", "Accueil & Bienvenue", "Offrandes & Dons",
                "Prière & Jeûne", "Chorale & Louange", "Jeunesse & Évangélisation", "Flash Info Église"
            ];
            string[] texts =
            [
                "Bienvenue au culte en direct de l'Église Évangélique les Cohéritiers du Christ (EECC) • Que Dieu vous bénisse abondamment !",
                "Culte d'action de grâce et de louange tous les dimanches à partir de 08h30 • Invitez vos proches.",
                "« Car Dieu a tant aimé le monde qu'il a donné son Fils unique… » — Jean 3:16",
                "Retrouvez tous nos enseignements, podcasts et la Bible audio hors-ligne sur l'application mobile EECC TV.",
                "Marathon de prière et d'intercession chaque soir de 18h00 à 20h00 • Rejoignez-nous en direct.",
                "Soutenez l'œuvre de Dieu par vos dîmes et offrandes directement depuis l'application EECC TV (Mobile Money & Carte).",
                "Séminaire biblique et formation des ouvriers : inscriptions ouvertes au secrétariat de l'église.",
                "« L'Éternel est mon berger : je ne manquerai de rien. » — Psaume 23:1",
                "Partagez ce direct autour de vous grâce au bouton Partager sur EECC TV !",
                "Réunion de jeunesse et louange inspirée chaque samedi à 15h00 dans le temple principal."
            ];

            for (int i = 0; i < 520; i++)
            {
                var cat = cats[i % cats.Length];
                var txt = texts[i % texts.Length];
                var st = styles[i % styles.Count];
                var mo = motions.FirstOrDefault(m => m.BaseMotion == GraphicMotion.Scroll) ?? motions[1];
                var sh = shapes[i % shapes.Count];
                double speed = 55 + (i % 6) * 10;

                list.Add(new TickerTemplatePreset(
                    Id: $"tk_{i + 1:D3}",
                    Name: $"{cat} · Modèle #{i + 1:D3} ({st.Category})",
                    Category: cat,
                    SampleText: txt,
                    StylePresetId: st.Id,
                    MotionPresetId: mo.Id,
                    ShapePresetId: sh.Id,
                    DefaultSpeed: speed));
            }

            return list;
        }
    }
}

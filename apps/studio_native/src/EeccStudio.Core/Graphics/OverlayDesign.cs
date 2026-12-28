using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EeccStudio.Core.Models;

namespace EeccStudio.Core.Graphics
{
    /// <summary>Point d'un contour d'habillage, en pixels dans la boîte de l'habillage.</summary>
    public readonly record struct OverlayPoint(double X, double Y);

    /// <summary>Sens de la découpe progressive (volet) pendant une animation.</summary>
    public enum OverlayWipe
    {
        None,
        LeftToRight,
        RightToLeft,
        BottomToTop,
        TopToBottom,
        FromCenter,
    }

    /// <summary>
    /// État visuel d'un habillage à un instant donné. Les deux moteurs de rendu
    /// (aperçu WPF et sortie direct/enregistrement GDI+) appliquent exactement cet état,
    /// pour que l'écran et l'antenne restent identiques.
    /// </summary>
    public struct OverlayMotionState
    {
        public double Alpha;
        /// <summary>Décalage horizontal, en fraction de la largeur de la boîte.</summary>
        public double OffsetX;
        /// <summary>Décalage vertical, en fraction de la hauteur de la boîte.</summary>
        public double OffsetY;
        public double ScaleX;
        public double ScaleY;
        public double RotateDeg;
        public OverlayWipe Wipe;
        /// <summary>Part visible du volet (0 = rien, 1 = tout).</summary>
        public double WipeVisible;
        /// <summary>Part du texte révélée (machine à écrire).</summary>
        public double TextReveal;

        public static OverlayMotionState Shown => new()
        {
            Alpha = 1,
            ScaleX = 1,
            ScaleY = 1,
            WipeVisible = 1,
            TextReveal = 1,
        };

        public static OverlayMotionState Hidden
        {
            get
            {
                var state = Shown;
                state.Alpha = 0;
                return state;
            }
        }
    }

    /// <summary>Courbes d'accélération des animations d'habillage.</summary>
    public static class OverlayEase
    {
        public static readonly string[] All =
        [
            "Linear", "SineInOut", "QuadOut", "CubicOut", "QuintOut",
            "ExpoOut", "CircOut", "BackOut", "ElasticOut", "BounceOut",
        ];

        public static string Label(string kind) => kind switch
        {
            "Linear" => "Linéaire",
            "SineInOut" => "Douce",
            "QuadOut" => "Naturelle",
            "CubicOut" => "Fluide",
            "QuintOut" => "Freinée",
            "ExpoOut" => "Rapide puis lente",
            "CircOut" => "Arrondie",
            "BackOut" => "Dépassement",
            "ElasticOut" => "Élastique",
            "BounceOut" => "Rebond",
            _ => kind,
        };

        public static double Apply(string? kind, double t)
        {
            t = Math.Clamp(t, 0, 1);
            switch (kind)
            {
                case "Linear":
                    return t;
                case "SineInOut":
                    return -(Math.Cos(Math.PI * t) - 1) / 2;
                case "QuadOut":
                    return 1 - (1 - t) * (1 - t);
                case "QuintOut":
                    return 1 - Math.Pow(1 - t, 5);
                case "ExpoOut":
                    return t >= 1 ? 1 : 1 - Math.Pow(2, -10 * t);
                case "CircOut":
                    return Math.Sqrt(1 - Math.Pow(t - 1, 2));
                case "BackOut":
                {
                    const double c1 = 1.70158;
                    const double c3 = c1 + 1;
                    return 1 + c3 * Math.Pow(t - 1, 3) + c1 * Math.Pow(t - 1, 2);
                }
                case "ElasticOut":
                {
                    if (t <= 0) return 0;
                    if (t >= 1) return 1;
                    const double c4 = 2 * Math.PI / 3;
                    return Math.Pow(2, -10 * t) * Math.Sin((t * 10 - 0.75) * c4) + 1;
                }
                case "BounceOut":
                    return Bounce(t);
                default: // CubicOut
                    return 1 - Math.Pow(1 - t, 3);
            }
        }

        private static double Bounce(double t)
        {
            const double n1 = 7.5625;
            const double d1 = 2.75;
            if (t < 1 / d1) return n1 * t * t;
            if (t < 2 / d1) { t -= 1.5 / d1; return n1 * t * t + 0.75; }
            if (t < 2.5 / d1) { t -= 2.25 / d1; return n1 * t * t + 0.9375; }
            t -= 2.625 / d1;
            return n1 * t * t + 0.984375;
        }
    }

    /// <summary>
    /// Animations d'entrée et de sortie, calculées à partir du temps écoulé.
    /// Une sortie rejoue l'entrée à l'envers : l'habillage repart par où il est arrivé.
    /// </summary>
    public static class OverlayMotion
    {
        public static readonly (string Kind, string Label)[] Kinds =
        [
            ("none", "Coupe sèche"),
            ("fade", "Fondu"),
            ("slide-left", "Glissement depuis la gauche"),
            ("slide-right", "Glissement depuis la droite"),
            ("slide-up", "Montée depuis le bas"),
            ("slide-down", "Descente depuis le haut"),
            ("rise", "Élévation douce"),
            ("drop", "Chute rebondie"),
            ("zoom-in", "Zoom avant"),
            ("zoom-out", "Zoom arrière"),
            ("pop", "Pop"),
            ("stretch", "Étirement"),
            ("flip-x", "Retournement horizontal"),
            ("flip-y", "Retournement vertical"),
            ("rotate", "Rotation"),
            ("swing", "Balancier"),
            ("wipe-right", "Volet gauche → droite"),
            ("wipe-left", "Volet droite → gauche"),
            ("wipe-up", "Volet bas → haut"),
            ("wipe-down", "Volet haut → bas"),
            ("wipe-center", "Ouverture centrale"),
            ("typewriter", "Machine à écrire"),
        ];

        public static string Label(string kind)
        {
            foreach (var (k, label) in Kinds)
                if (k == kind) return label;
            return kind;
        }

        /// <summary>
        /// État d'un habillage <paramref name="elapsedMs"/> millisecondes après le début
        /// de son entrée (ou de sa sortie si <paramref name="exiting"/>).
        /// </summary>
        public static OverlayMotionState Evaluate(string? kind, string? easing, int durationMs, double elapsedMs, bool exiting)
        {
            kind ??= "fade";
            if (kind == "none" || durationMs <= 0)
                return exiting ? OverlayMotionState.Hidden : OverlayMotionState.Shown;

            var t = Math.Clamp(elapsedMs / durationMs, 0, 1);
            if (exiting && t >= 1)
                return OverlayMotionState.Hidden;
            if (!exiting && t >= 1)
                return OverlayMotionState.Shown;

            // Entrée : p va de 0 (caché) à 1 (affiché). Sortie : de 1 à 0, sans
            // rebond ni dépassement (une courbe douce évite un « sursaut » au départ).
            var p = exiting ? 1 - OverlayEase.Apply("CubicOut", t) : OverlayEase.Apply(easing, t);
            return At(kind, p);
        }

        /// <summary>État pour une progression p (0 = caché, 1 = affiché).</summary>
        public static OverlayMotionState At(string kind, double p)
        {
            var s = OverlayMotionState.Shown;
            var fadeIn = Math.Clamp(p * 1.6, 0, 1);
            switch (kind)
            {
                case "fade":
                    s.Alpha = Math.Clamp(p, 0, 1);
                    break;
                case "slide-left":
                    s.OffsetX = -(1 - p) * 0.6;
                    s.Alpha = fadeIn;
                    break;
                case "slide-right":
                    s.OffsetX = (1 - p) * 0.6;
                    s.Alpha = fadeIn;
                    break;
                case "slide-up":
                    s.OffsetY = (1 - p) * 0.9;
                    s.Alpha = fadeIn;
                    break;
                case "slide-down":
                    s.OffsetY = -(1 - p) * 0.9;
                    s.Alpha = fadeIn;
                    break;
                case "rise":
                    s.OffsetY = (1 - p) * 0.25;
                    s.Alpha = Math.Clamp(p, 0, 1);
                    break;
                case "drop":
                    s.OffsetY = -(1 - p) * 1.3;
                    s.Alpha = Math.Clamp(p * 3, 0, 1);
                    break;
                case "zoom-in":
                    s.ScaleX = s.ScaleY = 0.6 + 0.4 * p;
                    s.Alpha = Math.Clamp(p, 0, 1);
                    break;
                case "zoom-out":
                    s.ScaleX = s.ScaleY = 1.35 - 0.35 * p;
                    s.Alpha = Math.Clamp(p, 0, 1);
                    break;
                case "pop":
                    s.ScaleX = s.ScaleY = Math.Max(0.001, p);
                    s.Alpha = Math.Clamp(p * 2.2, 0, 1);
                    break;
                case "stretch":
                    s.ScaleX = Math.Max(0.001, 0.3 + 0.7 * p);
                    s.Alpha = Math.Clamp(p * 1.4, 0, 1);
                    break;
                case "flip-x":
                    s.ScaleX = Math.Max(0.001, Math.Abs(p));
                    s.Alpha = Math.Clamp(p * 3, 0, 1);
                    break;
                case "flip-y":
                    s.ScaleY = Math.Max(0.001, Math.Abs(p));
                    s.Alpha = Math.Clamp(p * 3, 0, 1);
                    break;
                case "rotate":
                    s.RotateDeg = -14 * (1 - p);
                    s.ScaleX = s.ScaleY = 0.85 + 0.15 * p;
                    s.Alpha = Math.Clamp(p, 0, 1);
                    break;
                case "swing":
                    s.RotateDeg = 22 * (1 - p);
                    s.Alpha = fadeIn;
                    break;
                case "wipe-right":
                    s.Wipe = OverlayWipe.LeftToRight;
                    s.WipeVisible = Math.Clamp(p, 0, 1);
                    break;
                case "wipe-left":
                    s.Wipe = OverlayWipe.RightToLeft;
                    s.WipeVisible = Math.Clamp(p, 0, 1);
                    break;
                case "wipe-up":
                    s.Wipe = OverlayWipe.BottomToTop;
                    s.WipeVisible = Math.Clamp(p, 0, 1);
                    break;
                case "wipe-down":
                    s.Wipe = OverlayWipe.TopToBottom;
                    s.WipeVisible = Math.Clamp(p, 0, 1);
                    break;
                case "wipe-center":
                    s.Wipe = OverlayWipe.FromCenter;
                    s.WipeVisible = Math.Clamp(p, 0, 1);
                    break;
                case "typewriter":
                    s.TextReveal = Math.Clamp(p, 0, 1);
                    s.Alpha = Math.Clamp(p * 6, 0, 1);
                    break;
                default:
                    s.Alpha = Math.Clamp(p, 0, 1);
                    break;
            }
            return s;
        }
    }

    /// <summary>
    /// Découpes des habillages, sous forme de polygones (les courbes sont approchées
    /// finement). Le même contour sert à l'aperçu et à l'antenne.
    /// Les pointes, biseaux et échancrures suivent la HAUTEUR : un bandeau large garde
    /// les mêmes formes qu'un petit, sans être étiré. Les emblèmes (étoile, cœur, croix…)
    /// deviennent un médaillon suivi d'un bandeau (ou un badge sur une boîte carrée),
    /// sauf sur une image qu'ils encadrent.
    /// </summary>
    public static class OverlayGeometry
    {
        public static readonly string[] Kinds =
        [
            "Rect", "Rounded", "Pill", "Ellipse", "Squircle", "Chamfer", "CutDiag", "CutCorner",
            "Parallelogram", "Trapezoid", "TrapezoidDown", "ChevronRight", "ChevronLeft", "Arrow",
            "Ticket", "Banner", "LeftTab", "TabTop", "Leaf", "Speech", "WaveBottom", "Hexagon",
            "Octagon", "Diamond", "Triangle", "Pentagon", "Shield", "Star", "Star6", "Arch",
            "Cross", "Heart",
        ];

        /// <summary>Boîte au moins aussi large (× hauteur) pour placer un médaillon et un bandeau.</summary>
        private const double BannerRatio = 1.6;

        /// <summary>Haut et bas du bandeau qui suit un médaillon, en fraction de la hauteur.</summary>
        private const double BandTop = 0.1;
        private const double BandBottom = 0.9;

        /// <summary>Formes symboliques : elles ne sont jamais étirées derrière un texte.</summary>
        public static bool IsEmblem(string? kind) =>
            kind is "Star" or "Star6" or "Cross" or "Heart" or "Triangle" or "Pentagon" or "Diamond" or "Shield";

        private static bool IsBadgeBanner(string? kind, double w, double h) => IsEmblem(kind) && w >= h * BannerRatio;

        private static double BadgeWidth(string? kind, double h) => kind == "Shield" ? h * 0.86 : h;

        /// <summary>Un emblème sur une boîte carrée ou haute : texte centré sous le motif.</summary>
        public static bool CentersText(string? kind, double w, double h) => IsEmblem(kind) && !IsBadgeBanner(kind, w, h);

        /// <param name="picture">La forme encadre une image : l'emblème remplit alors toute la boîte.</param>
        public static OverlayPoint[] Build(string? kind, double w, double h, double radius = 0, double skewDeg = 0, bool picture = false)
        {
            if (w < 2 || h < 2)
                return [new(0, 0), new(Math.Max(w, 1), 0), new(Math.Max(w, 1), Math.Max(h, 1)), new(0, Math.Max(h, 1))];

            if (IsEmblem(kind))
            {
                if (picture)
                    return Symbol(kind, w, h);
                if (IsBadgeBanner(kind, w, h))
                    return BadgeBanner(kind, w, h);
                var side = Math.Min(w, h);
                var width = kind is "Diamond" or "Shield" ? BadgeWidth(kind, side) : side;
                OverlayPoint[] badge;
                if (kind is "Diamond" or "Shield")
                {
                    badge = Symbol(kind, width, side);
                }
                else
                {
                    var disc = new List<OverlayPoint>(73);
                    Arc(disc, side / 2, side / 2, side / 2, side / 2, 0, 360, 72);
                    badge = disc.ToArray();
                }
                return Shift(badge, (w - width) / 2, (h - side) / 2);
            }

            var pts = new List<OverlayPoint>(96);
            var m = Math.Min(w, h);
            switch (kind)
            {
                case "Rounded":
                    RoundedRect(pts, w, h, Clamp(radius > 0 ? radius : 12, m / 2), Clamp(radius > 0 ? radius : 12, m / 2),
                        Clamp(radius > 0 ? radius : 12, m / 2), Clamp(radius > 0 ? radius : 12, m / 2));
                    break;
                case "Pill":
                    RoundedRect(pts, w, h, m / 2, m / 2, m / 2, m / 2);
                    break;
                case "Ellipse":
                    Arc(pts, w / 2, h / 2, w / 2, h / 2, 0, 360, 72);
                    break;
                case "Squircle":
                {
                    var k = Math.Min(h / 2, w / 2);
                    SuperCorner(pts, k, k, k, 180);
                    SuperCorner(pts, w - k, k, k, 270);
                    SuperCorner(pts, w - k, h - k, k, 0);
                    SuperCorner(pts, k, h - k, k, 90);
                    break;
                }
                case "Chamfer":
                {
                    var c = Clamp(radius > 0 ? radius : 16, m * 0.4);
                    pts.AddRange([new(c, 0), new(w - c, 0), new(w, c), new(w, h - c), new(w - c, h), new(c, h), new(0, h - c), new(0, c)]);
                    break;
                }
                case "CutDiag":
                {
                    var d = Clamp(radius > 0 ? radius : 22, m * 0.45);
                    pts.AddRange([new(d, 0), new(w, 0), new(w, h - d), new(w - d, h), new(0, h), new(0, d)]);
                    break;
                }
                case "CutCorner":
                {
                    var d = Clamp(radius > 0 ? radius : 22, m * 0.6);
                    pts.AddRange([new(0, 0), new(w - d, 0), new(w, d), new(w, h), new(0, h)]);
                    break;
                }
                case "Parallelogram":
                {
                    var off = Clamp(h * Math.Tan(Math.Abs(skewDeg == 0 ? 14 : skewDeg) * Math.PI / 180), w * 0.3);
                    if (skewDeg >= 0)
                        pts.AddRange([new(off, 0), new(w, 0), new(w - off, h), new(0, h)]);
                    else
                        pts.AddRange([new(0, 0), new(w - off, 0), new(w, h), new(off, h)]);
                    break;
                }
                case "Trapezoid":
                {
                    var off = Clamp(radius > 0 ? radius : h * 0.35, w * 0.3);
                    pts.AddRange([new(off, 0), new(w - off, 0), new(w, h), new(0, h)]);
                    break;
                }
                case "TrapezoidDown":
                {
                    var off = Clamp(radius > 0 ? radius : h * 0.35, w * 0.3);
                    pts.AddRange([new(0, 0), new(w, 0), new(w - off, h), new(off, h)]);
                    break;
                }
                case "ChevronRight":
                {
                    var c = Clamp(h * 0.5, w * 0.25);
                    pts.AddRange([new(0, 0), new(w - c, 0), new(w, h / 2), new(w - c, h), new(0, h), new(c, h / 2)]);
                    break;
                }
                case "ChevronLeft":
                {
                    var c = Clamp(h * 0.5, w * 0.25);
                    pts.AddRange([new(c, 0), new(w, 0), new(w - c, h / 2), new(w, h), new(c, h), new(0, h / 2)]);
                    break;
                }
                case "Arrow":
                {
                    var c = Clamp(h * 0.5, w * 0.25);
                    pts.AddRange([new(0, 0), new(w - c, 0), new(w, h / 2), new(w - c, h), new(0, h)]);
                    break;
                }
                case "Ticket":
                {
                    // Échancrures en demi-cercle au milieu des côtés gauche et droit.
                    var r = Clamp(h * 0.18, w * 0.1);
                    pts.Add(new(0, 0));
                    pts.Add(new(w, 0));
                    Arc(pts, w, h / 2, r, r, 270, 90, 12);
                    pts.Add(new(w, h));
                    pts.Add(new(0, h));
                    Arc(pts, 0, h / 2, r, r, 90, -90, 12);
                    break;
                }
                case "Banner":
                {
                    var notch = Clamp(h * 0.35, w * 0.12);
                    pts.AddRange([new(0, 0), new(w, 0), new(w - notch, h / 2), new(w, h), new(0, h), new(notch, h / 2)]);
                    break;
                }
                case "LeftTab":
                {
                    var r = Clamp(radius > 0 ? radius : 16, m / 2);
                    RoundedRect(pts, w, h, 0, r, r, 0);
                    break;
                }
                case "TabTop":
                {
                    var r = Clamp(radius > 0 ? radius : 16, m / 2);
                    RoundedRect(pts, w, h, r, r, 0, 0);
                    break;
                }
                case "Leaf":
                {
                    var r = Clamp(radius > 0 ? radius : m * 0.45, m / 2);
                    RoundedRect(pts, w, h, r, 0, r, 0);
                    break;
                }
                case "Speech":
                {
                    var tail = SpeechTail(h);
                    var body = h - tail;
                    var r = Clamp(radius > 0 ? radius : 14, Math.Min(w, body) / 2);
                    Arc(pts, r, r, r, r, 180, 270, 8);
                    Arc(pts, w - r, r, r, r, 270, 360, 8);
                    Arc(pts, w - r, body - r, r, r, 0, 90, 8);
                    pts.Add(new(w * 0.3, body));
                    pts.Add(new(w * 0.18, h));
                    pts.Add(new(w * 0.2, body));
                    Arc(pts, r, body - r, r, r, 90, 180, 8);
                    break;
                }
                case "WaveBottom":
                {
                    var amp = Clamp(h * 0.12, 14);
                    pts.Add(new(0, 0));
                    pts.Add(new(w, 0));
                    for (var i = 0; i <= 48; i++)
                    {
                        var x = w - w * i / 48.0;
                        pts.Add(new(x, h - amp + amp * Math.Sin(i / 48.0 * Math.PI * 2)));
                    }
                    break;
                }
                case "Hexagon":
                {
                    var off = Math.Min(h / 2, w * 0.25);
                    pts.AddRange([new(off, 0), new(w - off, 0), new(w, h / 2), new(w - off, h), new(off, h), new(0, h / 2)]);
                    break;
                }
                case "Octagon":
                {
                    var c = Math.Min(h, w) * 0.29;
                    pts.AddRange([new(c, 0), new(w - c, 0), new(w, c), new(w, h - c),
                        new(w - c, h), new(c, h), new(0, h - c), new(0, c)]);
                    break;
                }
                case "Arch":
                {
                    var rise = ArchRise(h);
                    pts.Add(new(0, h));
                    for (var i = 0; i <= 36; i++)
                        pts.Add(new(w * i / 36.0, rise - rise * Math.Sin(Math.PI * i / 36.0)));
                    pts.Add(new(w, h));
                    break;
                }
                default: // Rect
                    pts.AddRange([new(0, 0), new(w, 0), new(w, h), new(0, h)]);
                    break;
            }
            return pts.ToArray();
        }

        /// <summary>Contour d'un emblème dans une boîte w × h.</summary>
        private static OverlayPoint[] Symbol(string? kind, double w, double h)
        {
            var pts = new List<OverlayPoint>(96);
            switch (kind)
            {
                case "Diamond":
                    pts.AddRange([new(w / 2, 0), new(w, h / 2), new(w / 2, h), new(0, h / 2)]);
                    break;
                case "Triangle":
                    pts.AddRange([new(w / 2, 0), new(w, h), new(0, h)]);
                    break;
                case "Pentagon":
                    pts.AddRange([new(w * 0.5, 0), new(w, h * 0.38), new(w * 0.81, h), new(w * 0.19, h), new(0, h * 0.38)]);
                    break;
                case "Shield":
                    pts.Add(new(0, 0));
                    pts.Add(new(w, 0));
                    ShieldBottom(pts, w, h, 0);
                    break;
                case "Star":
                    Star(pts, w, h, 5, 0.42);
                    break;
                case "Star6":
                    Star(pts, w, h, 6, 0.55);
                    break;
                case "Cross":
                {
                    double left = w * 0.36, right = w * 0.64, armTop = h * 0.24, armBottom = h * 0.46;
                    pts.AddRange([new(left, 0), new(right, 0), new(right, armTop), new(w * 0.92, armTop),
                        new(w * 0.92, armBottom), new(right, armBottom), new(right, h), new(left, h),
                        new(left, armBottom), new(w * 0.08, armBottom), new(w * 0.08, armTop), new(left, armTop)]);
                    break;
                }
                default: // Heart
                    for (var i = 0; i < 72; i++)
                    {
                        var a = i * Math.PI * 2 / 72;
                        var x = 16 * Math.Pow(Math.Sin(a), 3);
                        var y = 13 * Math.Cos(a) - 5 * Math.Cos(2 * a) - 2 * Math.Cos(3 * a) - Math.Cos(4 * a);
                        pts.Add(new(w / 2 + x / 17 * (w / 2), h * 0.42 - y / 17 * (h / 2)));
                    }
                    break;
            }
            return pts.ToArray();
        }

        /// <summary>Bas d'un écusson : côtés droits puis courbes jusqu'à la pointe.</summary>
        private static void ShieldBottom(List<OverlayPoint> pts, double w, double h, double from)
        {
            if (from <= 0)
                pts.Add(new(w, h * 0.55));
            for (var i = 1; i < 16; i++)
            {
                var a = i / 16.0;
                if (a > from)
                    pts.Add(new(w - w * 0.5 * a, h * 0.55 + h * 0.45 * Math.Sin(a * Math.PI / 2)));
            }
            pts.Add(new(w / 2, h));
            for (var i = 1; i < 16; i++)
            {
                var a = i / 16.0;
                pts.Add(new(w * 0.5 - w * 0.5 * a, h - h * 0.45 * (1 - Math.Cos(a * Math.PI / 2))));
            }
            pts.Add(new(0, h * 0.55));
        }

        /// <summary>Médaillon à gauche (hauteur entière) réuni au bandeau qui porte le texte.</summary>
        private static OverlayPoint[] BadgeBanner(string? kind, double w, double h)
        {
            var pts = new List<OverlayPoint>(96);
            double top = h * BandTop, bottom = h * BandBottom, end = h * 0.12;

            // Bout droit du bandeau, commun à tous les médaillons.
            void BandEnd()
            {
                Arc(pts, w - end, top + end, end, end, 270, 360, 6);
                Arc(pts, w - end, bottom - end, end, end, 0, 90, 6);
            }

            switch (kind)
            {
                case "Diamond":
                {
                    var c = h / 2;
                    pts.Add(new(c + top, top));
                    BandEnd();
                    pts.AddRange([new(c + (h - bottom), bottom), new(c, h), new(0, h / 2), new(c, 0)]);
                    break;
                }
                case "Shield":
                {
                    var badge = BadgeWidth(kind, h);
                    var from = Math.Asin((BandBottom - 0.55) / 0.45) * 2 / Math.PI;
                    pts.Add(new(badge, top));
                    BandEnd();
                    pts.Add(new(badge * (1 - 0.5 * from), bottom));
                    ShieldBottom(pts, badge, h, from);
                    pts.Add(new(0, 0));
                    pts.Add(new(badge, 0));
                    break;
                }
                default:
                {
                    var r = h / 2;
                    var dy = r - top;
                    var dx = Math.Sqrt(r * r - dy * dy);
                    var angle = Math.Asin(dy / r) * 180 / Math.PI;
                    pts.Add(new(r + dx, top));
                    BandEnd();
                    pts.Add(new(r + dx, bottom));
                    Arc(pts, r, r, r, r, angle, 360 - angle, 48);
                    break;
                }
            }
            return pts.ToArray();
        }

        /// <summary>
        /// Motifs dessinés en couleur d'accent sur le médaillon. Chaque motif est un ensemble de
        /// contours remplis en pair-impair (un anneau = deux cercles).
        /// </summary>
        public static IReadOnlyList<OverlayPoint[][]> Ornaments(string? kind, double w, double h, bool picture = false)
        {
            if (picture || w < 2 || h < 2 || !IsEmblem(kind))
                return [];

            // Dans un bandeau, le motif occupe le médaillon ; sur un badge carré, il coiffe le texte.
            var banner = IsBadgeBanner(kind, w, h);
            var side = banner ? h : Math.Min(w, h);
            var cx = banner ? BadgeWidth(kind, h) / 2 : w / 2;
            var top = (h - side) / 2;
            var scale = banner ? 1.0 : 0.55;
            double Middle(double onBanner) => top + side * (banner ? onBanner : 0.27);
            OverlayPoint[] Centered(string symbol, double width, double height, double cy) =>
                Shift(Symbol(symbol, width * scale, height * scale), cx - width * scale / 2, cy - height * scale / 2);

            if (kind == "Diamond")
                return [[Centered("Diamond", side * 0.42, side * 0.42, Middle(0.5))]];
            if (kind == "Shield")
                return [[Centered("Shield", side * 0.46, side * 0.52, Middle(0.46))]];

            var outer = side * (banner ? 0.43 : 0.45);
            var inner = outer - Math.Max(1.2, side * (banner ? 0.035 : 0.025));
            var ring = new List<OverlayPoint>(49);
            var hole = new List<OverlayPoint>(49);
            Arc(ring, cx, h / 2, outer, outer, 0, 360, 48);
            Arc(hole, cx, h / 2, inner, inner, 0, 360, 48);

            var size = side * 0.48;
            var emblem = kind switch
            {
                "Cross" => Centered("Cross", size * 0.86, size * 1.08, Middle(0.5)),
                "Triangle" => Centered("Triangle", size, size * 0.86, Middle(0.47)),
                "Heart" => Centered("Heart", size, size, Middle(0.5)),
                _ => Centered(kind!, size * 1.08, size * 1.08, Middle(0.52)),
            };
            return [[ring.ToArray(), hole.ToArray()], [emblem]];
        }

        /// <summary>
        /// Bandes d'accent qui épousent le contour : bords en biais, arrondis ou échancrés.
        /// Les emblèmes n'ont pas de bande sur les côtés : leur anneau en tient lieu.
        /// </summary>
        public static IReadOnlyList<OverlayPoint[]> AccentStrips(string? kind, OverlayPoint[] outline, AccentBarSide side, double width)
        {
            var strips = new List<OverlayPoint[]>(2);
            if (outline.Length < 3 || side == AccentBarSide.None || width <= 0)
                return strips;

            if (side is AccentBarSide.Left or AccentBarSide.Right)
            {
                // La bande de côté s'arrête avant la queue, la vague ou le cintre.
                var height = outline.Max(p => p.Y) - outline.Min(p => p.Y);
                var (above, below) = kind switch
                {
                    "Speech" => (0.0, SpeechTail(height)),
                    "WaveBottom" => (0.0, Math.Min(height * 0.12, 14) * 2),
                    "Arch" => (ArchRise(height), 0.0),
                    _ => (0.0, 0.0),
                };
                if (!IsEmblem(kind))
                    AddStrip(strips, outline, side == AccentBarSide.Right, width, above, below, transpose: false);
                return strips;
            }

            var turned = outline.Select(p => new OverlayPoint(p.Y, p.X)).ToArray();
            if (side is AccentBarSide.Top or AccentBarSide.TopBottom)
                AddStrip(strips, turned, false, width, 0, 0, transpose: true);
            if (side is AccentBarSide.Bottom or AccentBarSide.TopBottom)
                AddStrip(strips, turned, true, width, 0, 0, transpose: true);
            return strips;
        }

        /// <summary>Balaye le contour ligne par ligne et garde `width` depuis le bord demandé.</summary>
        private static void AddStrip(List<OverlayPoint[]> strips, OverlayPoint[] outline, bool fromEnd, double width,
            double skipFirst, double skipLast, bool transpose)
        {
            var first = outline.Min(p => p.Y) + skipFirst;
            var last = outline.Max(p => p.Y) - skipLast;
            if (last - first < 1)
                return;

            var steps = (int)Math.Clamp(last - first, 8, 320);
            var rows = Enumerable.Range(0, steps + 1).Select(i => first + (last - first) * i / steps)
                .Concat(outline.Select(p => p.Y))
                .Select(y => Math.Clamp(y, first + 0.01, last - 0.01))
                .Distinct().OrderBy(y => y);

            var edge = new List<OverlayPoint>(steps + 16);
            var inside = new List<OverlayPoint>(steps + 16);
            foreach (var y in rows)
            {
                double min = double.MaxValue, max = double.MinValue;
                for (var i = 0; i < outline.Length; i++)
                {
                    var a = outline[i];
                    var b = outline[(i + 1) % outline.Length];
                    if ((a.Y <= y) == (b.Y <= y))
                        continue;
                    var x = a.X + (y - a.Y) / (b.Y - a.Y) * (b.X - a.X);
                    min = Math.Min(min, x);
                    max = Math.Max(max, x);
                }
                if (max < min)
                    continue;
                var near = fromEnd ? max : min;
                var far = fromEnd ? Math.Max(min, max - width) : Math.Min(max, min + width);
                edge.Add(transpose ? new(y, near) : new(near, y));
                inside.Add(transpose ? new(y, far) : new(far, y));
            }
            if (edge.Count < 2)
                return;
            inside.Reverse();
            edge.AddRange(inside);
            strips.Add(edge.ToArray());
        }

        /// <summary>
        /// Marges intérieures du texte pour une découpe : le texte ne doit jamais déborder
        /// d'un bord en biais ou d'une pointe.
        /// </summary>
        public static (double Left, double Top, double Right, double Bottom) Insets(string? kind, double w, double h, double skewDeg = 0)
        {
            double l = 14, t = 6, r = 14, b = 6;
            if (IsBadgeBanner(kind, w, h))
                return (BadgeWidth(kind, h) + 8, h * BandTop + 1, 14, h * (1 - BandBottom) + 1);
            if (IsEmblem(kind))
            {
                var side = Math.Min(w, h);
                var (across, above, below) = kind == "Diamond" ? (0.2, 0.4, 0.2) : (0.14, 0.44, 0.14);
                var x = (w - side) / 2 + side * across;
                return (x, (h - side) / 2 + side * above, x, (h - side) / 2 + side * below);
            }

            var slant = Clamp(h * Math.Tan(Math.Abs(skewDeg == 0 ? 14 : skewDeg) * Math.PI / 180), w * 0.3);
            switch (kind)
            {
                case "Parallelogram":
                    l += slant; r += slant;
                    break;
                case "Trapezoid":
                case "TrapezoidDown":
                    l += Math.Min(h * 0.3, w * 0.25); r += Math.Min(h * 0.3, w * 0.25);
                    break;
                case "ChevronRight":
                case "ChevronLeft":
                case "Banner":
                    l += Math.Min(h * 0.5, w * 0.25); r += Math.Min(h * 0.5, w * 0.25);
                    break;
                case "Arrow":
                    r += Math.Min(h * 0.5, w * 0.25);
                    break;
                case "Ticket":
                    l += h * 0.2; r += h * 0.2;
                    break;
                case "Ellipse":
                    l = r = w * 0.2; t = b = h * 0.15;
                    break;
                case "Squircle":
                    l = r = Math.Min(h * 0.25, w * 0.15) + 10;
                    break;
                case "Hexagon":
                    l = r = Math.Min(h / 2, w * 0.25) * 0.8 + 8; t = b = 5;
                    break;
                case "Octagon":
                    l = r = Math.Min(h, w) * 0.29 * 0.6 + 12;
                    break;
                case "Speech":
                    t = 3; b = 3 + SpeechTail(h);
                    break;
                case "WaveBottom":
                    t = 4; b = 3 + Math.Min(h * 0.12, 14);
                    break;
                case "Arch":
                    t = 4 + ArchRise(h) * 0.7; b = 4;
                    break;
            }
            return (l, t, r, b);
        }

        private static double SpeechTail(double h) => Clamp(h * 0.16, 18);

        private static double ArchRise(double h) => Clamp(h * 0.2, 18);

        private static OverlayPoint[] Shift(OverlayPoint[] points, double x, double y) =>
            points.Select(p => new OverlayPoint(p.X + x, p.Y + y)).ToArray();

        /// <summary>Coin « squircle » : plus plein qu'un quart de cercle.</summary>
        private static void SuperCorner(List<OverlayPoint> pts, double cx, double cy, double r, double fromDeg)
        {
            for (var i = 0; i <= 16; i++)
            {
                var a = (fromDeg + 90.0 * i / 16) * Math.PI / 180;
                var c = Math.Cos(a);
                var s = Math.Sin(a);
                pts.Add(new(cx + r * Math.Sign(c) * Math.Pow(Math.Abs(c), 0.6), cy + r * Math.Sign(s) * Math.Pow(Math.Abs(s), 0.6)));
            }
        }

        private static double Clamp(double value, double max) => Math.Max(0, Math.Min(value, max));

        private static void RoundedRect(List<OverlayPoint> pts, double w, double h, double tl, double tr, double br, double bl)
        {
            if (tl > 0) Arc(pts, tl, tl, tl, tl, 180, 270, 10); else pts.Add(new(0, 0));
            if (tr > 0) Arc(pts, w - tr, tr, tr, tr, 270, 360, 10); else pts.Add(new(w, 0));
            if (br > 0) Arc(pts, w - br, h - br, br, br, 0, 90, 10); else pts.Add(new(w, h));
            if (bl > 0) Arc(pts, bl, h - bl, bl, bl, 90, 180, 10); else pts.Add(new(0, h));
        }

        private static void Arc(List<OverlayPoint> pts, double cx, double cy, double rx, double ry,
            double fromDeg, double toDeg, int steps)
        {
            for (var i = 0; i <= steps; i++)
            {
                var a = (fromDeg + (toDeg - fromDeg) * i / steps) * Math.PI / 180;
                pts.Add(new(cx + rx * Math.Cos(a), cy + ry * Math.Sin(a)));
            }
        }

        private static void Star(List<OverlayPoint> pts, double w, double h, int points, double inner)
        {
            for (var i = 0; i < points * 2; i++)
            {
                var a = -Math.PI / 2 + i * Math.PI / points;
                var k = i % 2 == 0 ? 0.49 : 0.49 * inner;
                pts.Add(new(w / 2 + w * k * Math.Cos(a), h / 2 + h * k * Math.Sin(a)));
            }
        }
    }

    /// <summary>Textes dynamiques : horloge, compte à rebours, chronomètre.</summary>
    public static class OverlayText
    {
        public const string TimeToken = "{time}";

        /// <summary>Texte à afficher maintenant pour cette source.</summary>
        public static string Resolve(StudioSource source, DateTime nowLocal, DateTime? stopwatchStartLocal)
        {
            var template = string.IsNullOrWhiteSpace(source.TextContent) ? source.Name : source.TextContent;
            string? value = source.DynamicKind switch
            {
                "clock" => nowLocal.ToString(source.ClockShowSeconds ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture),
                "countdown" => Duration(source.CountdownTarget.HasValue ? source.CountdownTarget.Value - nowLocal : TimeSpan.Zero),
                "stopwatch" => Duration(stopwatchStartLocal.HasValue ? nowLocal - stopwatchStartLocal.Value : TimeSpan.Zero),
                _ => null,
            };
            if (value == null)
                return template;
            if (string.IsNullOrWhiteSpace(template) || template == source.Name)
                return value;
            return template.Contains(TimeToken, StringComparison.Ordinal)
                ? template.Replace(TimeToken, value, StringComparison.Ordinal)
                : $"{template} {value}";
        }

        public static string Duration(TimeSpan span)
        {
            if (span < TimeSpan.Zero)
                span = TimeSpan.Zero;
            return span.TotalHours >= 1
                ? $"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}"
                : $"{span.Minutes:00}:{span.Seconds:00}";
        }

        /// <summary>Texte partiellement révélé (machine à écrire).</summary>
        public static string Reveal(string text, double reveal)
        {
            if (reveal >= 0.999 || string.IsNullOrEmpty(text))
                return text;
            var count = (int)Math.Round(text.Length * Math.Clamp(reveal, 0, 1));
            return text[..count];
        }
    }

    /// <summary>
    /// Suivi des entrées et sorties d'habillages pour UN moteur de rendu (aperçu ou antenne) :
    /// chaque moteur rejoue l'entrée quand un habillage lui arrive, et garde un habillage
    /// retiré le temps de son animation de sortie.
    /// </summary>
    public sealed class OverlayLifecycle
    {
        private readonly Dictionary<string, long> _enteredAt = new();
        private readonly Dictionary<string, long> _exitingSince = new();
        private readonly Dictionary<string, StudioSource> _exitingSources = new();

        public sealed record Entry(StudioSource Source, bool Exiting, long Since);

        /// <summary>
        /// Habillages à dessiner maintenant : ceux qui sont visibles, plus ceux qui viennent
        /// d'être retirés et jouent encore leur sortie.
        /// <paramref name="items"/> donne la visibilité telle qu'elle était au dernier
        /// rafraîchissement de CE moteur : l'antenne ne change pas tant que la régie ne l'a
        /// pas demandé (« Afficher » va d'abord à l'aperçu, puis la transition).
        /// </summary>
        public List<Entry> Snapshot(IReadOnlyList<(StudioSource Source, bool Visible)> items, long nowMs)
        {
            var result = new List<Entry>();
            var seen = new HashSet<string>();
            foreach (var (source, visible) in items)
            {
                if (!GraphicPlacement.IsGraphic(source))
                    continue;
                seen.Add(source.Id);
                if (visible)
                {
                    _exitingSince.Remove(source.Id);
                    _exitingSources.Remove(source.Id);
                    if (!_enteredAt.ContainsKey(source.Id))
                        _enteredAt[source.Id] = nowMs;
                    result.Add(new Entry(source, false, _enteredAt[source.Id]));
                }
                else if (_enteredAt.Remove(source.Id))
                {
                    _exitingSince[source.Id] = nowMs;
                    _exitingSources[source.Id] = source;
                }
            }

            // Une source supprimée de la scène pendant qu'elle était affichée sort aussi.
            foreach (var id in new List<string>(_enteredAt.Keys))
            {
                if (seen.Contains(id))
                    continue;
                _enteredAt.Remove(id);
            }

            foreach (var pair in new List<KeyValuePair<string, long>>(_exitingSince))
            {
                var source = _exitingSources[pair.Key];
                var exit = GraphicPresetCatalog.FindExitMotion(source);
                if (nowMs - pair.Value > Math.Max(0, exit.DurationMs) + 40)
                {
                    _exitingSince.Remove(pair.Key);
                    _exitingSources.Remove(pair.Key);
                    continue;
                }
                result.Add(new Entry(source, true, pair.Value));
            }
            return result;
        }

        /// <summary>État d'animation d'une entrée à l'instant nowMs.</summary>
        public static OverlayMotionState StateOf(Entry entry, long nowMs)
        {
            var motion = entry.Exiting
                ? GraphicPresetCatalog.FindExitMotion(entry.Source)
                : GraphicPresetCatalog.FindMotion(entry.Source.MotionPresetId, entry.Source.Motion);
            return OverlayMotion.Evaluate(motion.Kind, motion.EasingKind, motion.DurationMs, nowMs - entry.Since, entry.Exiting);
        }

        /// <summary>Tout est-il au repos (aucune animation en cours) ?</summary>
        public bool IsIdle(long nowMs) => _exitingSince.Count == 0;
    }
}

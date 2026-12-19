using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using EeccStudio.Core.Graphics;
using EeccStudio.Core.Models;

namespace EeccStudio;

/// <summary>
/// Rendu WPF des habillages (aperçu, programme à l'écran, vignettes).
/// Chaque image est calculée à partir du temps écoulé avec le même moteur que
/// l'antenne (OverlayMotion / OverlayGeometry) : entrée, sortie, texte défilant,
/// horloge et compte à rebours restent identiques à ce qui part en direct.
/// </summary>
public sealed class OverlayPlayback
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private OverlayLifecycle _life = new();
    private readonly Dictionary<string, OverlayVisual> _visuals = new();
    private List<(StudioSource Source, bool Visible)> _items = [];
    private Canvas? _canvas;
    private bool _hooked;

    /// <summary>Facteur appliqué aux tailles de texte (vignettes plus petites que l'aperçu).</summary>
    public double FontScale { get; set; } = 1.0;

    /// <summary>Oublie les entrées déjà jouées : la prochaine peinture rejoue l'animation d'entrée.</summary>
    public void ResetAnimations() => _life = new OverlayLifecycle();

    public void Stop()
    {
        Unhook();
        _canvas?.Children.Clear();
        _visuals.Clear();
        _items = [];
    }

    /// <summary>
    /// Rafraîchit les habillages affichés. La visibilité est figée à cet instant :
    /// ce moteur ne change plus tant qu'on ne le repeint pas (règle aperçu → transition).
    /// </summary>
    public void Paint(Canvas canvas, IEnumerable<StudioSource> sources)
    {
        if (!ReferenceEquals(_canvas, canvas))
        {
            _canvas?.Children.Clear();
            _visuals.Clear();
        }
        _canvas = canvas;
        _items = sources.Select(s => (s, s.IsVisible)).ToList();
        foreach (var (source, _) in _items)
        {
            if (GraphicPlacement.IsGraphic(source))
                GraphicPlacement.Ensure(source);
        }

        // Les réglages (style, forme, taille…) ont pu changer : on reconstruit.
        canvas.Children.Clear();
        _visuals.Clear();
        RenderFrame();
        Hook();
    }

    private void Hook()
    {
        if (_hooked) return;
        CompositionTarget.Rendering += OnRendering;
        _hooked = true;
    }

    private void Unhook()
    {
        if (!_hooked) return;
        CompositionTarget.Rendering -= OnRendering;
        _hooked = false;
    }

    private void OnRendering(object? sender, EventArgs e) => RenderFrame();

    private void RenderFrame()
    {
        var canvas = _canvas;
        if (canvas == null)
            return;
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (width < 8 || height < 8)
            return;

        var now = Environment.TickCount64;
        var entries = _life.Snapshot(_items, now);
        var alive = new HashSet<string>();
        var needsFrames = false;

        foreach (var entry in entries)
        {
            var key = entry.Source.Id;
            alive.Add(key);
            if (!_visuals.TryGetValue(key, out var visual) || visual.CanvasWidth != width || visual.CanvasHeight != height)
            {
                if (visual != null)
                    canvas.Children.Remove(visual.Outer);
                visual = OverlayVisual.Build(entry.Source, width, height, FontScale);
                _visuals[key] = visual;
                canvas.Children.Add(visual.Outer);
            }

            var state = OverlayLifecycle.StateOf(entry, now);
            needsFrames |= visual.Apply(state, now);
            var settled = !entry.Exiting && state.Alpha >= 0.999 && state.ScaleX >= 0.999 && state.ScaleY >= 0.999
                && Math.Abs(state.OffsetX) < 0.0001 && Math.Abs(state.OffsetY) < 0.0001 && state.WipeVisible >= 0.999
                && state.TextReveal >= 0.999 && Math.Abs(state.RotateDeg) < 0.01;
            needsFrames |= !settled;
        }

        foreach (var key in _visuals.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            canvas.Children.Remove(_visuals[key].Outer);
            _visuals.Remove(key);
        }

        // Plus rien ne bouge (ni entrée, ni sortie, ni défilement, ni horloge) : on économise le processeur.
        if (!needsFrames)
            Unhook();
    }

    /// <summary>Élément figé (état final) pour une vignette ou un export.</summary>
    public static FrameworkElement BuildStatic(StudioSource source, double canvasWidth, double canvasHeight, double fontScale)
    {
        GraphicPlacement.Ensure(source);
        var visual = OverlayVisual.Build(source, canvasWidth, canvasHeight, fontScale);
        visual.Apply(OverlayMotionState.Shown, Environment.TickCount64);
        return visual.Outer;
    }

    // ------------------------------------------------------------------

    private sealed class OverlayVisual
    {
        public required Grid Outer { get; init; }
        public required StudioSource Source { get; init; }
        public required double CanvasWidth { get; init; }
        public required double CanvasHeight { get; init; }
        public required double BoxWidth { get; init; }
        public required double BoxHeight { get; init; }
        public required double BaseOpacity { get; init; }
        public required ScaleTransform Scale { get; init; }
        public required RotateTransform Rotate { get; init; }
        public required TranslateTransform Translate { get; init; }
        public TextBlock? Title { get; init; }
        public string FullText { get; set; } = "";
        public bool Uppercase { get; init; }
        public Canvas? TickerStrip { get; init; }
        public double TickerTextWidth { get; init; }
        public long BornAt { get; init; }

        public static OverlayVisual Build(StudioSource source, double canvasWidth, double canvasHeight, double fontScale)
        {
            var w = Math.Max(24, canvasWidth * source.WidthPercent / 100);
            var h = Math.Max(16, canvasHeight * source.HeightPercent / 100);
            var style = GraphicPresetCatalog.FindStyle(source.StylePresetId, source.TextStyle);
            var shape = GraphicPresetCatalog.FindShape(source.ShapePresetId, source.Shape);
            var isImage = source.Type == SourceType.Image;
            var isTicker = source.Type == SourceType.ScrollingTicker;

            var polygon = OverlayGeometry.Build(shape.GeometryKind, w, h, shape.CornerRadius, shape.SkewDeg);
            var geometry = ToGeometry(polygon);

            var scale = new ScaleTransform(1, 1);
            var rotate = new RotateTransform(0);
            var translate = new TranslateTransform(0, 0);
            var group = new TransformGroup();
            group.Children.Add(scale);
            group.Children.Add(rotate);
            group.Children.Add(translate);

            var outer = new Grid
            {
                Width = w,
                Height = h,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = group,
                SnapsToDevicePixels = true,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(outer, canvasWidth * source.XPercent / 100);
            Canvas.SetTop(outer, canvasHeight * source.YPercent / 100);

            var shadow = ShadowFor(style, isImage);
            if (shadow != null)
                outer.Effect = shadow;

            var inner = new Grid { Width = w, Height = h, Clip = geometry };
            outer.Children.Add(inner);

            // Fond et bordure suivent exactement la découpe.
            var fill = isImage || style.NoBackground
                ? (Brush)Brushes.Transparent
                : new LinearGradientBrush(Hex(style.BgStartHex), Hex(style.BgEndHex), style.GradientAngle);
            var path = new System.Windows.Shapes.Path
            {
                Data = geometry,
                Fill = fill,
                Stroke = !isImage && style.BorderWidth > 0 ? new SolidColorBrush(Hex(style.BorderHex)) : null,
                // La moitié extérieure du trait est coupée par la découpe : on double l'épaisseur.
                StrokeThickness = !isImage && style.BorderWidth > 0 ? style.BorderWidth * 2 : 0,
            };
            inner.Children.Add(path);

            if (!isImage && style.AccentBar != AccentBarSide.None)
                inner.Children.Add(AccentBars(style, w, h));

            if (isImage)
            {
                inner.Children.Add(ImageOf(source));
                return new OverlayVisual
                {
                    Outer = outer,
                    Source = source,
                    CanvasWidth = canvasWidth,
                    CanvasHeight = canvasHeight,
                    BoxWidth = w,
                    BoxHeight = h,
                    BaseOpacity = Math.Clamp(source.Opacity, 0.05, 1),
                    Scale = scale,
                    Rotate = rotate,
                    Translate = translate,
                    BornAt = Environment.TickCount64,
                };
            }

            var (il, it, ir, ib) = OverlayGeometry.Insets(shape.GeometryKind, w, h, shape.SkewDeg);
            if (style.AccentBar is AccentBarSide.Left) il += style.AccentWidth;
            if (style.AccentBar is AccentBarSide.Right) ir += style.AccentWidth;

            var fontSize = (source.FontSize > 0 ? source.FontSize : DefaultSize(style.BaseStyle)) * fontScale;
            var full = DisplayText(source, DateTime.Now);
            var title = new TextBlock
            {
                Text = style.Uppercase ? full.ToUpper(French) : full,
                FontFamily = new FontFamily(style.FontFamily),
                FontSize = Math.Max(6, fontSize),
                FontWeight = style.Bold ? FontWeights.Bold : FontWeights.Normal,
                FontStyle = style.Italic ? FontStyles.Italic : FontStyles.Normal,
                Foreground = new SolidColorBrush(Hex(style.TextHex)),
                TextAlignment = style.CenterText ? TextAlignment.Center : TextAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = isTicker ? TextWrapping.NoWrap : TextWrapping.Wrap,
                TextTrimming = isTicker ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            };
            if (style.TextShadow)
            {
                title.Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 8, ShadowDepth = 2, Opacity = 0.9 };
            }

            if (isTicker)
            {
                title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var strip = new Canvas { ClipToBounds = true, Margin = new Thickness(il, 0, ir, 0) };
                Canvas.SetTop(title, Math.Max(0, (h - title.DesiredSize.Height) / 2));
                strip.Children.Add(title);
                inner.Children.Add(strip);
                return new OverlayVisual
                {
                    Outer = outer,
                    Source = source,
                    CanvasWidth = canvasWidth,
                    CanvasHeight = canvasHeight,
                    BoxWidth = w,
                    BoxHeight = h,
                    BaseOpacity = Math.Clamp(source.Opacity, 0.05, 1),
                    Scale = scale,
                    Rotate = rotate,
                    Translate = translate,
                    Title = title,
                    FullText = title.Text,
                    Uppercase = style.Uppercase,
                    TickerStrip = strip,
                    TickerTextWidth = Math.Max(1, title.DesiredSize.Width),
                    BornAt = Environment.TickCount64,
                };
            }

            var content = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(il, it, ir, ib),
            };
            content.Children.Add(title);
            if (!string.IsNullOrWhiteSpace(source.SecondaryText))
            {
                var subText = style.Uppercase ? source.SecondaryText.ToUpper(French) : source.SecondaryText;
                content.Children.Add(new TextBlock
                {
                    Text = subText,
                    FontFamily = title.FontFamily,
                    FontSize = Math.Max(6, fontSize * 0.72),
                    FontStyle = title.FontStyle,
                    Foreground = new SolidColorBrush(Hex(style.SubTextHex)),
                    TextAlignment = title.TextAlignment,
                    TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 3 * fontScale, 0, 0),
                    Effect = style.TextShadow ? new DropShadowEffect { Color = Colors.Black, BlurRadius = 6, ShadowDepth = 1, Opacity = 0.85 } : null,
                });
            }
            inner.Children.Add(content);

            return new OverlayVisual
            {
                Outer = outer,
                Source = source,
                CanvasWidth = canvasWidth,
                CanvasHeight = canvasHeight,
                BoxWidth = w,
                BoxHeight = h,
                BaseOpacity = Math.Clamp(source.Opacity, 0.05, 1),
                Scale = scale,
                Rotate = rotate,
                Translate = translate,
                Title = title,
                FullText = title.Text,
                Uppercase = style.Uppercase,
                BornAt = Environment.TickCount64,
            };
        }

        /// <summary>Applique l'état d'animation ; renvoie true si l'élément doit être redessiné à l'image suivante.</summary>
        public bool Apply(OverlayMotionState state, long nowMs)
        {
            var keepAnimating = false;
            Outer.Opacity = BaseOpacity * Math.Clamp(state.Alpha, 0, 1);
            Scale.ScaleX = state.ScaleX;
            Scale.ScaleY = state.ScaleY;
            Rotate.Angle = state.RotateDeg;
            Translate.X = state.OffsetX * BoxWidth;
            Translate.Y = state.OffsetY * BoxHeight;
            Outer.OpacityMask = WipeMask(state.Wipe, state.WipeVisible);

            if (Title != null)
            {
                if (!string.IsNullOrEmpty(Source.DynamicKind))
                {
                    var text = DisplayText(Source, DateTime.Now);
                    FullText = Uppercase ? text.ToUpper(French) : text;
                    keepAnimating = true;
                }
                var shown = OverlayText.Reveal(FullText, state.TextReveal);
                if (!ReferenceEquals(Title.Text, shown) && Title.Text != shown)
                    Title.Text = shown;
            }

            if (TickerStrip != null && Title != null)
            {
                var visibleWidth = Math.Max(1, TickerStrip.ActualWidth > 0 ? TickerStrip.ActualWidth : BoxWidth);
                var travel = visibleWidth + TickerTextWidth;
                var speed = Math.Max(20, Source.ScrollSpeed);
                var shift = ((nowMs - BornAt) / 1000.0 * speed) % travel;
                Canvas.SetLeft(Title, visibleWidth - shift);
                keepAnimating = true;
            }
            return keepAnimating;
        }

        private static Brush? WipeMask(OverlayWipe wipe, double visible)
        {
            if (wipe == OverlayWipe.None || visible >= 0.999)
                return null;
            var v = Math.Clamp(visible, 0, 1);
            var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.RelativeToBoundingBox };
            switch (wipe)
            {
                case OverlayWipe.LeftToRight:
                    brush.StartPoint = new Point(0, 0.5); brush.EndPoint = new Point(1, 0.5);
                    Stops(brush, (0, true), (v, true), (v, false), (1, false));
                    break;
                case OverlayWipe.RightToLeft:
                    brush.StartPoint = new Point(1, 0.5); brush.EndPoint = new Point(0, 0.5);
                    Stops(brush, (0, true), (v, true), (v, false), (1, false));
                    break;
                case OverlayWipe.BottomToTop:
                    brush.StartPoint = new Point(0.5, 1); brush.EndPoint = new Point(0.5, 0);
                    Stops(brush, (0, true), (v, true), (v, false), (1, false));
                    break;
                case OverlayWipe.TopToBottom:
                    brush.StartPoint = new Point(0.5, 0); brush.EndPoint = new Point(0.5, 1);
                    Stops(brush, (0, true), (v, true), (v, false), (1, false));
                    break;
                default: // FromCenter
                    brush.StartPoint = new Point(0, 0.5); brush.EndPoint = new Point(1, 0.5);
                    var a = 0.5 - v / 2;
                    var b = 0.5 + v / 2;
                    Stops(brush, (0, false), (a, false), (a, true), (b, true), (b, false), (1, false));
                    break;
            }
            return brush;
        }

        private static void Stops(LinearGradientBrush brush, params (double Offset, bool Visible)[] stops)
        {
            foreach (var (offset, visible) in stops)
                brush.GradientStops.Add(new GradientStop(visible ? Colors.Black : Colors.Transparent, offset));
        }
    }

    // ------------------------------------------------------------------

    private static string DisplayText(StudioSource source, DateTime now)
    {
        var text = OverlayText.Resolve(source, now, source.StopwatchStartedAt);
        return string.IsNullOrWhiteSpace(text) ? source.Name : text;
    }

    private static Geometry ToGeometry(OverlayPoint[] points)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(points[0].X, points[0].Y), true, true);
            for (var i = 1; i < points.Length; i++)
                ctx.LineTo(new Point(points[i].X, points[i].Y), true, true);
        }
        geo.Freeze();
        return geo;
    }

    private static UIElement AccentBars(GraphicStylePreset style, double w, double h)
    {
        var bars = new Canvas { Width = w, Height = h, IsHitTestVisible = false };
        var brush = new SolidColorBrush(Hex(style.AccentHex));
        var a = Math.Max(1, style.AccentWidth);

        void Bar(double x, double y, double bw, double bh)
        {
            var rect = new Rectangle { Width = bw, Height = bh, Fill = brush };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            bars.Children.Add(rect);
        }

        switch (style.AccentBar)
        {
            case AccentBarSide.Left: Bar(0, 0, a, h); break;
            case AccentBarSide.Right: Bar(w - a, 0, a, h); break;
            case AccentBarSide.Top: Bar(0, 0, w, a); break;
            case AccentBarSide.Bottom: Bar(0, h - a, w, a); break;
            case AccentBarSide.TopBottom: Bar(0, 0, w, a); Bar(0, h - a, w, a); break;
        }
        return bars;
    }

    private static Effect? ShadowFor(GraphicStylePreset style, bool isImage) => style.Shadow switch
    {
        OverlayShadow.Soft => new DropShadowEffect { Color = Colors.Black, BlurRadius = 16, ShadowDepth = 3, Opacity = 0.55 },
        OverlayShadow.Glow when !isImage => new DropShadowEffect { Color = Hex(style.AccentHex), BlurRadius = 20, ShadowDepth = 0, Opacity = 0.95 },
        OverlayShadow.Hard => new DropShadowEffect { Color = Colors.Black, BlurRadius = 0, ShadowDepth = 5, Opacity = 0.6 },
        _ => null,
    };

    public static Color Hex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return Colors.Transparent;
        try
        {
            var obj = ColorConverter.ConvertFromString(hex.Trim());
            return obj is Color c ? c : Colors.Transparent;
        }
        catch
        {
            return Colors.Transparent;
        }
    }

    private static double DefaultSize(GraphicTextStyle style) => style switch
    {
        GraphicTextStyle.Title => 30,
        GraphicTextStyle.Verse => 20,
        GraphicTextStyle.Outline => 24,
        _ => 16,
    };

    private static readonly Dictionary<string, BitmapImage> ImageCache = new(StringComparer.OrdinalIgnoreCase);

    private static UIElement ImageOf(StudioSource source)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(source.ImagePath) && File.Exists(source.ImagePath))
            {
                var full = System.IO.Path.GetFullPath(source.ImagePath);
                if (!ImageCache.TryGetValue(full, out var bmp))
                {
                    bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(full);
                    bmp.EndInit();
                    bmp.Freeze();
                    ImageCache[full] = bmp;
                }

                var image = new Image
                {
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Source = bmp,
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                return image;
            }
        }
        catch
        {
            // Le fichier illisible reste un cadre nommé.
        }

        return new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(source.Name) ? "Image" : source.Name,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };
    }
}

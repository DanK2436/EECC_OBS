using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EeccStudio.Core.Models;

namespace EeccStudio;

public sealed class OverlayPlayback
{
    private readonly List<DispatcherTimer> _timers = [];

    public void Stop()
    {
        foreach (var timer in _timers)
            timer.Stop();
        _timers.Clear();
    }

    public void Paint(Canvas canvas, IEnumerable<StudioSource> sources)
    {
        Stop();
        canvas.Children.Clear();
        var width = canvas.ActualWidth;
        var height = canvas.ActualHeight;
        if (width < 8 || height < 8)
            return;

        foreach (var source in sources)
        {
            if (!source.IsVisible || !GraphicPlacement.IsGraphic(source))
                continue;
            GraphicPlacement.Ensure(source);
            var box = Build(source, width, height);
            canvas.Children.Add(box);
            Play(source, box);
        }
    }

    private static FrameworkElement Build(StudioSource source, double canvasWidth, double canvasHeight)
    {
        var boxWidth = Math.Max(24, canvasWidth * source.WidthPercent / 100);
        var boxHeight = Math.Max(18, canvasHeight * source.HeightPercent / 100);
        var stylePreset = GraphicPresetCatalog.FindStyle(source.StylePresetId, source.TextStyle);
        var shapePreset = GraphicPresetCatalog.FindShape(source.ShapePresetId, source.Shape);
        var motionPreset = GraphicPresetCatalog.FindMotion(source.MotionPresetId, source.Motion);

        var isImage = source.Type == SourceType.Image;
        var baseOpacity = isImage ? Math.Clamp(source.Opacity, 0.05, 1) : Math.Clamp(source.Opacity * stylePreset.GlassOpacity, 0.05, 1);

        var host = new Border
        {
            Width = boxWidth,
            Height = boxHeight,
            Opacity = baseOpacity,
            ClipToBounds = true,
            CornerRadius = Radius(shapePreset, boxWidth, boxHeight),
            Background = isImage ? Brushes.Transparent : BrushFor(source, stylePreset),
            BorderBrush = isImage ? Brushes.Transparent : BorderFor(source, stylePreset),
            BorderThickness = isImage ? new Thickness(0) : BorderThicknessFor(source, shapePreset),
            Padding = isImage ? new Thickness(0) : new Thickness(14, 7, 14, 7),
            SnapsToDevicePixels = true,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };

        if (Math.Abs(shapePreset.SkewDeg) > 0.1)
            host.RenderTransform = new SkewTransform(shapePreset.SkewDeg, 0);

        if (!isImage && stylePreset.HasGlow)
        {
            host.Effect = new DropShadowEffect
            {
                Color = ParseColor(stylePreset.AccentHex, Colors.Black),
                BlurRadius = 12,
                ShadowDepth = 2,
                Opacity = 0.72,
            };
        }

        // Découpe géométrique radicale et exacte pour TOUTES les formes (surtout pour les images)
        var clipGeo = BuildShapeGeometry(shapePreset, boxWidth, boxHeight);
        if (clipGeo != null)
            host.Clip = clipGeo;

        Canvas.SetLeft(host, canvasWidth * source.XPercent / 100);
        Canvas.SetTop(host, canvasHeight * source.YPercent / 100);

        if (isImage)
        {
            host.Child = ImageOf(source);
            return host;
        }

        var isScroll = motionPreset.BaseMotion == GraphicMotion.Scroll || source.Motion == GraphicMotion.Scroll;
        var title = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(source.TextContent) ? source.Name : source.TextContent,
            FontFamily = new FontFamily(stylePreset.FontFamily),
            FontSize = source.FontSize > 0 ? source.FontSize : DefaultSize(stylePreset.BaseStyle),
            FontWeight = stylePreset.BaseStyle == GraphicTextStyle.Verse ? FontWeights.Normal : FontWeights.Bold,
            FontStyle = stylePreset.BaseStyle == GraphicTextStyle.Verse ? FontStyles.Italic : FontStyles.Normal,
            Foreground = new SolidColorBrush(ParseColor(stylePreset.TextHex, Colors.White)),
            TextWrapping = isScroll ? TextWrapping.NoWrap : TextWrapping.Wrap,
            TextAlignment = stylePreset.BaseStyle is GraphicTextStyle.Verse or GraphicTextStyle.Title ? TextAlignment.Center : TextAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (stylePreset.BaseStyle is GraphicTextStyle.Outline or GraphicTextStyle.Title)
        {
            title.Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = stylePreset.BaseStyle == GraphicTextStyle.Outline ? 2 : 8,
                ShadowDepth = 0,
                Opacity = 0.9,
            };
        }

        if (isScroll)
        {
            var strip = new Canvas { Height = boxHeight, ClipToBounds = true };
            Canvas.SetTop(title, Math.Max(2, (boxHeight - title.FontSize * 1.4) / 2 - 4));
            strip.Children.Add(title);
            host.Child = strip;
            host.Tag = title;
            return host;
        }

        if (string.IsNullOrWhiteSpace(source.SecondaryText))
        {
            host.Child = title;
            host.Tag = title;
            return host;
        }

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var sub = new TextBlock
        {
            Text = source.SecondaryText,
            FontFamily = title.FontFamily,
            FontSize = Math.Max(11, title.FontSize - 4),
            Foreground = new SolidColorBrush(ParseColor(stylePreset.AccentHex, Color.FromRgb(0xCB, 0xD5, 0xE1))),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = title.TextAlignment,
            Margin = new Thickness(0, 3, 0, 0),
        };
        stack.Children.Add(title);
        stack.Children.Add(sub);
        host.Child = stack;
        host.Tag = title;
        return host;
    }

    private static Geometry? BuildShapeGeometry(GraphicShapePreset shape, double w, double h)
    {
        if (w <= 2 || h <= 2) return null;

        switch (shape.GeometryKind)
        {
            case "Ellipse":
                return new EllipseGeometry(new Point(w / 2, h / 2), w / 2, h / 2);

            case "Pill":
                var pr = Math.Min(w, h) / 2;
                return new RectangleGeometry(new Rect(0, 0, w, h), pr, pr);

            case "Rounded":
                var rr = Math.Min(shape.CornerRadius > 0 ? shape.CornerRadius : 12, Math.Min(w, h) / 2);
                return new RectangleGeometry(new Rect(0, 0, w, h), rr, rr);

            case "Chamfer":
                var c = Math.Min(18, Math.Min(w, h) * 0.25);
                return Polygon(
                    new Point(c, 0), new Point(w - c, 0), new Point(w, c), new Point(w, h - c),
                    new Point(w - c, h), new Point(c, h), new Point(0, h - c), new Point(0, c));

            case "CutDiag":
                var d = Math.Min(24, Math.Min(w, h) * 0.35);
                return Polygon(
                    new Point(d, 0), new Point(w, 0), new Point(w, h - d),
                    new Point(w - d, h), new Point(0, h), new Point(0, d));

            case "Diamond":
                return Polygon(new Point(w / 2, 0), new Point(w, h / 2), new Point(w / 2, h), new Point(0, h / 2));

            case "Triangle":
                return Polygon(new Point(w / 2, 0), new Point(w, h), new Point(0, h));

            case "Hexagon":
                return Polygon(
                    new Point(w * 0.25, 0), new Point(w * 0.75, 0), new Point(w, h * 0.5),
                    new Point(w * 0.75, h), new Point(w * 0.25, h), new Point(0, h * 0.5));

            case "Octagon":
                return Polygon(
                    new Point(w * 0.29, 0), new Point(w * 0.71, 0), new Point(w, h * 0.29), new Point(w, h * 0.71),
                    new Point(w * 0.71, h), new Point(w * 0.29, h), new Point(0, h * 0.71), new Point(0, h * 0.29));

            case "Pentagon":
                return Polygon(
                    new Point(w * 0.5, 0), new Point(w, h * 0.38), new Point(w * 0.81, h),
                    new Point(w * 0.19, h), new Point(0, h * 0.38));

            case "Shield":
                return Polygon(
                    new Point(0, 0), new Point(w, 0), new Point(w, h * 0.62),
                    new Point(w * 0.5, h), new Point(0, h * 0.62));

            case "ChevronRight":
                var ch = Math.Min(w * 0.22, h * 0.5);
                return Polygon(
                    new Point(0, 0), new Point(w - ch, 0), new Point(w, h * 0.5),
                    new Point(w - ch, h), new Point(0, h), new Point(ch, h * 0.5));

            case "Star":
                return BuildStar(w, h, 5);

            case "Arch":
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(new Point(0, h), true, true);
                    ctx.LineTo(new Point(0, h * 0.45), true, false);
                    ctx.ArcTo(new Point(w, h * 0.45), new Size(w * 0.5, h * 0.45), 0, false, SweepDirection.Clockwise, true, false);
                    ctx.LineTo(new Point(w, h), true, false);
                }
                geo.Freeze();
                return geo;

            default:
                return new RectangleGeometry(new Rect(0, 0, w, h));
        }
    }

    private static StreamGeometry Polygon(params Point[] pts)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pts[0], true, true);
            for (int i = 1; i < pts.Length; i++)
                ctx.LineTo(pts[i], true, false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildStar(double w, double h, int points)
    {
        var cx = w / 2;
        var cy = h / 2;
        var rxOuter = w * 0.49;
        var ryOuter = h * 0.49;
        var rxInner = w * 0.20;
        var ryInner = h * 0.20;
        var list = new List<Point>(points * 2);
        for (int i = 0; i < points * 2; i++)
        {
            double angle = -Math.PI / 2 + i * Math.PI / points;
            double rx = (i % 2 == 0) ? rxOuter : rxInner;
            double ry = (i % 2 == 0) ? ryOuter : ryInner;
            list.Add(new Point(cx + rx * Math.Cos(angle), cy + ry * Math.Sin(angle)));
        }
        return Polygon(list.ToArray());
    }

    private void Play(StudioSource source, FrameworkElement host)
    {
        var preset = GraphicPresetCatalog.FindMotion(source.MotionPresetId, source.Motion);
        var duration = TimeSpan.FromMilliseconds(Math.Max(220, preset.DurationMs));
        IEasingFunction ease = preset.EasingKind switch
        {
            "BackOut" => new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 },
            "ElasticOut" => new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 1, Springiness = 5 },
            "QuintOut" => new QuinticEase { EasingMode = EasingMode.EaseOut },
            "ExpoOut" => new ExponentialEase { EasingMode = EasingMode.EaseOut },
            "SineInOut" => new SineEase { EasingMode = EasingMode.EaseInOut },
            _ => new CubicEase { EasingMode = EasingMode.EaseOut },
        };

        switch (preset.BaseMotion)
        {
            case GraphicMotion.Scroll:
                Scroll(source, host);
                break;
            case GraphicMotion.Fade:
                AnimateOpacity(host, 0.15, host.Opacity, Math.Max(0.5, duration.TotalSeconds), autoReverse: true);
                break;
            case GraphicMotion.Slide:
                SlideFrom(host, -Math.Min(110, host.Width * 0.45), 0, duration, ease);
                break;
            case GraphicMotion.SlideRight:
                SlideFrom(host, Math.Min(110, host.Width * 0.45), 0, duration, ease);
                break;
            case GraphicMotion.SlideUp:
                SlideFrom(host, 0, Math.Min(70, host.Height * 0.8), duration, ease);
                break;
            case GraphicMotion.SoftZoom:
                var scale = new ScaleTransform(preset.ScaleFrom, preset.ScaleFrom);
                host.RenderTransform = scale;
                host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, host.Opacity, duration));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, duration) { EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, duration) { EasingFunction = ease });
                break;
            case GraphicMotion.CurtainReveal:
                host.Clip = new RectangleGeometry(new Rect(0, 0, host.Width, host.Height));
                var rectAnim = new RectAnimation(
                    new Rect(0, 0, 0, host.Height),
                    new Rect(0, 0, host.Width, host.Height),
                    duration)
                { EasingFunction = ease };
                ((RectangleGeometry)host.Clip).BeginAnimation(RectangleGeometry.RectProperty, rectAnim);
                break;
            case GraphicMotion.Type:
                TypeOn(source, host);
                break;
            case GraphicMotion.Pulse:
                AnimateOpacity(host, 0.45, host.Opacity, Math.Max(0.6, duration.TotalSeconds * 0.5), autoReverse: true);
                break;
        }
    }

    private static void SlideFrom(FrameworkElement host, double dx, double dy, TimeSpan duration, IEasingFunction ease)
    {
        var translate = new TranslateTransform(dx, dy);
        host.RenderTransform = translate;
        host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, host.Opacity, TimeSpan.FromMilliseconds(Math.Max(200, duration.TotalMilliseconds * 0.8))));
        if (Math.Abs(dx) > 0.1)
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, duration) { EasingFunction = ease });
        if (Math.Abs(dy) > 0.1)
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, duration) { EasingFunction = ease });
    }

    private static void Scroll(StudioSource source, FrameworkElement host)
    {
        if (host.Tag is not TextBlock title)
            return;
        var length = Math.Max(host.Width + 40, title.Text.Length * title.FontSize * 0.58);
        title.Width = length;
        var seconds = Math.Max(6, (length + host.Width) / Math.Max(20, source.ScrollSpeed));
        title.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation
        {
            From = host.Width,
            To = -length,
            Duration = TimeSpan.FromSeconds(seconds),
            RepeatBehavior = RepeatBehavior.Forever,
        });
    }

    private void TypeOn(StudioSource source, FrameworkElement host)
    {
        if (host.Tag is not TextBlock title)
            return;
        var full = title.Text;
        var index = 0;
        title.Text = "";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(42) };
        timer.Tick += (_, _) =>
        {
            if (index < full.Length)
            {
                index++;
                title.Text = full[..index];
            }
            else if (index < full.Length + 28)
            {
                index++;
            }
            else
            {
                index = 0;
                title.Text = "";
            }
        };
        timer.Start();
        _timers.Add(timer);
    }

    private static void AnimateOpacity(FrameworkElement host, double from, double to, double seconds, bool autoReverse)
    {
        host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromSeconds(seconds),
            AutoReverse = autoReverse,
            RepeatBehavior = RepeatBehavior.Forever,
        });
    }

    private static CornerRadius Radius(GraphicShapePreset shape, double width, double height) => shape.GeometryKind switch
    {
        "Rounded" => new CornerRadius(shape.CornerRadius > 0 ? shape.CornerRadius : 12),
        "Ellipse" => new CornerRadius(Math.Min(width, height) / 2),
        "Pill" => new CornerRadius(height / 2),
        "LeftTab" => new CornerRadius(0, 14, 14, 0),
        _ => new CornerRadius(0),
    };

    private static Thickness BorderThicknessFor(StudioSource source, GraphicShapePreset shape)
    {
        if (source.Type == SourceType.Image)
            return new Thickness(0);

        if (shape.BaseShape is GraphicShape.LeftTab or GraphicShape.AccentCard || source.TextStyle == GraphicTextStyle.LowerThird)
            return new Thickness(5, 0, 0, 0);

        return source.TextStyle switch
        {
            GraphicTextStyle.NeonModern => new Thickness(1.5),
            GraphicTextStyle.EeccCartouche => new Thickness(0, 0, 0, 3),
            GraphicTextStyle.InfoRibbon => new Thickness(0, 2, 0, 0),
            GraphicTextStyle.MinimalClean => new Thickness(0, 0, 0, 1),
            _ => new Thickness(1),
        };
    }

    private static Brush BrushFor(StudioSource source, GraphicStylePreset preset)
    {
        if (source.Type == SourceType.Image)
            return Brushes.Transparent;
        return new LinearGradientBrush(
            ParseColor(preset.BgStartHex, Color.FromArgb(0xCC, 0x0F, 0x17, 0x2A)),
            ParseColor(preset.BgEndHex, Color.FromArgb(0xCC, 0x1E, 0x29, 0x3B)),
            0);
    }

    private static Brush BorderFor(StudioSource source, GraphicStylePreset preset)
    {
        if (source.Type == SourceType.Image)
            return Brushes.Transparent;
        return new SolidColorBrush(ParseColor(preset.BorderHex, Color.FromRgb(0x20, 0x89, 0xE6)));
    }

    private static Color ParseColor(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            var obj = ColorConverter.ConvertFromString(hex.Trim());
            return obj is Color c ? c : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static double DefaultSize(GraphicTextStyle style) => style switch
    {
        GraphicTextStyle.Title => 32,
        GraphicTextStyle.Verse => 20,
        GraphicTextStyle.Outline => 26,
        _ => 16,
    };

    private static UIElement ImageOf(StudioSource source)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(source.ImagePath) && File.Exists(source.ImagePath))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(Path.GetFullPath(source.ImagePath));
                bmp.EndInit();
                bmp.Freeze();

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

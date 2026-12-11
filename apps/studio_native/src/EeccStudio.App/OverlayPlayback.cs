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
        var host = new Border
        {
            Width = boxWidth,
            Height = boxHeight,
            Opacity = Math.Clamp(source.Opacity, 0.05, 1),
            ClipToBounds = source.Motion is GraphicMotion.Scroll or GraphicMotion.CurtainReveal,
            CornerRadius = Radius(source.Shape, boxWidth, boxHeight),
            Background = BrushFor(source),
            BorderBrush = BorderFor(source),
            BorderThickness = BorderThicknessFor(source),
            Padding = source.Type == SourceType.Image ? new Thickness(0) : new Thickness(14, 7, 14, 7),
            SnapsToDevicePixels = true,
            RenderTransformOrigin = new Point(0.5, 0.5),
        };

        if (source.Shape is GraphicShape.Parallelogram)
            host.RenderTransform = new SkewTransform(-10, 0);
        else if (source.Shape is GraphicShape.Ribbon)
            host.BorderThickness = new Thickness(0, 2, 0, 2);

        if (source.Type != SourceType.Image && source.TextStyle is not GraphicTextStyle.Classic and not GraphicTextStyle.MinimalClean)
        {
            host.Effect = new DropShadowEffect
            {
                Color = source.TextStyle == GraphicTextStyle.NeonModern ? Color.FromRgb(0x38, 0xBD, 0xF8) : Colors.Black,
                BlurRadius = source.TextStyle == GraphicTextStyle.NeonModern ? 14 : 10,
                ShadowDepth = source.TextStyle == GraphicTextStyle.NeonModern ? 0 : 3,
                Opacity = 0.72,
            };
        }

        if (source.Shape == GraphicShape.Chamfer)
        {
            var c = Math.Min(16, Math.Min(boxWidth, boxHeight) * 0.25);
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(c, 0), true, true);
                ctx.LineTo(new Point(boxWidth - c, 0), true, false);
                ctx.LineTo(new Point(boxWidth, c), true, false);
                ctx.LineTo(new Point(boxWidth, boxHeight - c), true, false);
                ctx.LineTo(new Point(boxWidth - c, boxHeight), true, false);
                ctx.LineTo(new Point(c, boxHeight), true, false);
                ctx.LineTo(new Point(0, boxHeight - c), true, false);
                ctx.LineTo(new Point(0, c), true, false);
            }
            host.Clip = geo;
        }

        Canvas.SetLeft(host, canvasWidth * source.XPercent / 100);
        Canvas.SetTop(host, canvasHeight * source.YPercent / 100);

        if (source.Type == SourceType.Image)
        {
            host.Child = ImageOf(source);
            if (source.Shape == GraphicShape.Circle)
                host.Clip = new EllipseGeometry(new Point(boxWidth / 2, boxHeight / 2), boxWidth / 2, boxHeight / 2);
            return host;
        }

        var title = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(source.TextContent) ? source.Name : source.TextContent,
            FontFamily = FontFor(source.TextStyle),
            FontSize = source.FontSize > 0 ? source.FontSize : DefaultSize(source.TextStyle),
            FontWeight = source.TextStyle == GraphicTextStyle.Verse ? FontWeights.Normal : FontWeights.Bold,
            FontStyle = source.TextStyle == GraphicTextStyle.Verse ? FontStyles.Italic : FontStyles.Normal,
            Foreground = ForegroundFor(source.TextStyle),
            TextWrapping = source.Motion == GraphicMotion.Scroll ? TextWrapping.NoWrap : TextWrapping.Wrap,
            TextAlignment = source.TextStyle is GraphicTextStyle.Verse or GraphicTextStyle.Title ? TextAlignment.Center : TextAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (source.TextStyle is GraphicTextStyle.Outline or GraphicTextStyle.Title)
        {
            title.Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = source.TextStyle == GraphicTextStyle.Outline ? 2 : 8,
                ShadowDepth = 0,
                Opacity = 0.9,
            };
        }

        if (source.Motion == GraphicMotion.Scroll)
        {
            var strip = new Canvas { Height = boxHeight, ClipToBounds = false };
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
            Foreground = SecondaryForegroundFor(source.TextStyle),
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

    private void Play(StudioSource source, FrameworkElement host)
    {
        switch (source.Motion)
        {
            case GraphicMotion.Scroll:
                Scroll(source, host);
                break;
            case GraphicMotion.Fade:
                AnimateOpacity(host, 0.15, host.Opacity, 1.5, autoReverse: true);
                break;
            case GraphicMotion.Slide:
                SlideFrom(host, -Math.Min(90, host.Width * 0.45), 0);
                break;
            case GraphicMotion.SlideRight:
                SlideFrom(host, Math.Min(90, host.Width * 0.45), 0);
                break;
            case GraphicMotion.SlideUp:
                SlideFrom(host, 0, Math.Min(60, host.Height * 0.8));
                break;
            case GraphicMotion.SoftZoom:
                var scale = new ScaleTransform(0.86, 0.86);
                host.RenderTransform = scale;
                host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, host.Opacity, TimeSpan.FromMilliseconds(420)));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(520)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(520)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                break;
            case GraphicMotion.CurtainReveal:
                host.Clip = new RectangleGeometry(new Rect(0, 0, host.Width, host.Height));
                var rectAnim = new RectAnimation(
                    new Rect(0, 0, 0, host.Height),
                    new Rect(0, 0, host.Width, host.Height),
                    TimeSpan.FromMilliseconds(600))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                ((RectangleGeometry)host.Clip).BeginAnimation(RectangleGeometry.RectProperty, rectAnim);
                break;
            case GraphicMotion.Type:
                TypeOn(source, host);
                break;
            case GraphicMotion.Pulse:
                AnimateOpacity(host, 0.4, host.Opacity, 0.75, autoReverse: true);
                break;
        }
    }

    private static void SlideFrom(FrameworkElement host, double dx, double dy)
    {
        var translate = new TranslateTransform(dx, dy);
        host.RenderTransform = translate;
        host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, host.Opacity, TimeSpan.FromMilliseconds(400)));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (Math.Abs(dx) > 0.1)
            translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(520)) { EasingFunction = ease });
        if (Math.Abs(dy) > 0.1)
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(520)) { EasingFunction = ease });
    }

    private static void Scroll(StudioSource source, FrameworkElement host)
    {
        if (host.Tag is not TextBlock title)
            return;
        var length = Math.Max(host.Width + 40, title.Text.Length * title.FontSize * 0.56);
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

    private static CornerRadius Radius(GraphicShape shape, double width, double height) => shape switch
    {
        GraphicShape.Rounded => new CornerRadius(12),
        GraphicShape.Circle => new CornerRadius(Math.Min(width, height) / 2),
        GraphicShape.Pill => new CornerRadius(height / 2),
        GraphicShape.LeftTab => new CornerRadius(0, 14, 14, 0),
        GraphicShape.AccentCard => new CornerRadius(8),
        _ => new CornerRadius(0),
    };

    private static Thickness BorderThicknessFor(StudioSource source)
    {
        if (source.Type == SourceType.Image)
            return new Thickness(0);

        if (source.Shape is GraphicShape.LeftTab or GraphicShape.AccentCard || source.TextStyle == GraphicTextStyle.LowerThird)
            return new Thickness(5, 0, 0, 0);

        return source.TextStyle switch
        {
            GraphicTextStyle.NeonModern => new Thickness(1.5),
            GraphicTextStyle.EeccCartouche => new Thickness(0, 0, 0, 3),
            GraphicTextStyle.InfoRibbon => new Thickness(0, 2, 0, 0),
            GraphicTextStyle.MinimalClean => new Thickness(0, 0, 0, 1),
            _ => new Thickness(0),
        };
    }

    private static Brush BrushFor(StudioSource source)
    {
        if (source.Type == SourceType.Image)
            return Brushes.Transparent;
        return source.TextStyle switch
        {
            GraphicTextStyle.LowerThird => new LinearGradientBrush(
                Color.FromArgb(0xEE, 0x0F, 0x17, 0x2A),
                Color.FromArgb(0xDC, 0x1E, 0x29, 0x3B),
                0),
            GraphicTextStyle.Verse => new LinearGradientBrush(
                Color.FromArgb(0xDB, 0x1B, 0x13, 0x07),
                Color.FromArgb(0xD0, 0x2C, 0x1F, 0x0A),
                45),
            GraphicTextStyle.Glass => new SolidColorBrush(Color.FromArgb(0xD8, 0xF1, 0xF5, 0xF9)),
            GraphicTextStyle.RoyalGradient => new LinearGradientBrush(
                Color.FromArgb(0xEC, 0x02, 0x84, 0xC7),
                Color.FromArgb(0xEB, 0x1D, 0x4E, 0xD8),
                0),
            GraphicTextStyle.NeonModern => new SolidColorBrush(Color.FromArgb(0xEB, 0x09, 0x0D, 0x16)),
            GraphicTextStyle.EeccCartouche => new LinearGradientBrush(
                Color.FromArgb(0xEE, 0x1E, 0x29, 0x3B),
                Color.FromArgb(0xEE, 0x0F, 0x17, 0x2A),
                90),
            GraphicTextStyle.InfoRibbon => new SolidColorBrush(Color.FromArgb(0xEC, 0x99, 0x1B, 0x1B)),
            GraphicTextStyle.MinimalClean => new SolidColorBrush(Color.FromArgb(0xB8, 0x09, 0x09, 0x0B)),
            _ => Brushes.Transparent,
        };
    }

    private static Brush BorderFor(StudioSource source)
    {
        if (source.Type == SourceType.Image)
            return Brushes.Transparent;
        return source.TextStyle switch
        {
            GraphicTextStyle.LowerThird => new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
            GraphicTextStyle.NeonModern => new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8)),
            GraphicTextStyle.EeccCartouche => new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)),
            GraphicTextStyle.InfoRibbon => new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44)),
            GraphicTextStyle.MinimalClean => new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
            _ => Brushes.Transparent,
        };
    }

    private static Brush ForegroundFor(GraphicTextStyle style) => style switch
    {
        GraphicTextStyle.Verse => new SolidColorBrush(Color.FromRgb(0xFD, 0xE6, 0x8A)),
        GraphicTextStyle.Glass => new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A)),
        GraphicTextStyle.NeonModern => new SolidColorBrush(Color.FromRgb(0xE0, 0xF2, 0xFE)),
        _ => Brushes.White,
    };

    private static Brush SecondaryForegroundFor(GraphicTextStyle style) => style switch
    {
        GraphicTextStyle.Glass => new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55)),
        GraphicTextStyle.Verse => new SolidColorBrush(Color.FromRgb(0xFC, 0xD3, 0x4D)),
        GraphicTextStyle.RoyalGradient => new SolidColorBrush(Color.FromRgb(0xBA, 0xE6, 0xFD)),
        GraphicTextStyle.NeonModern => new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)),
        _ => new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1)),
    };

    private static FontFamily FontFor(GraphicTextStyle style) =>
        style == GraphicTextStyle.Verse ? new FontFamily("Georgia") : new FontFamily("Segoe UI");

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
                var image = new Image
                {
                    Stretch = Stretch.Uniform,
                    Source = new BitmapImage(new Uri(Path.GetFullPath(source.ImagePath))),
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

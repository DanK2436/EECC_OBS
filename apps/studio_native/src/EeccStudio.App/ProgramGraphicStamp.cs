using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using EeccStudio.Core.Models;

namespace EeccStudio;

public static class ProgramGraphicStamp
{
    public const int OutputWidth = 3840;
    public const int OutputHeight = 2160;

    private static GraphicCard[] _cards = [];
    private static float _referenceHeight = 540f;

    public static void Use(IEnumerable<StudioSource> sources, double referenceHeight = 0)
    {
        if (referenceHeight > 64)
            _referenceHeight = (float)referenceHeight;
        _cards = sources
            .Where(source => source.IsVisible && GraphicPlacement.IsGraphic(source))
            .Select(source =>
            {
                GraphicPlacement.Ensure(source);
                return GraphicCard.From(source);
            })
            .ToArray();
    }

    public static byte[]? Apply(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
            return jpeg;

        var cards = _cards;
        using var input = new MemoryStream(jpeg);
        using var image = Image.FromStream(input);
        using var bitmap = new Bitmap(OutputWidth, OutputHeight);
        using (var canvas = Graphics.FromImage(bitmap))
        {
            canvas.SmoothingMode = SmoothingMode.AntiAlias;
            canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
            canvas.PixelOffsetMode = PixelOffsetMode.HighQuality;
            canvas.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            canvas.Clear(Color.FromArgb(10, 12, 14));
            var fit = Math.Min(OutputWidth / (float)image.Width, OutputHeight / (float)image.Height);
            var drawnWidth = image.Width * fit;
            var drawnHeight = image.Height * fit;
            canvas.DrawImage(image, (OutputWidth - drawnWidth) / 2f, (OutputHeight - drawnHeight) / 2f, drawnWidth, drawnHeight);
            var scale = OutputHeight / _referenceHeight;
            foreach (var card in cards)
                Draw(canvas, OutputWidth, OutputHeight, card, scale);
        }

        using var output = new MemoryStream();
        var codec = ImageCodecInfo.GetImageEncoders().First(encoder => encoder.MimeType == "image/jpeg");
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, 90L);
        bitmap.Save(output, codec, parameters);
        return output.ToArray();
    }

    private static void Draw(Graphics canvas, int width, int height, GraphicCard card, float scale)
    {
        var box = new RectangleF(
            width * card.X / 100f,
            height * card.Y / 100f,
            Math.Max(8, width * card.W / 100f),
            Math.Max(8, height * card.H / 100f));
        var seconds = (Environment.TickCount64 - card.Born) / 1000f;
        var alpha = MotionAlpha(card.Motion, seconds);

        if (card.Motion == GraphicMotion.Slide)
            box.X += (1f - Math.Min(1f, seconds / 0.5f)) * -box.Width * 0.4f;
        else if (card.Motion == GraphicMotion.SlideRight)
            box.X += (1f - Math.Min(1f, seconds / 0.5f)) * box.Width * 0.4f;
        else if (card.Motion == GraphicMotion.SlideUp)
            box.Y += (1f - Math.Min(1f, seconds / 0.5f)) * box.Height * 0.6f;
        else if (card.Motion == GraphicMotion.SoftZoom)
        {
            var zoom = 0.86f + 0.14f * Math.Min(1f, seconds / 0.5f);
            var dw = box.Width * (1f - zoom);
            var dh = box.Height * (1f - zoom);
            box = new RectangleF(box.X + dw / 2f, box.Y + dh / 2f, box.Width * zoom, box.Height * zoom);
        }

        using var path = Shape(card.Shape, box, scale);
        if (card.Motion == GraphicMotion.CurtainReveal)
        {
            var revealRatio = Math.Min(1f, seconds / 0.6f);
            canvas.SetClip(new RectangleF(box.X, box.Y, box.Width * revealRatio, box.Height));
        }

        if (card.Background.A > 0)
        {
            using var back = new SolidBrush(Color.FromArgb((int)(alpha * card.Background.A), card.Background));
            canvas.FillPath(back, path);
        }

        if (card.Accent.A > 0)
        {
            using var accentPen = new Pen(Color.FromArgb((int)(alpha * 255), card.Accent), Math.Max(2f, 4f * scale));
            if (card.Style == GraphicTextStyle.LowerThird || card.Shape is GraphicShape.LeftTab or GraphicShape.AccentCard)
                canvas.DrawLine(accentPen, box.Left + accentPen.Width / 2f, box.Top, box.Left + accentPen.Width / 2f, box.Bottom);
            else
                canvas.DrawPath(accentPen, path);
        }

        if (card.ImagePath.Length > 0 && File.Exists(card.ImagePath))
        {
            canvas.SetClip(path);
            using var photo = Image.FromFile(card.ImagePath);
            canvas.DrawImage(photo, box);
            canvas.ResetClip();
            return;
        }

        var shown = ShownText(card, seconds);
        using var font = new Font(
            card.Verse ? "Georgia" : "Segoe UI",
            Math.Max(8f, card.FontSize * scale),
            card.Verse ? FontStyle.Italic : FontStyle.Bold,
            GraphicsUnit.Pixel);
        using var brush = new SolidBrush(Color.FromArgb((int)(alpha * 255), card.Foreground));

        if (card.Motion == GraphicMotion.Scroll)
        {
            var size = canvas.MeasureString(shown, font);
            var travel = box.Width + size.Width;
            var shift = travel - (seconds * card.Speed * scale % travel);
            canvas.SetClip(path);
            canvas.DrawString(shown, font, brush, box.Left + shift - size.Width, box.Top + (box.Height - size.Height) / 2);
            canvas.ResetClip();
            return;
        }

        var pad = 14f * scale;
        var inner = new RectangleF(box.X + pad, box.Y + 4f * scale, Math.Max(8f, box.Width - pad * 2), Math.Max(8f, box.Height - 8f * scale));
        var hasSecondary = !string.IsNullOrWhiteSpace(card.Secondary);
        var align = card.Verse || card.Style == GraphicTextStyle.Title ? StringAlignment.Center : StringAlignment.Near;

        if (!hasSecondary)
        {
            var format = new StringFormat
            {
                Alignment = align,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisWord,
            };
            canvas.DrawString(shown, font, brush, inner, format);
        }
        else
        {
            using var small = new Font(font.FontFamily, Math.Max(8f, (card.FontSize - 4) * scale), FontStyle.Regular, GraphicsUnit.Pixel);
            using var secBrush = new SolidBrush(Color.FromArgb((int)(alpha * 255), card.SecondaryForeground));
            var primaryRect = new RectangleF(inner.X, inner.Y, inner.Width, inner.Height * 0.56f);
            var secondaryRect = new RectangleF(inner.X, inner.Y + inner.Height * 0.56f, inner.Width, inner.Height * 0.44f);
            var primaryFmt = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisWord };
            var secFmt = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisWord };
            canvas.DrawString(shown, font, brush, primaryRect, primaryFmt);
            canvas.DrawString(card.Secondary, small, secBrush, secondaryRect, secFmt);
        }

        canvas.ResetClip();
    }

    private static string ShownText(GraphicCard card, float seconds)
    {
        if (card.Motion != GraphicMotion.Type || card.Text.Length == 0)
            return card.Text;
        var cycle = card.Text.Length + 28;
        var index = (int)(seconds / 0.042f) % cycle;
        return card.Text[..Math.Min(card.Text.Length, index)];
    }

    private static float MotionAlpha(GraphicMotion motion, float seconds) => motion switch
    {
        GraphicMotion.Fade => 0.35f + 0.65f * (0.5f + 0.5f * MathF.Sin(seconds * 2.2f)),
        GraphicMotion.Pulse => 0.4f + 0.6f * (0.5f + 0.5f * MathF.Sin(seconds * 4f)),
        GraphicMotion.Slide or GraphicMotion.SlideRight or GraphicMotion.SlideUp or GraphicMotion.SoftZoom => Math.Min(1f, seconds / 0.4f),
        _ => 1f,
    };

    private static GraphicsPath Shape(GraphicShape shape, RectangleF box, float scale)
    {
        var path = new GraphicsPath();
        if (shape == GraphicShape.Parallelogram)
        {
            var skew = Math.Min(28f * scale, box.Width * 0.12f);
            path.AddPolygon(new[]
            {
                new PointF(box.Left + skew, box.Top),
                new PointF(box.Right, box.Top),
                new PointF(box.Right - skew, box.Bottom),
                new PointF(box.Left, box.Bottom),
            });
            return path;
        }
        if (shape == GraphicShape.Chamfer)
        {
            var c = Math.Min(16f * scale, Math.Min(box.Width, box.Height) * 0.25f);
            path.AddPolygon(new[]
            {
                new PointF(box.Left + c, box.Top),
                new PointF(box.Right - c, box.Top),
                new PointF(box.Right, box.Top + c),
                new PointF(box.Right, box.Bottom - c),
                new PointF(box.Right - c, box.Bottom),
                new PointF(box.Left + c, box.Bottom),
                new PointF(box.Left, box.Bottom - c),
                new PointF(box.Left, box.Top + c),
            });
            return path;
        }

        var radius = shape switch
        {
            GraphicShape.Rounded => 16f * scale,
            GraphicShape.AccentCard => 10f * scale,
            GraphicShape.Circle => Math.Min(box.Width, box.Height) / 2f,
            GraphicShape.Pill => box.Height / 2f,
            GraphicShape.LeftTab => 14f * scale,
            _ => 0f,
        };
        if (radius <= 1)
        {
            path.AddRectangle(box);
            return path;
        }

        var diameter = Math.Min(radius * 2, Math.Min(box.Width, box.Height));
        path.AddArc(box.Left, box.Top, diameter, diameter, 180, 90);
        path.AddArc(box.Right - diameter, box.Top, diameter, diameter, 270, 90);
        path.AddArc(box.Right - diameter, box.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(box.Left, box.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed record GraphicCard(
        string Text,
        string Secondary,
        string ImagePath,
        GraphicTextStyle Style,
        GraphicMotion Motion,
        GraphicShape Shape,
        float X,
        float Y,
        float W,
        float H,
        float FontSize,
        float Speed,
        bool Verse,
        Color Foreground,
        Color SecondaryForeground,
        Color Background,
        Color Accent,
        long Born)
    {
        public static GraphicCard From(StudioSource source)
        {
            var style = source.TextStyle;
            var verse = style == GraphicTextStyle.Verse;
            var foreground = style switch
            {
                GraphicTextStyle.Verse => Color.FromArgb(253, 230, 138),
                GraphicTextStyle.Glass => Color.FromArgb(15, 23, 42),
                GraphicTextStyle.NeonModern => Color.FromArgb(224, 242, 254),
                _ => Color.White,
            };
            var secondaryForeground = style switch
            {
                GraphicTextStyle.Glass => Color.FromArgb(51, 65, 85),
                GraphicTextStyle.Verse => Color.FromArgb(252, 211, 77),
                GraphicTextStyle.NeonModern => Color.FromArgb(125, 211, 252),
                _ => Color.FromArgb(203, 213, 225),
            };
            var background = source.Type == SourceType.Image
                ? Color.FromArgb(0, 0, 0, 0)
                : style switch
                {
                    GraphicTextStyle.LowerThird => Color.FromArgb(236, 15, 23, 42),
                    GraphicTextStyle.Verse => Color.FromArgb(216, 27, 19, 7),
                    GraphicTextStyle.Glass => Color.FromArgb(216, 241, 245, 249),
                    GraphicTextStyle.RoyalGradient => Color.FromArgb(236, 2, 132, 199),
                    GraphicTextStyle.NeonModern => Color.FromArgb(235, 9, 13, 22),
                    GraphicTextStyle.EeccCartouche => Color.FromArgb(238, 30, 41, 59),
                    GraphicTextStyle.InfoRibbon => Color.FromArgb(236, 153, 27, 27),
                    GraphicTextStyle.MinimalClean => Color.FromArgb(184, 9, 9, 11),
                    _ => Color.FromArgb(0, 0, 0, 0),
                };
            var accent = source.Type == SourceType.Image
                ? Color.FromArgb(0, 0, 0, 0)
                : style switch
                {
                    GraphicTextStyle.LowerThird or GraphicTextStyle.NeonModern => Color.FromArgb(255, 56, 189, 248),
                    GraphicTextStyle.EeccCartouche => Color.FromArgb(255, 245, 158, 11),
                    GraphicTextStyle.InfoRibbon => Color.FromArgb(255, 239, 68, 68),
                    _ => Color.FromArgb(0, 0, 0, 0),
                };
            return new GraphicCard(
                string.IsNullOrWhiteSpace(source.TextContent) ? source.Name : source.TextContent,
                source.SecondaryText ?? "",
                source.ImagePath ?? "",
                style,
                source.Motion,
                source.Shape,
                (float)source.XPercent,
                (float)source.YPercent,
                (float)source.WidthPercent,
                (float)source.HeightPercent,
                source.FontSize > 0 ? (float)source.FontSize : style == GraphicTextStyle.Title ? 32 : 18,
                (float)Math.Max(20, source.ScrollSpeed),
                verse,
                foreground,
                secondaryForeground,
                background,
                accent,
                Environment.TickCount64);
        }
    }
}

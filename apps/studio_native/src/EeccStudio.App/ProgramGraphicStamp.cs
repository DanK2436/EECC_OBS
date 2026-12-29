using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using EeccStudio.Core.Graphics;
using EeccStudio.Core.Models;

namespace EeccStudio;

/// <summary>
/// Incruste les habillages du programme sur chaque image envoyée en direct et à l'enregistrement.
/// Utilise le même moteur que l'aperçu WPF (OverlayDesign + catalogue) : style, forme,
/// animation d'entrée/sortie, texte défilant, horloge et compte à rebours sont identiques.
/// Tout est dessiné en « unités aperçu » puis agrandi, pour garder les mêmes proportions.
/// </summary>
public static class ProgramGraphicStamp
{
    // 1080p : la définition publiée vers EECC TV. Le 4K coûtait 4× plus cher à chaque image
    // et faisait chuter la cadence du direct, sans gain visible sur téléphone.
    public const int OutputWidth = 1920;
    public const int OutputHeight = 1080;

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly object Gate = new();
    private static readonly object DrawGate = new();
    private static readonly OverlayLifecycle Life = new();
    private static readonly Dictionary<string, Image> ImageCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ImageCodecInfo JpegCodec = ImageCodecInfo.GetImageEncoders().First(e => e.MimeType == "image/jpeg");

    private static List<(StudioSource Source, bool Visible)> _items = [];
    private static float _referenceHeight = 540f;

    /// <summary>Fige les habillages du programme (appelé à chaque rafraîchissement du programme).</summary>
    public static void Use(IEnumerable<StudioSource> sources, double referenceHeight = 0)
    {
        var items = new List<(StudioSource, bool)>();
        foreach (var source in sources)
        {
            if (!GraphicPlacement.IsGraphic(source))
                continue;
            GraphicPlacement.Ensure(source);
            items.Add((source, source.IsVisible));
        }
        lock (Gate)
        {
            if (referenceHeight > 64)
                _referenceHeight = (float)referenceHeight;
            _items = items;
        }
    }

    public static byte[]? Apply(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
            return jpeg;

        List<OverlayLifecycle.Entry> entries;
        float referenceHeight;
        var now = Environment.TickCount64;
        lock (Gate)
        {
            entries = Life.Snapshot(_items, now);
            referenceHeight = _referenceHeight;
        }

        // Ni habillage ni filtre : l'image de la caméra part telle quelle,
        // sans redimensionnement ni recompression (meilleure qualité, aucun coût).
        var filter = ProgramFilterState.Kernel;
        if (entries.Count == 0 && filter == null)
            return jpeg;

        using var input = new MemoryStream(jpeg);
        // Sans validation préalable : l'image n'est décodée qu'une fois.
        using var image = (Bitmap)Image.FromStream(input, useEmbeddedColorManagement: false, validateImageData: false);
        // Le filtre ne touche que l'image de la caméra (textes et images gardent leurs couleurs),
        // directement sur l'image décodée : la copier coûtait plus cher que le filtre lui-même.
        if (filter != null)
            Filter(image, filter);
        // Filtre seul : la définition de la caméra est conservée.
        if (entries.Count == 0)
            return Encode(image);

        // Caméra déjà en 1080p : on dessine directement sur l'image décodée, sans la recopier.
        if (image.Width == OutputWidth && image.Height == OutputHeight && image.PixelFormat == PixelFormat.Format24bppRgb)
        {
            DrawOverlays(image, entries, referenceHeight, now);
            return Encode(image);
        }

        using var frame = FillOutput(image);
        DrawOverlays(frame, entries, referenceHeight, now);
        return Encode(frame);
    }

    /// <summary>
    /// Remplit tout le cadre 1080p (recadrage centré) : pas de bandes noires sur les côtés,
    /// comme dans le relais EECC TV et l'enregistrement.
    /// </summary>
    private static Bitmap FillOutput(Bitmap image)
    {
        var fit = Math.Max(OutputWidth / (double)image.Width, OutputHeight / (double)image.Height);
        var cropWidth = OutputWidth / fit;
        var cropHeight = OutputHeight / fit;
        var frame = new Bitmap(OutputWidth, OutputHeight, PixelFormat.Format24bppRgb);
        var from = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var to = frame.LockBits(new Rectangle(0, 0, OutputWidth, OutputHeight), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                FrameScaler.Resize(from.Scan0, image.Width, image.Height, from.Stride,
                    to.Scan0, OutputWidth, OutputHeight, to.Stride,
                    (image.Width - cropWidth) / 2, (image.Height - cropHeight) / 2, cropWidth, cropHeight);
            }
            finally
            {
                frame.UnlockBits(to);
            }
        }
        finally
        {
            image.UnlockBits(from);
        }
        return frame;
    }

    private static void DrawOverlays(Bitmap target, List<OverlayLifecycle.Entry> entries, float referenceHeight, long now)
    {
        // Deux images sont préparées en parallèle, mais les objets GDI+ partagés (images en
        // cache, formats de texte) ne supportent pas deux dessins simultanés.
        lock (DrawGate)
        {
            using var canvas = Graphics.FromImage(target);
            canvas.PageUnit = GraphicsUnit.Pixel;
            canvas.SmoothingMode = SmoothingMode.AntiAlias;
            canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
            canvas.PixelOffsetMode = PixelOffsetMode.HighQuality;
            canvas.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            var scale = OutputHeight / referenceHeight;
            var previewWidth = OutputWidth / scale;
            var previewHeight = OutputHeight / scale;
            foreach (var entry in entries)
            {
                var state = OverlayLifecycle.StateOf(entry, now);
                if (state.Alpha <= 0.003)
                    continue;
                try
                {
                    Draw(canvas, entry, state, now, scale, previewWidth, previewHeight);
                }
                catch
                {
                    // Un habillage défectueux ne doit jamais couper l'image du direct.
                }
                finally
                {
                    canvas.ResetTransform();
                    canvas.ResetClip();
                }
            }
        }
    }

    private static void Filter(Bitmap bitmap, ProgramFilterKernel filter)
    {
        var alpha = Image.IsAlphaPixelFormat(bitmap.PixelFormat);
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadWrite, alpha ? PixelFormat.Format32bppArgb : PixelFormat.Format24bppRgb);
        try
        {
            filter.Apply(data.Scan0, data.Width, data.Height, data.Stride, alpha ? 4 : 3);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static byte[] Encode(Bitmap bitmap)
    {
        using var output = new MemoryStream();
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, 92L);
        bitmap.Save(output, JpegCodec, parameters);
        return output.ToArray();
    }

    private static void Draw(Graphics canvas, OverlayLifecycle.Entry entry, OverlayMotionState state, long now,
        float scale, float previewWidth, float previewHeight)
    {
        var source = entry.Source;
        var style = GraphicPresetCatalog.FindStyle(source.StylePresetId, source.TextStyle);
        var shape = GraphicPresetCatalog.FindShape(source.ShapePresetId, source.Shape);
        var isImage = source.Type == SourceType.Image;
        var isTicker = source.Type == SourceType.ScrollingTicker;

        // Boîte en unités aperçu (mêmes calculs que OverlayPlayback).
        var w = (float)Math.Max(24, previewWidth * source.WidthPercent / 100);
        var h = (float)Math.Max(16, previewHeight * source.HeightPercent / 100);
        var x = (float)(previewWidth * source.XPercent / 100);
        var y = (float)(previewHeight * source.YPercent / 100);
        var alpha = (float)Math.Clamp(state.Alpha * Math.Clamp(source.Opacity, 0.05, 1), 0, 1);

        // Repère local : (0,0) = coin de la boîte ; échelle, rotation et décalage autour du centre.
        canvas.ResetTransform();
        canvas.ScaleTransform(scale, scale);
        canvas.TranslateTransform(x + w / 2f + (float)(state.OffsetX * w), y + h / 2f + (float)(state.OffsetY * h));
        if (Math.Abs(state.RotateDeg) > 0.01)
            canvas.RotateTransform((float)state.RotateDeg);
        canvas.ScaleTransform((float)Math.Max(0.001, state.ScaleX), (float)Math.Max(0.001, state.ScaleY));
        canvas.TranslateTransform(-w / 2f, -h / 2f);

        var wipe = WipeRect(state.Wipe, state.WipeVisible, w, h);
        if (wipe is { } clipRect)
        {
            if (clipRect.Width <= 0.01f || clipRect.Height <= 0.01f)
                return;
            canvas.SetClip(clipRect);
        }

        var points = OverlayGeometry.Build(shape.GeometryKind, w, h, shape.CornerRadius, shape.SkewDeg, isImage);
        using var path = new GraphicsPath();
        path.AddPolygon(ToPoints(points));
        path.CloseFigure();

        if (!isImage || style.Shadow == OverlayShadow.Soft || style.Shadow == OverlayShadow.Hard)
            DrawShadow(canvas, path, style, alpha, isImage);

        if (!isImage && !style.NoBackground)
        {
            using var fill = new LinearGradientBrush(
                new RectangleF(0, 0, w, h),
                WithAlpha(Hex(style.BgStartHex), alpha),
                WithAlpha(Hex(style.BgEndHex), alpha),
                (float)style.GradientAngle);
            canvas.FillPath(fill, path);
        }

        using var outerClip = canvas.Clip;
        canvas.SetClip(path, CombineMode.Intersect);

        if (isImage)
        {
            DrawImage(canvas, source.ImagePath, w, h, alpha);
            canvas.Clip = outerClip;
            return;
        }

        if (style.AccentBar != AccentBarSide.None)
            DrawAccentBars(canvas, style, shape, points, alpha);
        DrawOrnaments(canvas, style, shape, w, h, alpha);

        DrawText(canvas, source, style, shape, state, entry.Since, now, w, h, alpha, isTicker);

        canvas.Clip = outerClip;
        if (style.BorderWidth > 0)
        {
            using var pen = new Pen(WithAlpha(Hex(style.BorderHex), alpha), (float)style.BorderWidth) { LineJoin = LineJoin.Round };
            canvas.DrawPath(pen, path);
        }
    }

    private static RectangleF? WipeRect(OverlayWipe wipe, double visible, float w, float h)
    {
        if (wipe == OverlayWipe.None || visible >= 0.999)
            return null;
        var v = (float)Math.Clamp(visible, 0, 1);
        return wipe switch
        {
            OverlayWipe.LeftToRight => new RectangleF(0, 0, w * v, h),
            OverlayWipe.RightToLeft => new RectangleF(w * (1 - v), 0, w * v, h),
            OverlayWipe.BottomToTop => new RectangleF(0, h * (1 - v), w, h * v),
            OverlayWipe.TopToBottom => new RectangleF(0, 0, w, h * v),
            _ => new RectangleF(w * (1 - v) / 2f, 0, w * v, h),
        };
    }

    private static void DrawShadow(Graphics canvas, GraphicsPath path, GraphicStylePreset style, float alpha, bool isImage)
    {
        switch (style.Shadow)
        {
            case OverlayShadow.Soft:
                for (var i = 3; i >= 1; i--)
                {
                    using var m = new Matrix();
                    m.Translate(0, 1.5f * i);
                    using var copy = (GraphicsPath)path.Clone();
                    copy.Transform(m);
                    using var brush = new SolidBrush(Color.FromArgb((int)(alpha * 38), 0, 0, 0));
                    canvas.FillPath(brush, copy);
                }
                break;
            case OverlayShadow.Hard:
            {
                using var m = new Matrix();
                m.Translate(4, 4);
                using var copy = (GraphicsPath)path.Clone();
                copy.Transform(m);
                using var brush = new SolidBrush(Color.FromArgb((int)(alpha * 150), 0, 0, 0));
                canvas.FillPath(brush, copy);
                break;
            }
            case OverlayShadow.Glow when !isImage:
            {
                var accent = Hex(style.AccentHex);
                foreach (var (width, a) in new[] { (14f, 40), (8f, 70), (4f, 110) })
                {
                    using var pen = new Pen(Color.FromArgb((int)(alpha * a), accent), width) { LineJoin = LineJoin.Round };
                    canvas.DrawPath(pen, path);
                }
                break;
            }
        }
    }

    private static void DrawAccentBars(Graphics canvas, GraphicStylePreset style, GraphicShapePreset shape,
        OverlayPoint[] outline, float alpha)
    {
        using var brush = new SolidBrush(WithAlpha(Hex(style.AccentHex), alpha));
        foreach (var strip in OverlayGeometry.AccentStrips(shape.GeometryKind, outline, style.AccentBar, Math.Max(1, style.AccentWidth)))
            canvas.FillPolygon(brush, ToPoints(strip));
    }

    private static void DrawOrnaments(Graphics canvas, GraphicStylePreset style, GraphicShapePreset shape, float w, float h, float alpha)
    {
        using var brush = new SolidBrush(WithAlpha(Hex(style.AccentHex), alpha));
        foreach (var ornament in OverlayGeometry.Ornaments(shape.GeometryKind, w, h))
        {
            using var path = new GraphicsPath(FillMode.Alternate);
            foreach (var contour in ornament)
                path.AddPolygon(ToPoints(contour));
            canvas.FillPath(brush, path);
        }
    }

    private static PointF[] ToPoints(OverlayPoint[] points) =>
        points.Select(p => new PointF((float)p.X, (float)p.Y)).ToArray();

    private static void DrawText(Graphics canvas, StudioSource source, GraphicStylePreset style, GraphicShapePreset shape,
        OverlayMotionState state, long since, long now, float w, float h, float alpha, bool isTicker)
    {
        var text = OverlayText.Resolve(source, DateTime.Now, source.StopwatchStartedAt);
        if (string.IsNullOrWhiteSpace(text))
            text = source.Name;
        if (style.Uppercase)
            text = text.ToUpper(French);
        text = OverlayText.Reveal(text, state.TextReveal);

        var (il, it, ir, ib) = OverlayGeometry.Insets(shape.GeometryKind, w, h, shape.SkewDeg);
        if (style.AccentBar == AccentBarSide.Left) il += style.AccentWidth;
        if (style.AccentBar == AccentBarSide.Right) ir += style.AccentWidth;

        var size = (float)(source.FontSize > 0 ? source.FontSize : DefaultSize(style.BaseStyle));
        var fontStyle = (style.Bold ? FontStyle.Bold : FontStyle.Regular) | (style.Italic ? FontStyle.Italic : FontStyle.Regular);
        using var font = SafeFont(style.FontFamily, Math.Max(6f, size), fontStyle);
        using var brush = new SolidBrush(WithAlpha(Hex(style.TextHex), alpha));
        using var shadowBrush = new SolidBrush(Color.FromArgb((int)(alpha * 220), 0, 0, 0));

        if (isTicker)
        {
            var visible = Math.Max(1f, w - (float)il - (float)ir);
            var measured = canvas.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic);
            var travel = visible + measured.Width;
            var speed = (float)Math.Max(20, source.ScrollSpeed);
            var shift = (now - since) / 1000f * speed % travel;
            using var clip = canvas.Clip;
            canvas.SetClip(new RectangleF((float)il, 0, visible, h), CombineMode.Intersect);
            var tx = (float)il + visible - shift;
            var ty = (h - measured.Height) / 2f;
            if (style.TextShadow)
                canvas.DrawString(text, font, shadowBrush, tx + 1.5f, ty + 1.5f, StringFormat.GenericTypographic);
            canvas.DrawString(text, font, brush, tx, ty, StringFormat.GenericTypographic);
            canvas.Clip = clip;
            return;
        }

        var area = new RectangleF((float)il, (float)it, Math.Max(8f, w - (float)(il + ir)), Math.Max(8f, h - (float)(it + ib)));
        var align = style.CenterText || OverlayGeometry.CentersText(shape.GeometryKind, w, h) ? StringAlignment.Center : StringAlignment.Near;
        using var format = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisWord };

        var secondary = source.SecondaryText ?? "";
        if (style.Uppercase)
            secondary = secondary.ToUpper(French);
        using var small = SafeFont(style.FontFamily, Math.Max(6f, size * 0.72f), style.Italic ? FontStyle.Italic : FontStyle.Regular);
        using var subBrush = new SolidBrush(WithAlpha(Hex(style.SubTextHex), alpha));

        var titleSize = canvas.MeasureString(text, font, new SizeF(area.Width, area.Height), format);
        var subSize = string.IsNullOrWhiteSpace(secondary)
            ? SizeF.Empty
            : canvas.MeasureString(secondary, small, new SizeF(area.Width, area.Height), format);
        var gap = subSize.IsEmpty ? 0f : 3f;
        var total = Math.Min(area.Height, titleSize.Height + gap + subSize.Height);
        var top = area.Top + (area.Height - total) / 2f;

        var titleRect = new RectangleF(area.Left, top, area.Width, Math.Min(titleSize.Height, area.Height));
        if (style.TextShadow)
            canvas.DrawString(text, font, shadowBrush, Offset(titleRect, 1.5f), format);
        canvas.DrawString(text, font, brush, titleRect, format);

        if (!subSize.IsEmpty)
        {
            var subRect = new RectangleF(area.Left, titleRect.Bottom + gap, area.Width, Math.Max(1f, area.Bottom - titleRect.Bottom - gap));
            if (style.TextShadow)
                canvas.DrawString(secondary, small, shadowBrush, Offset(subRect, 1f), format);
            canvas.DrawString(secondary, small, subBrush, subRect, format);
        }
    }

    private static RectangleF Offset(RectangleF r, float d) => new(r.X + d, r.Y + d, r.Width, r.Height);

    private static void DrawImage(Graphics canvas, string? imagePath, float w, float h, float alpha)
    {
        var image = CachedImage(imagePath);
        if (image == null)
            return;
        // Remplissage proportionnel (comme Stretch.UniformToFill de l'aperçu).
        var fill = Math.Max(w / image.Width, h / image.Height);
        var dw = image.Width * fill;
        var dh = image.Height * fill;
        var dest = new RectangleF((w - dw) / 2f, (h - dh) / 2f, dw, dh);
        if (alpha >= 0.999f)
        {
            canvas.DrawImage(image, dest);
            return;
        }
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix { Matrix33 = alpha });
        canvas.DrawImage(image, new[] { dest.Location, new PointF(dest.Right, dest.Top), new PointF(dest.Left, dest.Bottom) },
            new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, attributes);
    }

    private static Image? CachedImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        lock (ImageCache)
        {
            if (ImageCache.TryGetValue(path, out var cached))
                return cached;
            if (!File.Exists(path))
                return null;
            try
            {
                // Copie en mémoire : le fichier n'est pas verrouillé et n'est plus relu à chaque image.
                using var stream = File.OpenRead(path);
                using var loaded = Image.FromStream(stream);
                var copy = new Bitmap(loaded);
                ImageCache[path] = copy;
                return copy;
            }
            catch
            {
                return null;
            }
        }
    }

    private static Font SafeFont(string family, float size, FontStyle style)
    {
        try
        {
            return new Font(family, size, style, GraphicsUnit.Pixel);
        }
        catch
        {
            return new Font("Segoe UI", size, style, GraphicsUnit.Pixel);
        }
    }

    private static double DefaultSize(GraphicTextStyle style) => style switch
    {
        GraphicTextStyle.Title => 30,
        GraphicTextStyle.Verse => 20,
        GraphicTextStyle.Outline => 24,
        _ => 16,
    };

    private static Color WithAlpha(Color color, float alpha) =>
        Color.FromArgb(Math.Clamp((int)Math.Round(color.A * alpha), 0, 255), color.R, color.G, color.B);

    /// <summary>Lit #RGB, #RRGGBB ou #AARRGGBB.</summary>
    public static Color Hex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return Color.Transparent;
        var h = hex.Trim().TrimStart('#');
        try
        {
            if (h.Length == 3)
                h = string.Concat(h.Select(c => $"{c}{c}"));
            if (h.Length == 6)
                h = "FF" + h;
            if (h.Length != 8)
                return Color.Transparent;
            var argb = uint.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return Color.FromArgb((int)argb);
        }
        catch
        {
            return Color.Transparent;
        }
    }
}

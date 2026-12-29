using System.Globalization;

namespace EeccStudio.Core.Graphics;

/// <summary>
/// Filtre préparé en tables pour être appliqué à chaque image du direct (1080p, 30 i/s).
/// Immuable : l'aperçu, l'enregistrement et les sorties peuvent l'utiliser en même temps.
/// Les pixels sont attendus dans l'ordre bleu, vert, rouge (puis alpha, laissé intact).
/// </summary>
public sealed class ProgramFilterKernel
{
    private readonly byte[] _red = new byte[256];
    private readonly byte[] _green = new byte[256];
    private readonly byte[] _blue = new byte[256];
    private readonly short[] _toneRed = new short[256];
    private readonly short[] _toneGreen = new short[256];
    private readonly short[] _toneBlue = new short[256];
    private readonly int[]? _vignette;
    private readonly int _mono;
    private readonly int _mixRed;
    private readonly int _mixGreen;
    private readonly int _mixBlue;
    private readonly int _saturation;
    private readonly bool _toned;

    public ProgramFilterKernel(ProgramFilterLook look)
    {
        var exposure = Math.Pow(2, Math.Clamp(look.Exposure, -1.5, 1.5));
        var temperature = Math.Clamp(look.Temperature, -1, 1);
        var tint = Math.Clamp(look.Tint, -1, 1);
        BuildCurve(_red, look, exposure * (1 + 0.18 * temperature) * (1 + 0.05 * tint));
        BuildCurve(_green, look, exposure * (1 - 0.12 * tint));
        BuildCurve(_blue, look, exposure * (1 - 0.18 * temperature) * (1 + 0.05 * tint));

        _mono = Fixed(Math.Clamp(look.Mono, 0, 1));
        var sum = Math.Max(0.001, look.MixRed + look.MixGreen + look.MixBlue);
        _mixRed = Fixed(look.MixRed / sum);
        _mixGreen = Fixed(look.MixGreen / sum);
        _mixBlue = 256 - _mixRed - _mixGreen;
        _saturation = Fixed(1 + Math.Clamp(look.Saturation, -1, 1.5));

        _toned = BuildTones(look);
        _vignette = BuildVignette(Math.Clamp(look.Vignette, 0, 0.9));

        IsIdentity = _mono == 0 && _saturation == 256 && !_toned && _vignette == null
            && IsStraight(_red) && IsStraight(_green) && IsStraight(_blue);
    }

    /// <summary>Vrai quand le filtre ne change rien : inutile de recompresser l'image.</summary>
    public bool IsIdentity { get; }

    public unsafe void Apply(byte[] pixels, int width, int height, int stride, int bytesPerPixel)
    {
        Check(width, height, stride, bytesPerPixel);
        if (pixels.Length < (long)stride * height)
            throw new ArgumentException("Tampon d'image trop court.", nameof(pixels));
        fixed (byte* first = pixels)
            Apply((nint)first, width, height, stride, bytesPerPixel);
    }

    /// <summary>Applique le filtre sur place à l'image située à <paramref name="scan0"/>.</summary>
    public unsafe void Apply(nint scan0, int width, int height, int stride, int bytesPerPixel)
    {
        Check(width, height, stride, bytesPerPixel);
        if (IsIdentity)
            return;

        // Distance au centre au carré, par axe (0 au milieu, 256 au bord).
        int[]? across = null;
        if (_vignette != null)
        {
            across = new int[width];
            for (var x = 0; x < width; x++)
                across[x] = SquaredOffset(x, width);
        }

        Parallel.For(0, height, y =>
        {
            var pixel = (byte*)scan0 + (long)y * stride;
            var down = across == null ? 0 : SquaredOffset(y, height);
            for (var x = 0; x < width; x++, pixel += bytesPerPixel)
            {
                int b = _blue[pixel[0]], g = _green[pixel[1]], r = _red[pixel[2]];

                if (_mono != 0)
                {
                    var gray = (r * _mixRed + g * _mixGreen + b * _mixBlue) >> 8;
                    r += ((gray - r) * _mono) >> 8;
                    g += ((gray - g) * _mono) >> 8;
                    b += ((gray - b) * _mono) >> 8;
                }

                if (_saturation != 256)
                {
                    var luma = Luma(r, g, b);
                    r = Math.Clamp(luma + (((r - luma) * _saturation) >> 8), 0, 255);
                    g = Math.Clamp(luma + (((g - luma) * _saturation) >> 8), 0, 255);
                    b = Math.Clamp(luma + (((b - luma) * _saturation) >> 8), 0, 255);
                }

                if (_toned)
                {
                    var luma = Luma(r, g, b);
                    r = Math.Clamp(r + _toneRed[luma], 0, 255);
                    g = Math.Clamp(g + _toneGreen[luma], 0, 255);
                    b = Math.Clamp(b + _toneBlue[luma], 0, 255);
                }

                if (across != null)
                {
                    var keep = _vignette![across[x] + down];
                    r = (r * keep) >> 8;
                    g = (g * keep) >> 8;
                    b = (b * keep) >> 8;
                }

                pixel[0] = (byte)b;
                pixel[1] = (byte)g;
                pixel[2] = (byte)r;
            }
        });
    }

    private static int Luma(int r, int g, int b) => (r * 54 + g * 183 + b * 19) >> 8;

    private static int Fixed(double value) => (int)Math.Round(value * 256);

    private static int SquaredOffset(int position, int length)
    {
        var half = Math.Max(1, length - 1) / 2.0;
        var offset = (position - half) / half;
        return (int)Math.Round(offset * offset * 256);
    }

    private static void Check(int width, int height, int stride, int bytesPerPixel)
    {
        if (width <= 0 || height <= 0 || bytesPerPixel is < 3 or > 4 || stride < (long)width * bytesPerPixel)
            throw new ArgumentException("Dimensions d'image invalides.");
    }

    private static bool IsStraight(byte[] curve)
    {
        for (var i = 0; i < 256; i++)
        {
            if (curve[i] != i)
                return false;
        }
        return true;
    }

    private static void BuildCurve(byte[] curve, ProgramFilterLook look, double gain)
    {
        // Bornes choisies pour que la courbe reste croissante (pas d'aplats ni d'inversions).
        var contrast = Math.Clamp(look.Contrast, -0.6, 0.6);
        var shadows = Math.Clamp(look.Shadows, -0.45, 0.8);
        var highlights = Math.Clamp(look.Highlights, -0.5, 0.45);
        var fade = Math.Clamp(look.Fade, 0, 0.35);
        for (var i = 0; i < 256; i++)
        {
            var v = Math.Clamp(i / 255.0 * gain, 0, 1);
            v = contrast >= 0
                ? v + contrast * 1.6 * (v * v * (3 - 2 * v) - v)
                : 0.5 + (v - 0.5) * (1 + contrast);
            v = Math.Clamp(v, 0, 1);
            v += shadows * (1 - v) * (1 - v) * v * 2;
            v = Math.Clamp(v, 0, 1);
            v += highlights * v * v * (1 - v) * 2;
            v = fade + Math.Clamp(v, 0, 1) * (1 - fade * 1.5);
            curve[i] = (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        }
    }

    /// <summary>Teinte les zones sombres et les zones claires, sans toucher à la luminosité générale.</summary>
    private bool BuildTones(ProgramFilterLook look)
    {
        var darkAmount = Math.Clamp(look.DarkAmount, 0, 1);
        var lightAmount = Math.Clamp(look.LightAmount, 0, 1);
        if (darkAmount <= 0 && lightAmount <= 0)
            return false;

        var dark = Chroma(look.DarkColor);
        var light = Chroma(look.LightColor);
        for (var i = 0; i < 256; i++)
        {
            var y = i / 255.0;
            // Le noir et le blanc purs restent presque neutres.
            var protect = 0.35 + 0.65 * 4 * y * (1 - y);
            var low = (1 - y) * protect * darkAmount;
            var high = y * protect * lightAmount;
            _toneRed[i] = (short)Math.Round(dark.Red * low + light.Red * high);
            _toneGreen[i] = (short)Math.Round(dark.Green * low + light.Green * high);
            _toneBlue[i] = (short)Math.Round(dark.Blue * low + light.Blue * high);
        }
        return true;
    }

    /// <summary>Écart de chaque canal à la luminosité de la couleur « #RRGGBB ».</summary>
    private static (double Red, double Green, double Blue) Chroma(string hex)
    {
        var text = (hex ?? "").Trim().TrimStart('#');
        if (text.Length != 6 || !int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return (0, 0, 0);
        int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
        var luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        return (r - luma, g - luma, b - luma);
    }

    private static int[]? BuildVignette(double strength)
    {
        if (strength <= 0)
            return null;
        var table = new int[513];
        for (var i = 0; i < table.Length; i++)
        {
            var t = Math.Clamp((i / 256.0 - 0.25) / 1.5, 0, 1);
            table[i] = Fixed(1 - strength * t * t * (3 - 2 * t));
        }
        return table;
    }
}

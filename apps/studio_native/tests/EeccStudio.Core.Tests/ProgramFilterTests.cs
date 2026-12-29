using EeccStudio.Core.Graphics;
using Xunit;

namespace EeccStudio.Core.Tests;

public class ProgramFilterTests
{
    private const int Width = 16;
    private const int Height = 8;

    /// <summary>Nuancier : toutes les teintes, du sombre au clair.</summary>
    private static byte[] Chart()
    {
        var pixels = new byte[Width * Height * 4];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var i = (y * Width + x) * 4;
                pixels[i] = (byte)(x * 17);
                pixels[i + 1] = (byte)(y * 36);
                pixels[i + 2] = (byte)(255 - x * 15 - y * 2);
                pixels[i + 3] = 200;
            }
        }
        return pixels;
    }

    private static byte[] Filtered(ProgramFilterLook look)
    {
        var pixels = Chart();
        new ProgramFilterKernel(look).Apply(pixels, Width, Height, Width * 4, 4);
        return pixels;
    }

    [Fact]
    public void CatalogOffersMoreThanFiveHundredDistinctFilters()
    {
        var all = ProgramFilterCatalog.All;
        Assert.True(all.Count > 500, $"{all.Count} filtres");
        Assert.Equal(all.Count, all.Select(f => f.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(all.Count, all.Select(f => f.Name).Distinct().Count());
        Assert.All(all, f => Assert.Same(f, ProgramFilterCatalog.Find(f.Id)));
    }

    [Fact]
    public void EveryFilterChangesTheImageInItsOwnWay()
    {
        var original = Convert.ToHexString(Chart());
        var seen = new Dictionary<string, string>();
        foreach (var filter in ProgramFilterCatalog.All)
        {
            var result = Convert.ToHexString(Filtered(filter.Look));
            Assert.False(result == original, $"{filter.Name} ne change rien");
            Assert.False(seen.TryGetValue(result, out var twin), $"{filter.Name} est identique à {twin}");
            seen[result] = filter.Name;
        }
    }

    [Fact]
    public void ZeroDosageLeavesTheImageUntouched()
    {
        foreach (var filter in ProgramFilterCatalog.All)
        {
            var kernel = new ProgramFilterKernel(filter.Look.Blend(0));
            Assert.True(kernel.IsIdentity, filter.Name);
        }
    }

    [Fact]
    public void ToneCurvesNeverInvert()
    {
        foreach (var filter in ProgramFilterCatalog.All)
        {
            // Image grise croissante : la courbe seule, sans couleur ni vignette.
            var look = filter.Look with { Vignette = 0, DarkAmount = 0, LightAmount = 0, Saturation = 0, Mono = 0 };
            var pixels = new byte[256 * 4];
            for (var i = 0; i < 256; i++)
                pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = (byte)i;
            new ProgramFilterKernel(look).Apply(pixels, 256, 1, 256 * 4, 4);
            for (var i = 1; i < 256; i++)
            for (var channel = 0; channel < 3; channel++)
                Assert.True(pixels[i * 4 + channel] >= pixels[(i - 1) * 4 + channel], $"{filter.Name} à {i}");
        }
    }

    [Fact]
    public void PlainBlackAndWhiteIsGreyAndKeepsAlpha()
    {
        var pixels = Filtered(ProgramFilterCatalog.Find("flt_nb_classique")!.Look);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            Assert.InRange(Math.Abs(pixels[i] - pixels[i + 1]), 0, 1);
            Assert.InRange(Math.Abs(pixels[i + 1] - pixels[i + 2]), 0, 1);
            Assert.Equal(200, pixels[i + 3]);
        }
    }

    [Fact]
    public void VignetteDarkensCornersButNotTheCentre()
    {
        const int side = 101;
        var pixels = new byte[side * side * 3];
        Array.Fill(pixels, (byte)200);
        new ProgramFilterKernel(new ProgramFilterLook { Vignette = 0.6 }).Apply(pixels, side, side, side * 3, 3);
        Assert.Equal(200, pixels[(50 * side + 50) * 3]);
        Assert.InRange(pixels[0], 60, 140);
    }

    [Fact]
    public void WarmAndColdMoveRedAndBlueApart()
    {
        byte[] Grey(double temperature)
        {
            var pixel = new byte[] { 128, 128, 128, 255 };
            new ProgramFilterKernel(new ProgramFilterLook { Temperature = temperature }).Apply(pixel, 1, 1, 4, 4);
            return pixel;
        }

        Assert.True(Grey(0.5)[2] > 128 && Grey(0.5)[0] < 128);
        Assert.True(Grey(-0.5)[2] < 128 && Grey(-0.5)[0] > 128);
    }

    [Fact]
    public void RejectsABufferThatIsTooSmall()
    {
        var kernel = new ProgramFilterKernel(ProgramFilterCatalog.All[0].Look);
        Assert.Throws<ArgumentException>(() => kernel.Apply(new byte[16], 4, 4, 16, 4));
    }
}

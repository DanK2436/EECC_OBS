using System.Runtime.InteropServices;
using EeccStudio.Core.Graphics;
using EeccStudio.Core.Network;
using Xunit;

namespace EeccStudio.Core.Tests;

public class FrameScalerTests
{
    private static byte[] Resize(byte[] source, int width, int height, int outWidth, int outHeight,
        double left = 0, double top = 0, double cropWidth = 0, double cropHeight = 0)
    {
        var target = new byte[outWidth * outHeight * 3];
        var from = GCHandle.Alloc(source, GCHandleType.Pinned);
        var to = GCHandle.Alloc(target, GCHandleType.Pinned);
        try
        {
            FrameScaler.Resize(from.AddrOfPinnedObject(), width, height, width * 3,
                to.AddrOfPinnedObject(), outWidth, outHeight, outWidth * 3,
                left, top, cropWidth > 0 ? cropWidth : width, cropHeight > 0 ? cropHeight : height);
        }
        finally
        {
            from.Free();
            to.Free();
        }
        return target;
    }

    private static byte[] Image(int width, int height, Func<int, int, byte> value)
    {
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        for (var c = 0; c < 3; c++)
            pixels[(y * width + x) * 3 + c] = value(x, y);
        return pixels;
    }

    [Fact]
    public void SameSize_CopiesEveryPixel()
    {
        var source = Image(37, 11, (x, y) => (byte)(x * 7 + y * 13));
        Assert.Equal(source, Resize(source, 37, 11, 37, 11));
    }

    [Theory]
    [InlineData(64, 36, 96, 54)]
    [InlineData(96, 54, 32, 18)]
    public void FlatColor_StaysFlat(int width, int height, int outWidth, int outHeight)
    {
        var result = Resize(Image(width, height, (_, _) => 200), width, height, outWidth, outHeight);
        Assert.All(result, value => Assert.Equal(200, value));
    }

    [Fact]
    public void Gradient_EnlargedStaysRegular()
    {
        var result = Resize(Image(32, 4, (x, _) => (byte)(x * 8)), 32, 4, 64, 8);
        // Loin des bords, le pixel x produit correspond à la position (x + 0,5) / 2 - 0,5 de la source.
        for (var x = 6; x < 58; x++)
            Assert.InRange(result[x * 3], (x + 0.5) * 4 - 4 - 1, (x + 0.5) * 4 - 4 + 1);
    }

    [Fact]
    public void Window_KeepsOnlyThePartAsked()
    {
        var source = Image(40, 10, (x, _) => (byte)(x < 20 ? 0 : 255));
        var result = Resize(source, 40, 10, 40, 10, left: 24, cropWidth: 16);
        Assert.All(result, value => Assert.Equal(255, value));
    }

    [Fact]
    public void Reducing_AveragesInsteadOfSkippingPixels()
    {
        var checker = Image(64, 64, (x, y) => (byte)((x + y) % 2 == 0 ? 0 : 255));
        var result = Resize(checker, 64, 64, 16, 16);
        for (var y = 3; y < 13; y++)
        for (var x = 3; x < 13; x++)
            Assert.InRange(result[(y * 16 + x) * 3], 115, 140);
    }
}

public class OnAirFramePipelineTests
{
    private static byte[] Frame(byte tag) => [tag, 0, 0, 0];

    private static byte[] Decorate(byte[] source) => [source[0], 1, 1, 1];

    /// <summary>Lit jusqu'à ce que l'image préparée arrive, sans dépendre de la vitesse du PC.</summary>
    private static byte[] Eventually(OnAirFramePipeline pipeline, byte[] source, Func<byte[], byte[]?> decorate, byte tag)
    {
        byte[] frame = [];
        Assert.True(SpinWait.SpinUntil(() => (frame = pipeline.Get(source, decorate))[0] == tag, TimeSpan.FromSeconds(10)));
        return frame;
    }

    [Fact]
    public void FirstRead_WaitsForTheDecoratedFrame()
    {
        var pipeline = new OnAirFramePipeline(() => 1000);
        var frame = pipeline.Get(Frame(1), Decorate);
        Assert.Equal(new byte[] { 1, 1, 1, 1 }, frame);
    }

    [Fact]
    public void SlowDrawing_DoesNotHoldBackTheReader()
    {
        var pipeline = new OnAirFramePipeline(() => 1000);
        pipeline.Get(Frame(1), Decorate);

        using var release = new ManualResetEventSlim();
        byte[]? Slow(byte[] source)
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return Decorate(source);
        }

        var second = Frame(2);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var meanwhile = pipeline.Get(second, Slow);
        Assert.Equal(1, meanwhile[0]);
        Assert.True(watch.ElapsedMilliseconds < 5000);

        release.Set();
        Eventually(pipeline, second, Slow, 2);
    }

    [Fact]
    public void NoMoreThanTwoDrawingsAtOnce()
    {
        var pipeline = new OnAirFramePipeline(() => 1000);
        pipeline.Get(Frame(1), Decorate);

        var started = 0;
        using var release = new ManualResetEventSlim();
        byte[]? Slow(byte[] source)
        {
            Interlocked.Increment(ref started);
            release.Wait(TimeSpan.FromSeconds(30));
            return Decorate(source);
        }

        for (byte tag = 2; tag < 8; tag++)
            pipeline.Get(Frame(tag), Slow);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref started) == 2, TimeSpan.FromSeconds(10)));
        Thread.Sleep(50);
        Assert.Equal(2, Volatile.Read(ref started));
        release.Set();
    }

    [Fact]
    public void AfterAPause_TheOldFrameIsNotServed()
    {
        long now = 1000;
        var pipeline = new OnAirFramePipeline(() => now);
        pipeline.Get(Frame(1), Decorate);

        now += 5000;
        Assert.Equal(2, pipeline.Get(Frame(2), Decorate)[0]);
    }

    [Fact]
    public void FaultyDrawing_SendsTheCameraFrame()
    {
        var pipeline = new OnAirFramePipeline(() => 1000);
        var source = Frame(9);
        Assert.Same(source, pipeline.Get(source, _ => throw new InvalidOperationException()));
    }
}

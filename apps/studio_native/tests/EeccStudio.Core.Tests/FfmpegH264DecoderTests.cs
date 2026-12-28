using System.Collections.Concurrent;
using System.Diagnostics;
using EeccStudio.Broadcast;
using EeccStudio.Core.Network;
using Xunit;
using Xunit.Abstractions;

namespace EeccStudio.Core.Tests;

/// <summary>
/// Décodage réel par le ffmpeg livré avec la régie. La CI relance ce test après avoir téléchargé
/// ffmpeg (third_party/ffmpeg) ; sur un poste sans ffmpeg, il s'arrête sans rien vérifier.
/// Le flux est produit par libx264 en profil baseline, comme l'encodeur d'un téléphone.
/// Il ne remplace pas un essai avec un vrai téléphone sur le Wi-Fi de l'église.
/// </summary>
public class FfmpegH264DecoderTests
{
    private const int Width = 320;
    private const int Height = 240;
    private const int FrameCount = 150;

    private readonly ITestOutputHelper _output;

    public FfmpegH264DecoderTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task RealFfmpeg_TurnsPhonePacketsIntoJpegFrames()
    {
        var ffmpeg = FfmpegLocator.Find();
        if (ffmpeg == null)
        {
            // La CI lance ce test une seconde fois, après avoir téléchargé ffmpeg, avec EECC_REQUIRE_FFMPEG=1.
            Assert.True(Environment.GetEnvironmentVariable("EECC_REQUIRE_FFMPEG") != "1", "ffmpeg est exigé pour ce test mais introuvable.");
            _output.WriteLine("ffmpeg introuvable : décodage réel non vérifié sur ce poste.");
            return;
        }

        _output.WriteLine($"ffmpeg : {ffmpeg}");
        var stream = await GenerateBaselineH264Async(ffmpeg);
        var accessUnits = SplitAccessUnits(stream);
        Assert.True(accessUnits.Count >= FrameCount - 2, $"{accessUnits.Count} unités d'accès produites");
        Assert.Contains(AnnexB.NalIdr, AnnexB.NalTypes(accessUnits[0]));

        var images = new ConcurrentQueue<byte[]>();
        var keyFrameRequests = 0;
        string? failure = null;
        var clock = Stopwatch.StartNew();
        long firstImageMs = -1;
        using var decoder = new FfmpegH264CameraDecoder(ffmpeg, "Cam-1", new CameraVideoDecoderCallbacks(
            onJpeg: jpeg =>
            {
                Interlocked.CompareExchange(ref firstImageMs, clock.ElapsedMilliseconds, -1);
                images.Enqueue(jpeg);
            },
            onKeyFrameNeeded: () => Interlocked.Increment(ref keyFrameRequests),
            onFailed: reason => failure = reason));

        // Comme le téléphone : paramètres d'abord, puis une image toutes les 33 ms.
        var config = ExtractParameterSets(accessUnits[0]);
        decoder.Push(new CameraVideoPacket(CameraVideoKind.H264Config, 0, config));
        for (var index = 0; index < accessUnits.Count; index++)
        {
            var unit = accessUnits[index];
            var kind = AnnexB.Contains(unit, AnnexB.NalIdr) ? CameraVideoKind.H264KeyFrame : CameraVideoKind.H264DeltaFrame;
            decoder.Push(new CameraVideoPacket(kind, index * 33_333L, unit));
            await Task.Delay(33);
        }

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && images.Count < accessUnits.Count && failure == null)
            await Task.Delay(50);

        _output.WriteLine($"{images.Count} images JPEG pour {accessUnits.Count} images H.264 ; première image après {firstImageMs} ms ; {keyFrameRequests} demande(s) d'image clé.");
        if (decoder.LastError != null)
            _output.WriteLine($"Dernier message de ffmpeg : {decoder.LastError}");

        Assert.True(failure == null, failure);
        // Marge pour le démarrage de ffmpeg sur la machine de CI : les images d'avant une image clé peuvent sauter.
        Assert.True(images.Count >= FrameCount / 3, $"Seulement {images.Count} images décodées. {decoder.LastError}");
        foreach (var jpeg in images)
        {
            Assert.Equal(0xFF, jpeg[0]);
            Assert.Equal(0xD8, jpeg[1]);
            Assert.Equal(0xFF, jpeg[^2]);
            Assert.Equal(0xD9, jpeg[^1]);
            var (width, height) = JpegSize(jpeg);
            Assert.Equal(Width, width);
            Assert.Equal(Height, height);
        }
    }

    private static async Task<byte[]> GenerateBaselineH264Async(string ffmpeg)
    {
        var info = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[]
                 {
                     "-hide_banner", "-loglevel", "error",
                     "-f", "lavfi", "-i", $"testsrc2=size={Width}x{Height}:rate=30",
                     "-frames:v", FrameCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                     "-c:v", "libx264", "-profile:v", "baseline", "-preset", "ultrafast", "-threads", "1",
                     "-bf", "0", "-g", "30", "-pix_fmt", "yuv420p",
                     "-x264-params", "keyint=30:min-keyint=30:scenecut=0:aud=1",
                     "-f", "h264", "pipe:1",
                 })
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        using var output = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        await copy;
        var errorText = await errors;
        Assert.True(process.ExitCode == 0, $"ffmpeg n'a pas produit le flux H.264 de test : {errorText}");
        return output.ToArray();
    }

    /// <summary>Découpe aux délimiteurs d'unité d'accès (aud=1), en les retirant comme le ferait un téléphone.</summary>
    private static List<byte[]> SplitAccessUnits(byte[] stream)
    {
        var nals = SplitNals(stream);
        var units = new List<byte[]>();
        var current = new List<byte>();
        foreach (var nal in nals)
        {
            var type = nal[4] & 0x1F;
            if (type == AnnexB.NalAccessUnitDelimiter)
            {
                if (current.Count > 0)
                    units.Add(current.ToArray());
                current.Clear();
                continue;
            }

            current.AddRange(nal);
        }

        if (current.Count > 0)
            units.Add(current.ToArray());
        return units;
    }

    /// <summary>Unités NAL, chacune remise derrière un code de début de 4 octets.</summary>
    private static List<byte[]> SplitNals(byte[] stream)
    {
        var starts = new List<(int Start, int Header)>();
        for (var i = 0; i + 3 <= stream.Length; i++)
        {
            if (stream[i] == 0 && stream[i + 1] == 0 && stream[i + 2] == 1)
            {
                starts.Add((i > 0 && stream[i - 1] == 0 ? i - 1 : i, i + 3));
                i += 2;
            }
        }

        var nals = new List<byte[]>();
        for (var n = 0; n < starts.Count; n++)
        {
            var bodyStart = starts[n].Header;
            var end = n + 1 < starts.Count ? starts[n + 1].Start : stream.Length;
            var nal = new byte[4 + (end - bodyStart)];
            nal[3] = 1;
            Array.Copy(stream, bodyStart, nal, 4, end - bodyStart);
            nals.Add(nal);
        }

        return nals;
    }

    private static byte[] ExtractParameterSets(byte[] accessUnit)
    {
        var parameters = new List<byte>();
        foreach (var nal in SplitNals(accessUnit))
        {
            var type = nal[4] & 0x1F;
            if (type is AnnexB.NalSps or AnnexB.NalPps)
                parameters.AddRange(nal);
        }

        return parameters.ToArray();
    }

    private static (int Width, int Height) JpegSize(byte[] jpeg)
    {
        var position = 2;
        while (position + 9 < jpeg.Length)
        {
            if (jpeg[position] != 0xFF)
                return (0, 0);
            var marker = jpeg[position + 1];
            if (marker == 0xFF)
            {
                position++;
                continue;
            }

            var length = (jpeg[position + 2] << 8) | jpeg[position + 3];
            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                var height = (jpeg[position + 5] << 8) | jpeg[position + 6];
                var width = (jpeg[position + 7] << 8) | jpeg[position + 8];
                return (width, height);
            }

            position += 2 + length;
        }

        return (0, 0);
    }
}

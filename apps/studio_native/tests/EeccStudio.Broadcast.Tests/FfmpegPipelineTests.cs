using System.Diagnostics;
using System.Globalization;
using EeccStudio.Broadcast;
using Xunit;

namespace EeccStudio.Broadcast.Tests;

/// <summary>
/// Vérifications avec le vrai ffmpeg (ignorées s'il est absent). Les tests sur le texte des
/// arguments ne voient pas qu'une version de ffmpeg refuse une option ou n'encode rien.
/// </summary>
public class FfmpegPipelineTests
{
    [SkippableFact]
    public async Task RelayArguments_AreAcceptedByFfmpeg()
    {
        var ffmpeg = Ffmpeg();
        Skip.If(ffmpeg == null, "ffmpeg absent.");

        var directory = Path.Combine(Path.GetTempPath(), "eecc-relay-args-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            // Aucun serveur sur le port 9 : ffmpeg doit échouer à se CONNECTER, pas à lire ses options.
            var arguments = PublicProgramRelay.BuildArguments(9, "libx264", directory, "t", 720, 2500);
            var process = Process.Start(new ProcessStartInfo(ffmpeg!, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            })!;
            var errors = process.StandardError.ReadToEndAsync();
            process.StandardInput.Close();
            var exited = await Task.WhenAny(process.WaitForExitAsync(), Task.Delay(30000));
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            var text = await errors;

            Assert.DoesNotContain("Error parsing options", text);
            Assert.DoesNotContain("Unrecognized option", text);
            Assert.Contains("127.0.0.1:9", text);
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    /// <summary>L'image devient bleue et le son démarre au même instant : ils doivent le rester dans le fichier.</summary>
    [SkippableTheory]
    [InlineData(false, "mp4")]   // format utilisé par la régie
    [InlineData(true, "mp4")]    // encodeur matériel du PC (NVIDIA, Intel, AMD), sinon le processeur
    [InlineData(false, "mkv")]
    public async Task Recording_KeepsPictureAndSoundTogether(bool hardware, string container)
    {
        var ffmpeg = Ffmpeg();
        Skip.If(ffmpeg == null, "ffmpeg absent.");

        var directory = Path.Combine(Path.GetTempPath(), "eecc-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var recorder = new MasterRecorder();
        try
        {
            var red = Run(ffmpeg!, "-v error -f lavfi -i color=c=red:s=320x180 -frames:v 1 -f image2pipe -vcodec mjpeg -");
            var blue = Run(ffmpeg!, "-v error -f lavfi -i color=c=blue:s=320x180 -frames:v 1 -f image2pipe -vcodec mjpeg -");
            var clock = Stopwatch.StartNew();
            const double switchAt = 4.0;
            var phase = 0.0;
            var config = new MasterRecordConfig
            {
                OutputDirectory = directory,
                FileNamePrefix = "synchro",
                ContainerFormat = container,
                TargetFps = 30,
                VideoBitrateKbps = 2000,
                UseHardwareEncoder = hardware,
            };
            Assert.True(recorder.Start(
                config,
                () => clock.Elapsed.TotalSeconds < switchAt ? red : blue,
                frames =>
                {
                    var pcm = new byte[frames * 4];
                    if (clock.Elapsed.TotalSeconds < switchAt)
                        return pcm;
                    for (var i = 0; i < frames; i++)
                    {
                        var sample = (short)(Math.Sin(phase) * 12000);
                        phase += 2 * Math.PI * 1000 / 44100;
                        BitConverter.TryWriteBytes(pcm.AsSpan(i * 4), sample);
                        BitConverter.TryWriteBytes(pcm.AsSpan(i * 4 + 2), sample);
                    }
                    return pcm;
                }));
            await Task.Delay(8000);
            var path = recorder.CurrentRecordingFilePath!;
            recorder.Stop();

            // Une valeur de couleur tous les 100 ms, puis le son en mono 8 kHz.
            var video = Run(ffmpeg!, $"-v error -i \"{path}\" -map 0:v:0 -vf fps=10,scale=1:1 -pix_fmt rgb24 -f rawvideo -");
            var audio = Run(ffmpeg!, $"-v error -i \"{path}\" -map 0:a:0 -ac 1 -ar 8000 -f s16le -");
            var blueAt = -1.0;
            for (var i = 0; i + 2 < video.Length && blueAt < 0; i += 3)
                if (video[i + 2] > 140 && video[i] < 90)
                    blueAt = i / 3 / 10.0;
            var toneAt = -1.0;
            for (var i = 0; i + 1 < audio.Length && toneAt < 0; i += 2)
                if (Math.Abs((int)BitConverter.ToInt16(audio, i)) > 3000)
                    toneAt = i / 2 / 8000.0;

            var detail = $"image bleue à {blueAt:0.00} s, son à {toneAt:0.00} s ; ffmpeg : {recorder.LastFfmpegMessage}";
            Assert.True(blueAt >= 0 && toneAt >= 0, detail);
            Assert.True(Math.Abs(blueAt - toneAt) < 0.6, "Décalage image/son : " + detail);
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    /// <summary>Avec EECC_REQUIRE_FFMPEG=1 (fabrication de l'installateur), l'absence de ffmpeg est un échec.</summary>
    private static string? Ffmpeg()
    {
        var ffmpeg = FfmpegLocator.Find();
        if (ffmpeg == null && Environment.GetEnvironmentVariable("EECC_REQUIRE_FFMPEG") == "1")
            Assert.Fail("ffmpeg est exigé mais introuvable.");
        return ffmpeg;
    }

    private static byte[] Run(string ffmpeg, string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(ffmpeg, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        using var output = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        return output.ToArray();
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recording_LastsAsLongAsReality_EvenWithSlowFrames(bool hardware)
    {
        var ffmpeg = Ffmpeg();
        Skip.If(ffmpeg == null, "ffmpeg absent.");
        var ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg)!,
            OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
        Skip.IfNot(File.Exists(ffprobe), "ffprobe absent.");

        var directory = Path.Combine(Path.GetTempPath(), "eecc-rec-" + Guid.NewGuid().ToString("N"));
        using var recorder = new MasterRecorder();
        try
        {
            var config = new MasterRecordConfig
            {
                OutputDirectory = directory,
                FileNamePrefix = "essai",
                ContainerFormat = "mkv",
                TargetFps = 30,
                VideoBitrateKbps = 4000,
                UseHardwareEncoder = hardware,
            };
            // Une régie lente : la même petite image, et le son au rythme réel.
            var started = recorder.Start(config, () => EeccTvFrames.Slate, frames => new byte[frames * 4]);
            Assert.True(started);
            var clock = Stopwatch.StartNew();
            await Task.Delay(6000);
            var path = recorder.CurrentRecordingFilePath!;
            var real = clock.Elapsed.TotalSeconds;
            recorder.Stop();

            var probe = Process.Start(new ProcessStartInfo(ffprobe,
                $"-v error -show_entries format=duration -of default=nw=1:nk=1 \"{path}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
            var output = (await probe.StandardOutput.ReadToEndAsync()).Trim();
            await probe.WaitForExitAsync();

            // Fichier correctement terminé (durée écrite) et proche du temps réel.
            Assert.True(double.TryParse(output, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration),
                "Durée illisible : « " + output + " » ; ffmpeg : " + recorder.LastFfmpegMessage);
            Assert.InRange(duration, real - 2.5, real + 1.5);
        }
        finally
        {
            try { Directory.Delete(directory, true); } catch { }
        }
    }
}

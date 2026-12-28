using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace EeccStudio.Broadcast;

public sealed class FfmpegRtmpOutput : IExternalOutput
{
    private const int FramesPerTick = 4410;
    private readonly ExternalDestination _destination;
    private readonly string[] _secrets;
    private readonly StringBuilder _stderr = new();
    private readonly List<ProgramTube> _tubes = new();
    private Process? _process;
    private volatile bool _stopping;

    public FfmpegRtmpOutput(ExternalDestination destination)
    {
        _destination = destination;
        _secrets = new[] { destination.StreamKey.Reveal() };
    }

    public string DestinationId => _destination.Id;

    public event Action<DestinationRunState, string?>? StateChanged;

    public async Task<OutputStart> StartAsync(
        Func<byte[]?> currentFrame,
        Func<int, byte[]> renderAudio,
        CancellationToken cancellationToken)
    {
        var ffmpeg = FfmpegLocator.Find();
        if (ffmpeg == null)
        {
            const string missing = "ffmpeg est introuvable. L'installateur le place dans le dossier ffmpeg et l'ajoute au PATH. EECC TV n'est pas coupée.";
            return new OutputStart(DestinationRunState.Error, missing);
        }

        string url;
        try
        {
            url = PublishUrl.Build(_destination);
        }
        catch (Exception ex)
        {
            return new OutputStart(DestinationRunState.Error, SecretRedactor.Redact(ex.Message, _secrets));
        }

        ProgramTube video;
        ProgramTube audio;
        try
        {
            video = ProgramTube.Create("video");
            audio = ProgramTube.Create("audio");
            _tubes.Add(video);
            _tubes.Add(audio);
        }
        catch (Exception ex)
        {
            CleanupTubes();
            return new OutputStart(DestinationRunState.Error, SecretRedactor.Redact(ex.Message, _secrets));
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        AddArguments(startInfo, video.FfmpegPath, audio.FfmpegPath, _destination.Vertical);
        startInfo.ArgumentList.Add(url);

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new InvalidOperationException("ffmpeg n'a pas démarré.");
        }
        catch (Exception ex)
        {
            CleanupTubes();
            return new OutputStart(DestinationRunState.Error, SecretRedactor.Redact(ex.Message, _secrets.Append(url)));
        }

        _process = process;
        _ = PumpThread.ReadLines(process.StandardError, AppendStderr);

        // Un fil dédié par flux : ces boucles bloquent en permanence. Sur les fils partagés,
        // elles empêchaient les autres sorties de se connecter (échec dès la deuxième plateforme).
        var videoPump = PumpThread.Start(() => PumpVideo(process, video, currentFrame));
        var audioPump = PumpThread.Start(() => PumpAudio(process, audio, renderAudio));

        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < deadline && !HasStartedOutput())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited || HasFatalStderr())
            {
                await StopAsync();
                return new OutputStart(DestinationRunState.Error, FailureMessage());
            }

            await Task.Delay(100, cancellationToken);
        }

        if (process.HasExited || HasFatalStderr() || !HasStartedOutput())
        {
            await StopAsync();
            return new OutputStart(DestinationRunState.Error, FailureMessage());
        }

        _ = Task.Run(async () =>
        {
            try { await process.WaitForExitAsync(); }
            catch { return; }
            if (_stopping)
                return;
            StateChanged?.Invoke(DestinationRunState.Error, "L'envoi vers cette destination s'est arrêté. EECC TV n'est pas coupée.");
        });
        _ = videoPump;
        _ = audioPump;
        return new OutputStart(DestinationRunState.Live, null);
    }

    public async Task StopAsync()
    {
        _stopping = true;
        var process = _process;
        CleanupTubes();
        if (process != null)
        {
            try
            {
                if (!process.HasExited)
                {
                    var finished = await Task.WhenAny(process.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(3)));
                    if (!process.HasExited)
                    {
                        try { process.Kill(entireProcessTree: true); } catch { }
                        await process.WaitForExitAsync();
                    }

                    _ = finished;
                }
            }
            catch
            {
            }
            finally
            {
                process.Dispose();
                _process = null;
            }
        }
    }

    private void PumpVideo(Process process, ProgramTube video, Func<byte[]?> currentFrame)
    {
        try
        {
            video.WaitConnected(process, TimeSpan.FromSeconds(8));
            var pace = new ProgramPace(1000.0 / 30);
            while (!_stopping && !process.HasExited)
            {
                var frame = currentFrame() ?? EeccTvFrames.Slate;
                if (frame.Length < 4 || frame[0] != 0xFF || frame[1] != 0xD8)
                    frame = EeccTvFrames.Slate;
                video.Write(frame);
                pace.Wait();
            }
        }
        catch (Exception ex)
        {
            if (!_stopping)
                AppendStderr("flux-video: " + ex.GetType().Name);
        }
    }

    private void PumpAudio(Process process, ProgramTube audio, Func<int, byte[]> renderAudio)
    {
        try
        {
            audio.WaitConnected(process, TimeSpan.FromSeconds(8));
            var expected = FramesPerTick * 4;
            var pace = new ProgramPace(FramesPerTick * 1000.0 / 44100);
            while (!_stopping && !process.HasExited)
            {
                var pcm = renderAudio(FramesPerTick) ?? Array.Empty<byte>();
                if (pcm.Length != expected)
                {
                    var fitted = new byte[expected];
                    Buffer.BlockCopy(pcm, 0, fitted, 0, Math.Min(pcm.Length, expected));
                    pcm = fitted;
                }

                audio.Write(pcm);
                pace.Wait();
            }
        }
        catch (Exception ex)
        {
            if (!_stopping)
                AppendStderr("flux-audio: " + ex.GetType().Name);
        }
    }

    private static void AddArguments(ProcessStartInfo startInfo, string video, string audio, bool vertical)
    {
        var encoderCaps = HardwareEncoderDetector.Detect();
        string videoCodec = encoderCaps.H264EncoderName;

        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "info",
            // « probesize/analyzeduration » : sans eux, ffmpeg écoute plusieurs secondes de son
            // avant d'ouvrir l'image, et le son garde cette avance sur la vidéo.
            "-probesize", "32", "-analyzeduration", "0", "-f", "s16le", "-ar", "44100", "-ac", "2", "-i", audio,
            // Images horodatées à leur arrivée : la vidéo reste calée sur le son quelle que
            // soit la cadence réelle. Avec « -fflags nobuffer », ffmpeg n'encodait aucune image.
            // Analyse réduite à 0,1 s : par défaut ffmpeg étudie l'image 2 à 6 s avant de démarrer
            // (la sortie vers la plateforme expirait alors). « 0 » signifie « valeur par défaut ».
            "-fpsprobesize", "0", "-analyzeduration", "100000", "-use_wallclock_as_timestamps", "1", "-f", "image2pipe", "-vcodec", "mjpeg", "-i", video,
            "-map", "1:v:0", "-map", "0:a:0",
            "-c:v", videoCodec
        };

        if (encoderCaps.PreferredEncoder == GpuEncoderType.NvidiaNvenc)
        {
            args.AddRange(new[] { "-preset", "p1", "-tune", "ll", "-zerolatency", "1" });
        }
        else if (encoderCaps.PreferredEncoder == GpuEncoderType.IntelQuickSync)
        {
            args.AddRange(new[] { "-preset", "veryfast" });
        }
        else if (encoderCaps.PreferredEncoder == GpuEncoderType.AmdAmf)
        {
            args.AddRange(new[] { "-quality", "speed", "-rc", "cbr" });
        }
        else
        {
            args.AddRange(new[] { "-preset", "ultrafast", "-tune", "zerolatency" });
        }

        args.AddRange(new[]
        {
            "-pix_fmt", HardwareEncoderDetector.PixelFormat(videoCodec), "-g", "30"
        });
        if (vertical)
        {
            args.Add("-vf");
            args.Add("fps=30,scale=1080:1920:force_original_aspect_ratio=decrease,pad=1080:1920:(ow-iw)/2:(oh-ih)/2:black");
            args.Add("-b:v");
            args.Add("2500k");
        }
        else
        {
            // 1080p plein cadre, sans bandes noires sur les côtés.
            args.Add("-vf");
            args.Add("fps=30," + PublicProgramRelay.FillFilter(1920, 1080));
            args.Add("-b:v");
            args.Add("3500k");
        }

        args.AddRange(new[]
        {
            "-af", "aresample=async=1000",
            "-maxrate", "4000k", "-bufsize", "7000k",
            "-c:a", "aac", "-b:a", "128k", "-ar", "44100", "-ac", "2",
            "-flush_packets", "1",
            "-f", "flv"
        });

        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);
    }

    private void CleanupTubes()
    {
        foreach (var tube in _tubes)
            tube.Dispose();
        _tubes.Clear();
    }

    private void AppendStderr(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        var redacted = SecretRedactor.Redact(line, _secrets);
        lock (_stderr)
        {
            _stderr.AppendLine(redacted);
            // On garde la FIN du journal : c'est là qu'est la vraie erreur.
            if (_stderr.Length > 12000)
                _stderr.Remove(0, _stderr.Length - 8000);
        }
    }

    private bool HasStartedOutput()
    {
        string text;
        lock (_stderr)
            text = _stderr.ToString();
        return text.Contains("Output #0", StringComparison.Ordinal)
            || text.Contains("frame=", StringComparison.Ordinal);
    }

    private bool HasFatalStderr()
    {
        string text;
        lock (_stderr)
            text = _stderr.ToString();
        return text.Contains("Connection refused", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Error opening output", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Cannot open connection", StringComparison.OrdinalIgnoreCase)
            || text.Contains("I/O error", StringComparison.OrdinalIgnoreCase)
            || text.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Server error", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Immediate exit", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Invalid data", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Could not find codec parameters", StringComparison.OrdinalIgnoreCase)
            || text.Contains("flux-video:", StringComparison.Ordinal)
            || text.Contains("flux-audio:", StringComparison.Ordinal);
    }

    private string FailureMessage()
    {
        string text;
        lock (_stderr)
            text = _stderr.ToString().Trim();
        if (string.IsNullOrWhiteSpace(text))
            return "La destination a refusé la connexion. EECC TV n'est pas coupée.";
        if (text.Length > 600)
            text = text[^600..];
        return "La destination a refusé la connexion. EECC TV n'est pas coupée. " + text;
    }
}

/// <summary>Lance une boucle bloquante de longue durée hors des fils partagés.</summary>
internal static class PumpThread
{
    public static Task Start(Action loop) =>
        Task.Factory.StartNew(loop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>
    /// Lit les messages d'un processus sur un fil dédié. Sous Windows, BeginErrorReadLine bloque
    /// un fil partagé par processus : avec plusieurs sorties, les connexions expiraient.
    /// </summary>
    public static Task ReadLines(TextReader reader, Action<string> onLine) =>
        Start(() =>
        {
            try
            {
                while (reader.ReadLine() is { } line)
                    onLine(line);
            }
            catch
            {
                // Processus arrêté et libéré.
            }
        });
}

/// <summary>Cadence régulière calée sur l'horloge : sans dérive, contrairement à une pause fixe.</summary>
internal sealed class ProgramPace
{
    private readonly double _intervalMs;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _ticks;

    public ProgramPace(double intervalMs) => _intervalMs = intervalMs;

    public void Wait()
    {
        _ticks++;
        var wait = _ticks * _intervalMs - _clock.Elapsed.TotalMilliseconds;
        if (wait > 0)
        {
            Thread.Sleep((int)Math.Ceiling(wait));
        }
        else if (wait < -500)
        {
            // Gros retard (machine chargée) : on repart de maintenant au lieu de rattraper en rafale.
            _clock.Restart();
            _ticks = 0;
        }
    }
}

internal sealed class ProgramTube : IDisposable
{
    private readonly string? _fifoPath;
    private NamedPipeServerStream? _server;
    private Stream? _stream;

    private ProgramTube(string ffmpegPath, string? fifoPath, NamedPipeServerStream? server)
    {
        FfmpegPath = ffmpegPath;
        _fifoPath = fifoPath;
        _server = server;
    }

    public string FfmpegPath { get; }

    public static ProgramTube Create(string role)
    {
        var id = Guid.NewGuid().ToString("N");
        if (OperatingSystem.IsWindows())
        {
            var name = "eecc-" + role + "-" + id;
            // Le son dispose d'une réserve (environ 6 s) : une pause de ffmpeg ne le fait pas perdre.
            var buffer = role.Contains("audio", StringComparison.Ordinal) ? 1 << 20 : 0;
            var server = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, buffer);
            return new ProgramTube(@"\\.\pipe\" + name, null, server);
        }

        var path = Path.Combine(Path.GetTempPath(), "eecc-" + role + "-" + id);
        if (mkfifo(path, 438) != 0)
            throw new IOException("Impossible de créer le tube du programme.");
        return new ProgramTube(path, path, null);
    }

    public void WaitConnected(Process process, TimeSpan timeout)
    {
        if (_server != null)
        {
            var wait = _server.WaitForConnectionAsync();
            if (!wait.Wait(timeout))
                throw new TimeoutException("Le tube du programme n'a pas été ouvert.");
            _stream = _server;
            return;
        }

        var path = _fifoPath ?? throw new InvalidOperationException("Tube absent.");
        var open = Task.Run(() => new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read));
        var until = DateTime.UtcNow + timeout;
        while (!open.IsCompleted && DateTime.UtcNow < until)
        {
            if (process.HasExited)
            {
                try { File.Delete(path); } catch { }
            }

            Thread.Sleep(20);
        }

        if (!open.IsCompleted)
            throw new TimeoutException("Le tube du programme n'a pas été ouvert.");
        _stream = open.GetAwaiter().GetResult();
    }

    public void Write(byte[] data)
    {
        var stream = _stream ?? throw new InvalidOperationException("Tube non ouvert.");
        stream.Write(data, 0, data.Length);
        stream.Flush();
    }

    public void Dispose()
    {
        try { _stream?.Dispose(); } catch { }
        try { _server?.Dispose(); } catch { }
        if (_fifoPath != null)
        {
            try { if (File.Exists(_fifoPath)) File.Delete(_fifoPath); } catch { }
        }

        _stream = null;
        _server = null;
    }

    [DllImport("libc", SetLastError = true, EntryPoint = "mkfifo")]
    private static extern int mkfifo(string path, int mode);
}

using System.Diagnostics;
using System.Threading.Channels;
using EeccStudio.Broadcast;

namespace EeccStudio.Core.Network;

/// <summary>Décodeur vidéo d'un téléphone : reçoit des paquets H.264, rend des images JPEG.</summary>
public interface ICameraVideoDecoder : IDisposable
{
    void Push(CameraVideoPacket packet);
}

/// <summary>Ce que le décodeur rend au serveur caméra.</summary>
public sealed class CameraVideoDecoderCallbacks
{
    public CameraVideoDecoderCallbacks(Action<byte[]> onJpeg, Action onKeyFrameNeeded, Action<string> onFailed)
    {
        OnJpeg = onJpeg;
        OnKeyFrameNeeded = onKeyFrameNeeded;
        OnFailed = onFailed;
    }

    /// <summary>Une image décodée, en JPEG : elle suit le même chemin que les JPEG reçus directement.</summary>
    public Action<byte[]> OnJpeg { get; }

    /// <summary>Le décodeur a besoin d'une image clé (démarrage, retard, relance).</summary>
    public Action OnKeyFrameNeeded { get; }

    /// <summary>Échec définitif : le téléphone doit repasser en JPEG.</summary>
    public Action<string> OnFailed { get; }
}

/// <summary>
/// Un processus ffmpeg par téléphone : H.264 Annex-B sur l'entrée standard, JPEG sur la sortie standard.
/// Le reste de la régie (aperçu, programme, MJPEG local, relais HLS) reçoit des JPEG comme avant.
/// </summary>
public sealed class FfmpegH264CameraDecoder : ICameraVideoDecoder
{
    /// <summary>Deux jeux d'options de sortie : le second sert si la version de ffmpeg refuse le premier.</summary>
    private static readonly string[][] OutputProfiles =
    {
        new[] { "-pix_fmt", "yuvj420p" },
        new[] { "-pix_fmt", "yuv420p", "-color_range", "pc", "-strict", "unofficial" },
    };

    private const int MaxFailuresWithoutImage = 2;
    private const int MaxRestarts = 6;

    private readonly string _ffmpeg;
    private readonly CameraVideoDecoderCallbacks _callbacks;
    private readonly H264StreamGate _gate = new();
    private readonly object _sync = new();
    private DecoderProcess? _process;
    private int _profile;
    private int _failuresWithoutImage;
    private int _restarts;
    private bool _disposed;
    private bool _failed;

    public FfmpegH264CameraDecoder(string ffmpegPath, string slot, CameraVideoDecoderCallbacks callbacks)
    {
        _ffmpeg = ffmpegPath;
        Slot = slot;
        _callbacks = callbacks;
    }

    public string Slot { get; }

    /// <summary>Âge maximal d'une image intermédiaire en attente avant de sauter à la prochaine image clé.</summary>
    public TimeSpan MaxLag { get; set; } = TimeSpan.FromMilliseconds(700);

    public long ImagesDecoded => _imagesDecoded;
    private long _imagesDecoded;

    public string? LastError { get; private set; }

    /// <summary>Fabrique par défaut : <c>null</c> si ffmpeg est introuvable (le téléphone reste en JPEG).</summary>
    public static Func<string, CameraVideoDecoderCallbacks, ICameraVideoDecoder>? TryCreateFactory()
    {
        var ffmpeg = FfmpegLocator.Find();
        if (ffmpeg == null)
            return null;
        return (slot, callbacks) => new FfmpegH264CameraDecoder(ffmpeg, slot, callbacks);
    }

    /// <summary>Arguments ffmpeg : entrée H.264 à faible latence, sortie JPEG image par image.</summary>
    public static IReadOnlyList<string> BuildArguments(int profile = 0)
    {
        var arguments = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-nostats",
            "-fflags", "nobuffer", "-flags", "low_delay", "-probesize", "32", "-analyzeduration", "0",
            "-f", "h264", "-i", "pipe:0",
            "-map", "0:v:0", "-an", "-fps_mode", "passthrough",
            // Un seul fil pour l'encodeur JPEG : le multi-fil par images ajouterait plusieurs images de retard.
            "-c:v", "mjpeg", "-q:v", "3", "-threads", "1",
        };
        arguments.AddRange(OutputProfiles[Math.Clamp(profile, 0, OutputProfiles.Length - 1)]);
        arguments.AddRange(new[] { "-flush_packets", "1", "-f", "image2pipe", "pipe:1" });
        return arguments;
    }

    /// <summary>Un ffmpeg vivant qui ne rend aucune image après ce délai est arrêté et compté comme un échec.</summary>
    public TimeSpan NoImageTimeout { get; set; } = TimeSpan.FromSeconds(6);

    public void Push(CameraVideoPacket packet)
    {
        var needKeyFrame = false;
        string? failure = null;
        lock (_sync)
        {
            if (_disposed || _failed)
                return;

            var current = _process;
            if (current != null && !current.ProducedImage && current.Age > NoImageTimeout)
            {
                // ffmpeg tourne mais ne rend rien : on le traite comme un arrêt sans image.
                _process = null;
                current.Dispose();
                failure = AccountStop(current, "aucune image décodée");
                if (failure == null)
                    needKeyFrame = true;
            }
        }

        if (failure != null)
        {
            Fail(failure);
            return;
        }

        lock (_sync)
        {
            if (_disposed || _failed)
                return;

            var decision = _gate.Accept(packet);
            if (decision.RestartDecoder)
            {
                StopProcess();
                _gate.ResetDecoder();
                needKeyFrame = true;
            }
            else
            {
                needKeyFrame = decision.NeedsKeyFrame;
                if (decision.Data != null)
                {
                    var key = packet.Kind == CameraVideoKind.H264KeyFrame;
                    if (_process == null)
                    {
                        // Le gardien ne laisse passer en premier qu'une image clé avec ses paramètres.
                        _process = StartProcess(out failure);
                        if (_process == null)
                        {
                            _gate.ResetDecoder();
                        }
                    }

                    if (_process != null && !_process.Enqueue(decision.Data, key))
                    {
                        _gate.SkipToNextKeyFrame();
                        needKeyFrame = true;
                    }
                }
            }
        }

        if (failure != null)
            Fail(failure);
        else if (needKeyFrame)
            _callbacks.OnKeyFrameNeeded();
    }

    /// <summary>
    /// Compte l'arrêt d'un processus (à appeler sous verrou). Retourne un motif d'échec définitif,
    /// ou <c>null</c> si l'on peut relancer ffmpeg à la prochaine image clé.
    /// </summary>
    private string? AccountStop(DecoderProcess source, string fallbackReason)
    {
        _gate.ResetDecoder();
        LastError = source.LastError ?? fallbackReason;
        _restarts++;
        if (!source.ProducedImage)
        {
            _failuresWithoutImage++;
            // Première option refusée par cette version de ffmpeg : essayer la seconde.
            if (_profile + 1 < OutputProfiles.Length)
            {
                _profile++;
                _failuresWithoutImage = 0;
            }
        }

        if (_failuresWithoutImage < MaxFailuresWithoutImage && _restarts <= MaxRestarts)
            return null;
        return $"Le décodeur vidéo de la régie s'est arrêté ({LastError}).";
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            StopProcess();
        }
    }

    private DecoderProcess? StartProcess(out string? failure)
    {
        failure = null;
        try
        {
            var process = DecoderProcess.Start(_ffmpeg, BuildArguments(_profile), MaxLag, OnImage, OnBacklog, OnExited);
            if (process == null)
                failure = "ffmpeg n'a pas démarré.";
            return process;
        }
        catch (Exception ex)
        {
            failure = $"ffmpeg n'a pas démarré ({ex.Message}).";
            return null;
        }
    }

    private void StopProcess()
    {
        var process = _process;
        _process = null;
        process?.Dispose();
    }

    private void OnImage(DecoderProcess source, byte[] jpeg)
    {
        lock (_sync)
        {
            if (_disposed || !ReferenceEquals(source, _process))
                return;
            _failuresWithoutImage = 0;
        }

        Interlocked.Increment(ref _imagesDecoded);
        _callbacks.OnJpeg(jpeg);
    }

    private void OnBacklog(DecoderProcess source)
    {
        lock (_sync)
        {
            if (_disposed || !ReferenceEquals(source, _process))
                return;
        }

        // L'entrée a pris du retard : le processus saute déjà jusqu'à la prochaine image clé.
        _callbacks.OnKeyFrameNeeded();
    }

    private void OnExited(DecoderProcess source)
    {
        string? failure = null;
        var needKeyFrame = false;
        lock (_sync)
        {
            if (_disposed || !ReferenceEquals(source, _process))
                return;
            _process = null;
            failure = AccountStop(source, "ffmpeg s'est fermé");
            needKeyFrame = failure == null; // relance à la prochaine image clé
        }

        if (failure != null)
            Fail(failure);
        else if (needKeyFrame)
            _callbacks.OnKeyFrameNeeded();
    }

    private void Fail(string reason)
    {
        lock (_sync)
        {
            if (_failed || _disposed)
                return;
            _failed = true;
            LastError = reason;
            StopProcess();
        }

        _callbacks.OnFailed(reason);
    }

    /// <summary>Un processus ffmpeg et ses trois flux. Écritures sur un fil dédié : la réception réseau ne bloque jamais.</summary>
    private sealed class DecoderProcess : IDisposable
    {
        private readonly Process _process;
        private readonly Channel<Pending> _queue = Channel.CreateBounded<Pending>(new BoundedChannelOptions(120)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        private readonly TimeSpan _maxLag;
        private readonly Action<DecoderProcess, byte[]> _onImage;
        private readonly Action<DecoderProcess> _onBacklog;
        private readonly Action<DecoderProcess> _onExited;
        private readonly JpegStreamSplitter _splitter = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly object _errorGate = new();
        private readonly Queue<string> _errors = new();
        private bool _dropUntilKey;
        private int _disposed;

        private DecoderProcess(Process process, TimeSpan maxLag, Action<DecoderProcess, byte[]> onImage, Action<DecoderProcess> onBacklog, Action<DecoderProcess> onExited)
        {
            _process = process;
            _maxLag = maxLag;
            _onImage = onImage;
            _onBacklog = onBacklog;
            _onExited = onExited;
        }

        public volatile bool ProducedImage;

        private readonly long _startedAt = Stopwatch.GetTimestamp();

        public TimeSpan Age => Stopwatch.GetElapsedTime(_startedAt);

        public string? LastError
        {
            get
            {
                lock (_errorGate)
                    return _errors.Count == 0 ? null : string.Join(" ", _errors);
            }
        }

        public static DecoderProcess? Start(
            string ffmpeg,
            IReadOnlyList<string> arguments,
            TimeSpan maxLag,
            Action<DecoderProcess, byte[]> onImage,
            Action<DecoderProcess> onBacklog,
            Action<DecoderProcess> onExited)
        {
            var info = new ProcessStartInfo
            {
                FileName = ffmpeg,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in arguments)
                info.ArgumentList.Add(argument);

            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            var wrapper = new DecoderProcess(process, maxLag, onImage, onBacklog, onExited);
            process.Exited += (_, _) => wrapper.HandleExit();
            if (!process.Start())
                return null;

            var token = wrapper._cts.Token;
            _ = Task.Run(() => wrapper.WriteLoopAsync(token));
            _ = Task.Run(() => wrapper.ReadImagesAsync(token));
            _ = Task.Run(() => wrapper.ReadErrorsAsync(token));
            return wrapper;
        }

        /// <summary>Retourne faux si la file est pleine (ffmpeg ne suit plus).</summary>
        public bool Enqueue(byte[] data, bool key)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return false;
            if (_dropUntilKey && !key)
                return true; // déjà en train de sauter jusqu'à l'image clé
            if (_queue.Writer.TryWrite(new Pending(data, key, Stopwatch.GetTimestamp())))
            {
                if (key)
                    _dropUntilKey = false;
                return true;
            }

            // File pleine : une image clé a pu être perdue, rien ne doit passer avant la suivante.
            _dropUntilKey = true;
            return false;
        }

        private async Task WriteLoopAsync(CancellationToken token)
        {
            var input = _process.StandardInput.BaseStream;
            var skipping = false;
            try
            {
                while (await _queue.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    while (_queue.Reader.TryRead(out var item))
                    {
                        if (!item.Key)
                        {
                            if (skipping)
                                continue;
                            if (Stopwatch.GetElapsedTime(item.EnqueuedAt) > _maxLag)
                            {
                                // Trop de retard : on saute jusqu'à la prochaine image clé plutôt que d'empiler.
                                skipping = true;
                                _onBacklog(this);
                                continue;
                            }
                        }
                        else
                        {
                            skipping = false;
                        }

                        await input.WriteAsync(item.Data, token).ConfigureAwait(false);
                        await input.FlushAsync(token).ConfigureAwait(false);
                    }
                }
            }
            catch
            {
                // ffmpeg a fermé son entrée ou le décodeur s'arrête.
            }
        }

        private async Task ReadImagesAsync(CancellationToken token)
        {
            var output = _process.StandardOutput.BaseStream;
            var buffer = new byte[256 * 1024];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var read = await output.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (read <= 0)
                        break;
                    _splitter.Push(buffer.AsSpan(0, read), image =>
                    {
                        ProducedImage = true;
                        _onImage(this, image);
                    });
                }
            }
            catch
            {
                // Processus arrêté.
            }
        }

        private async Task ReadErrorsAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var line = await _process.StandardError.ReadLineAsync(token).ConfigureAwait(false);
                    if (line == null)
                        break;
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    lock (_errorGate)
                    {
                        _errors.Enqueue(line.Trim());
                        while (_errors.Count > 3)
                            _errors.Dequeue();
                    }
                }
            }
            catch
            {
                // Processus arrêté.
            }
        }

        private void HandleExit()
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            // Laisser la sortie d'erreur se vider un instant pour garder le message de ffmpeg.
            Thread.Sleep(100);
            _onExited(this);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _queue.Writer.TryComplete();
            try { _cts.Cancel(); } catch { /* déjà annulé */ }
            try
            {
                if (!_process.HasExited)
                    _process.Kill();
            }
            catch
            {
                // Déjà terminé.
            }

            try { _process.Dispose(); } catch { /* déjà libéré */ }
            _cts.Dispose();
        }

        private readonly record struct Pending(byte[] Data, bool Key, long EnqueuedAt);
    }
}

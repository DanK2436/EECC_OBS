using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

namespace EeccStudio.Broadcast;

/// <summary>
/// Encode le direct local en HLS et le dépose dans Supabase Storage,
/// pour que les téléphones hors du Wi-Fi de l'église puissent le lire.
///
/// Points qui garantissent un direct fluide dans EECC TV :
///   - horodatage à l'horloge réelle + cadence fixe (30 i/s) : l'image ne se fige plus
///     et ne prend plus de retard quand la régie produit moins (ou plus) d'images ;
///   - 1080p à débit maîtrisé : qualité nette sans saturer la connexion de l'église ;
///   - une image clé toutes les 2 s : chaque segment démarre proprement ;
///   - segments envoyés AVANT la playlist, et playlist non mise en cache :
///     le téléphone ne demande jamais un segment absent (c'était la cause des coupures).
/// </summary>
public sealed class PublicProgramRelay
{
    public const string PlaybackUrl =
        "https://rwojdiomftillhsamjal.supabase.co/storage/v1/object/public/live/program/index.m3u8";

    private const string RemoteFolder = "program";
    private const string PlaylistName = "index.m3u8";

    private static readonly PublicProgramRelay SharedRelay = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

    private readonly object _gate = new();
    private Process? _ffmpeg;
    private CancellationTokenSource? _uploads;
    private CancellationTokenSource? _audioPump;
    private string? _directory;
    private string _session = "";
    private readonly HashSet<string> _remoteSegments = new(StringComparer.OrdinalIgnoreCase);

    public static PublicProgramRelay Shared => SharedRelay;

    public string? Detail { get; private set; }

    private long _lastPlaylistUploadTicks;

    /// <summary>
    /// Vrai si l'encodeur tourne et qu'une playlist à jour est partie dans les 20 dernières secondes.
    /// Sert au battement de cœur : sans images neuves, EECC TV ne doit plus annoncer le direct.
    /// </summary>
    public bool IsHealthy
    {
        get
        {
            bool running;
            lock (_gate) running = _ffmpeg is { HasExited: false };
            var last = Interlocked.Read(ref _lastPlaylistUploadTicks);
            return running && last > 0 && DateTime.UtcNow.Ticks - last < TimeSpan.FromSeconds(20).Ticks;
        }
    }

    /// <summary>PCM 16 bits stéréo 44,1 kHz produit par le mélangeur de la régie.</summary>
    public Func<int, byte[]>? RenderAudio { get; set; }

    /// <summary>Hauteur de l'image publiée (1080 par défaut, 720 pour une connexion faible).</summary>
    public int OutputHeight { get; set; } = 1080;

    /// <summary>Débit vidéo publié en kbit/s (4500 ≈ très bonne qualité 1080p).</summary>
    public int VideoBitrateKbps { get; set; } = 4500;

    public const int OutputFps = 30;
    public const int SegmentSeconds = 2;

    public async Task<bool> StartAsync(string localPlaybackUrl, CancellationToken cancellationToken = default)
    {
        var ffmpeg = FfmpegLocator.Find();
        if (ffmpeg == null)
        {
            Detail = "ffmpeg est introuvable. L'installateur doit le placer dans le dossier ffmpeg et l'ajouter au PATH.";
            return false;
        }

        var port = ReadPort(localPlaybackUrl);
        lock (_gate)
        {
            if (_ffmpeg is { HasExited: false })
                return true;
            _directory = Path.Combine(Path.GetTempPath(), "eecc-live");
            Directory.CreateDirectory(_directory);
            foreach (var old in Directory.GetFiles(_directory))
            {
                try { File.Delete(old); } catch { /* un segment encore lu */ }
            }
            // Noms de segments propres à ce direct : jamais de vieux segment resservi par le cache.
            _session = DateTime.UtcNow.ToString("MMddHHmmss", CultureInfo.InvariantCulture);
        }

        var encoder = HardwareEncoderDetector.Detect(ffmpeg).H264EncoderName;
        if (!await LaunchAsync(ffmpeg, port, encoder, cancellationToken) && encoder != "libx264")
            await LaunchAsync(ffmpeg, port, "libx264", cancellationToken);

        if (_ffmpeg is not { HasExited: false })
        {
            Detail = "L'encodeur n'a pas démarré. Le direct reste sur le réseau local.";
            return false;
        }

        _uploads?.Cancel();
        _uploads = new CancellationTokenSource();
        _ = UploadLoop(_uploads.Token);
        var ready = await WaitForPlaylist(cancellationToken);
        Detail = ready
            ? $"Flux public envoyé dans Supabase ({OutputHeight}p, {VideoBitrateKbps} kbit/s)."
            : "Le flux public n'est pas encore prêt. Le direct reste sur le réseau local.";
        return ready;
    }

    public void Stop()
    {
        _uploads?.Cancel();
        StopEncoder();
        _playlistPublished = false;
        Interlocked.Exchange(ref _lastPlaylistUploadTicks, 0);
        // Nettoie les segments ET la playlist restés dans Supabase : une vieille playlist
        // qui cite des segments supprimés donnait un écran noir au prochain lancement.
        string[] leftovers;
        lock (_remoteSegments)
        {
            leftovers = _remoteSegments.Append(PlaylistName).ToArray();
            _remoteSegments.Clear();
        }
        _ = DeleteRemote(leftovers, CancellationToken.None);
    }

    private void StopEncoder()
    {
        _audioPump?.Cancel();
        lock (_gate)
        {
            try
            {
                if (_ffmpeg is { HasExited: false })
                {
                    _ffmpeg.Kill(entireProcessTree: true);
                    _ffmpeg.WaitForExit(1500);
                }
            }
            catch { /* déjà arrêté */ }
            _ffmpeg?.Dispose();
            _ffmpeg = null;
        }
    }

    /// <summary>
    /// Remplit tout le cadre sans bandes noires : l'image est agrandie jusqu'à couvrir
    /// le format 16:9 puis recadrée au centre (avant : bandes noires sur les côtés dès
    /// que l'image de la caméra n'était pas exactement en 16:9).
    /// Partagé par le relais EECC TV, l'enregistrement et les sorties YouTube/Facebook.
    /// </summary>
    public static string FillFilter(int width, int height) =>
        $"scale={width}:{height}:force_original_aspect_ratio=increase:flags=lanczos," +
        $"crop={width}:{height},setsar=1";

    /// <summary>Arguments ffmpeg (exposés pour les tests).</summary>
    public static string BuildArguments(int port, string encoder, string directory, string session, int height, int bitrateKbps)
    {
        height = height >= 1000 ? 1080 : 720;
        var width = height == 1080 ? 1920 : 1280;
        var bitrate = Math.Clamp(bitrateKbps, 800, 12000);
        var rate = $"-b:v {bitrate}k -maxrate {bitrate}k -bufsize {bitrate * 2}k";
        var pixel = encoder.Contains("qsv", StringComparison.OrdinalIgnoreCase) ? "nv12" : "yuv420p";
        var video = encoder switch
        {
            "libx264" => $"-c:v libx264 -preset veryfast -tune zerolatency -profile:v high {rate} -sc_threshold 0",
            "h264_nvenc" => $"-c:v h264_nvenc -preset p4 -tune ll -rc cbr {rate}",
            "h264_qsv" => $"-c:v h264_qsv -preset faster {rate}",
            "h264_amf" => $"-c:v h264_amf -usage lowlatency -rc cbr {rate}",
            _ => $"-c:v {encoder} {rate}",
        };
        var gop = OutputFps * SegmentSeconds;
        var filter =
            $"fps={OutputFps}," +
            FillFilter(width, height) + "," +
            $"format={pixel}";
        var segment = Path.Combine(directory, $"seg_{session}_%05d.ts");
        var playlist = Path.Combine(directory, PlaylistName);

        return
            "-hide_banner -loglevel error " +
            // Vidéo : flux MJPEG de la régie, horodaté à la réception (cadence réelle).
            // Pas de -thread_queue_size : les versions récentes de ffmpeg (celle que
            // l'installateur télécharge) le refusent sur une entrée et le relais ne démarrait pas.
            // Analyse réduite à 0,1 s : démarrage immédiat, sans perdre le début du son.
            $"-fpsprobesize 0 -analyzeduration 100000 -use_wallclock_as_timestamps 1 -i http://127.0.0.1:{port}/live/stream " +
            // Audio : PCM du mélangeur, poussé en temps réel.
            "-probesize 32 -analyzeduration 0 -f s16le -ar 44100 -ac 2 -i pipe:0 " +
            "-map 0:v:0 -map 1:a:0 " +
            $"-vf \"{filter}\" -r {OutputFps} " +
            $"{video} -g {gop} -keyint_min {gop} -force_key_frames \"expr:gte(t,n_forced*{SegmentSeconds})\" " +
            "-c:a aac -b:a 128k -ar 44100 -ac 2 -af aresample=async=1000 " +
            $"-f hls -hls_time {SegmentSeconds} -hls_list_size 8 -hls_delete_threshold 8 " +
            "-hls_flags delete_segments+independent_segments+omit_endlist " +
            $"-hls_segment_filename \"{segment}\" \"{playlist}\"";
    }

    private async Task<bool> LaunchAsync(string ffmpeg, int port, string encoder, CancellationToken cancellationToken)
    {
        StopEncoder();
        var directory = _directory ?? Path.Combine(Path.GetTempPath(), "eecc-live");
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = BuildArguments(port, encoder, directory, _session, OutputHeight, VideoBitrateKbps),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
            },
        };
        try
        {
            if (!process.Start())
                return false;
        }
        catch
        {
            return false;
        }

        var pump = new CancellationTokenSource();
        var stdin = process.StandardInput.BaseStream;
        _ = PumpThread.Start(() => PumpAudio(stdin, pump.Token));
        lock (_gate)
        {
            _ffmpeg = process;
            _audioPump = pump;
        }
        await Task.Delay(2000, cancellationToken);
        return !process.HasExited;
    }

    /// <summary>Envoie l'audio au rythme réel (horloge), sans dérive : 100 ms de son toutes les 100 ms.</summary>
    private void PumpAudio(Stream stdin, CancellationToken cancellationToken)
    {
        const int frames = 4410; // 100 ms à 44,1 kHz
        var silence = new byte[frames * 4];
        var clock = Stopwatch.StartNew();
        long sent = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var pcm = RenderAudio?.Invoke(frames) ?? silence;
                if (pcm.Length != silence.Length)
                {
                    var fitted = new byte[silence.Length];
                    Buffer.BlockCopy(pcm, 0, fitted, 0, Math.Min(pcm.Length, fitted.Length));
                    pcm = fitted;
                }
                stdin.Write(pcm);
                stdin.Flush();
                sent++;
                // Thread.Sleep(100) seul dérivait (temps de calcul en plus) : on vise l'horloge.
                var wait = sent * 100 - clock.ElapsedMilliseconds;
                if (wait > 0)
                    Thread.Sleep((int)Math.Min(wait, 200));
            }
        }
        catch
        {
            // ffmpeg a fermé l'entrée.
        }
    }

    private async Task<bool> WaitForPlaylist(CancellationToken cancellationToken)
    {
        var playlist = Path.Combine(_directory ?? "", PlaylistName);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            // La boucle d'envoi publie la playlist dès que ses segments sont en ligne.
            if (_playlistPublished)
                return true;
            await Task.Delay(500, cancellationToken);
        }
        return File.Exists(playlist) && _playlistPublished;
    }

    private volatile bool _playlistPublished;

    private async Task UploadLoop(CancellationToken cancellationToken)
    {
        _playlistPublished = false;
        var uploaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lastPlaylist = "";
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var directory = _directory;
                var playlistPath = directory == null ? null : Path.Combine(directory, PlaylistName);
                if (playlistPath != null && File.Exists(playlistPath))
                {
                    var text = await ReadSharedAsync(playlistPath, cancellationToken);
                    var referenced = ParseSegments(text);

                    // 1) Les segments d'abord, dans l'ordre.
                    var allOnline = true;
                    foreach (var name in referenced)
                    {
                        if (uploaded.Contains(name))
                            continue;
                        var local = Path.Combine(directory!, name);
                        if (!File.Exists(local))
                            continue; // déjà supprimé par ffmpeg : il sort de la playlist
                        var bytes = await ReadSharedBytesAsync(local, cancellationToken);
                        if (await UploadAsync(name, bytes, "video/mp2t", "max-age=3600", cancellationToken))
                        {
                            uploaded.Add(name);
                            lock (_remoteSegments) _remoteSegments.Add(name);
                        }
                        else
                        {
                            allOnline = false;
                            break;
                        }
                    }

                    // 2) La playlist ensuite, seulement si tout ce qu'elle cite est en ligne.
                    if (allOnline && referenced.Count > 0 && text != lastPlaylist)
                    {
                        var body = Encoding.UTF8.GetBytes(text);
                        if (await UploadAsync(PlaylistName, body, "application/vnd.apple.mpegurl", "no-cache, max-age=0", cancellationToken))
                        {
                            lastPlaylist = text;
                            _playlistPublished = true;
                            Interlocked.Exchange(ref _lastPlaylistUploadTicks, DateTime.UtcNow.Ticks);
                        }
                    }

                    // 3) Ménage : segments sortis de la playlist depuis un moment.
                    var stale = uploaded.Where(n => !referenced.Contains(n)).ToList();
                    if (stale.Count > 12)
                    {
                        var toDelete = stale.Take(stale.Count - 4).ToArray();
                        if (await DeleteRemote(toDelete, cancellationToken))
                        {
                            foreach (var name in toDelete)
                            {
                                uploaded.Remove(name);
                                lock (_remoteSegments) _remoteSegments.Remove(name);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // Le prochain passage reprend l'envoi.
            }

            try { await Task.Delay(250, cancellationToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Noms des segments cités par une playlist HLS, dans l'ordre.</summary>
    public static List<string> ParseSegments(string playlist)
    {
        var list = new List<string>();
        foreach (var raw in playlist.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            list.Add(Path.GetFileName(line));
        }
        return list;
    }

    private static async Task<string> ReadSharedAsync(string path, CancellationToken cancellationToken) =>
        Encoding.UTF8.GetString(await ReadSharedBytesAsync(path, cancellationToken));

    /// <summary>Lecture tolérante : ffmpeg peut être en train de réécrire le fichier.</summary>
    private static async Task<byte[]> ReadSharedBytesAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, cancellationToken);
        return memory.ToArray();
    }

    private static async Task<bool> UploadAsync(string name, byte[] bytes, string contentType, string cacheControl, CancellationToken cancellationToken)
    {
        var (url, key) = EeccCloud.Resolve();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{url}/storage/v1/object/live/{RemoteFolder}/{name}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Add("apikey", key);
        request.Headers.Add("x-upsert", "true");
        StudioSecret.Authorize(request);
        // Durée de cache côté CDN Supabase : la playlist doit toujours être fraîche.
        request.Headers.TryAddWithoutValidation("cache-control", cacheControl);
        request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var response = await Http.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode;
    }

    private static async Task<bool> DeleteRemote(IEnumerable<string> names, CancellationToken cancellationToken)
    {
        try
        {
            var (url, key) = EeccCloud.Resolve();
            var prefixes = string.Join(",", names.Select(n => $"\"{RemoteFolder}/{n}\""));
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"{url}/storage/v1/object/live");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Headers.Add("apikey", key);
            StudioSecret.Authorize(request);
            request.Content = new StringContent($"{{\"prefixes\":[{prefixes}]}}", Encoding.UTF8, "application/json");
            using var response = await Http.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private static int ReadPort(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.IsLoopback || LanAddresses.IsPrivateIpv4Host(uri.Host)) &&
            uri.Port > 0)
        {
            return uri.Port;
        }
        return 8089;
    }

    private static class LanAddresses
    {
        public static bool IsPrivateIpv4Host(string host) =>
            System.Net.IPAddress.TryParse(host, out var ip) &&
            ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
    }
}

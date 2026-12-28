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
///   - qualité choisie selon le débit montant mesuré, et abaissée si l'envoi prend du retard
///     (1080p à 4,5 Mbit/s ne passait pas sur une connexion de 3 Mbit/s : le direct se figeait) ;
///   - une image clé toutes les 2 s : chaque segment démarre proprement ;
///   - segments envoyés AVANT la playlist, et playlist non mise en cache :
///     le téléphone ne demande jamais un segment absent (c'était la cause des coupures).
/// </summary>
public sealed class PublicProgramRelay
{
    /// <summary>Adresse que lisent les téléphones : elle suit le serveur réglé (EECC_SUPABASE_URL).</summary>
    public static string PlaybackUrl =>
        $"{EeccCloud.Resolve().Url}/storage/v1/object/public/live/program/index.m3u8";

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

    /// <summary>Une qualité de diffusion possible.</summary>
    public sealed record RelayQuality(int Height, int VideoKbps, int AudioKbps)
    {
        public int TotalKbps => VideoKbps + AudioKbps;
    }

    /// <summary>De la meilleure à la plus légère.</summary>
    public static IReadOnlyList<RelayQuality> Qualities { get; } =
    [
        new(1080, 4500, 128),
        new(720, 2500, 128),
        new(720, 1500, 96),
        new(480, 900, 96),
        new(360, 500, 64),
    ];

    /// <summary>Qualité la plus haute qui laisse 30 % de marge sur le débit montant mesuré.</summary>
    public static int ChooseQuality(double uploadKbps)
    {
        for (var i = 0; i < Qualities.Count; i++)
        {
            if (Qualities[i].TotalKbps * 1.3 <= uploadKbps)
                return i;
        }
        return Qualities.Count - 1;
    }

    private int _quality = 2;
    private int _restarts;
    private int _port;
    private string _encoder = "libx264";
    private string _ffmpegPath = "";

    /// <summary>Qualité en cours.</summary>
    public RelayQuality Quality => Qualities[_quality];

    /// <summary>Débit montant mesuré au lancement, en kbit/s.</summary>
    public double MeasuredUploadKbps { get; private set; }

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

        // Mesure de la connexion (et vérification que Supabase accepte l'envoi).
        var (kbps, problem) = await ProbeUploadAsync(cancellationToken);
        if (problem != null)
        {
            Detail = "Impossible d'envoyer le direct : " + problem;
            return false;
        }
        MeasuredUploadKbps = kbps;
        _quality = ChooseQuality(kbps);
        _port = port;
        _ffmpegPath = ffmpeg;
        _encoder = HardwareEncoderDetector.Detect(ffmpeg).H264EncoderName;
        _lastUploadProblem = null;
        _restarts = 0;

        if (!await LaunchAsync(0, false, cancellationToken) && _encoder != "libx264")
        {
            _encoder = "libx264";
            await LaunchAsync(0, false, cancellationToken);
        }

        if (_ffmpeg is not { HasExited: false })
        {
            Detail = "L'encodeur n'a pas démarré. Le direct reste sur le réseau local.";
            return false;
        }

        _uploads?.Cancel();
        _uploads = new CancellationTokenSource();
        _playlistPublished = false;
        _ = UploadLoop(_uploads.Token);
        var ready = await WaitForPlaylist(cancellationToken);
        Detail = ready
            ? Describe()
            : "Le flux public n'est pas encore prêt. " + (_lastUploadProblem ?? "La connexion est peut-être trop lente.");
        return ready;
    }

    private string Describe()
    {
        var french = CultureInfo.GetCultureInfo("fr-FR");
        var text = string.Format(french, "Direct EECC TV en {0}p, {1:0.0} Mbit/s (débit montant mesuré : {2:0.0} Mbit/s).",
            Quality.Height, Quality.TotalKbps / 1000.0, MeasuredUploadKbps / 1000.0);
        if (MeasuredUploadKbps < Quality.TotalKbps * 1.1)
            text += " Connexion très faible : le direct risque de se couper.";
        return text;
    }

    /// <summary>Envoie un fichier d'essai : débit montant en kbit/s, ou la raison du refus.</summary>
    private static async Task<(double Kbps, string? Problem)> ProbeUploadAsync(CancellationToken cancellationToken)
    {
        const string name = "probe.bin";
        try
        {
            var warmup = await UploadAsync(name, RandomBytes(16 * 1024), "application/octet-stream", "no-cache", cancellationToken);
            if (warmup != null)
                return (0, warmup);
            var sample = RandomBytes(384 * 1024);
            var clock = Stopwatch.StartNew();
            var problem = await UploadAsync(name, sample, "application/octet-stream", "no-cache", cancellationToken);
            clock.Stop();
            _ = DeleteRemote([name], CancellationToken.None);
            if (problem != null)
                return (0, problem);
            return (sample.Length * 8.0 / Math.Max(0.05, clock.Elapsed.TotalSeconds) / 1000.0, null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return (0, "pas de réponse de Supabase (" + ex.GetType().Name + "). Vérifiez Internet.");
        }
    }

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        Random.Shared.NextBytes(bytes);
        return bytes;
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
    public static string BuildArguments(int port, string encoder, string directory, string session, int height, int bitrateKbps,
        int audioKbps = 128, int startNumber = 0, bool discontinuity = false)
    {
        height = height >= 1000 ? 1080 : height >= 700 ? 720 : height >= 450 ? 480 : 360;
        var width = height switch { 1080 => 1920, 720 => 1280, 480 => 854, _ => 640 };
        var bitrate = Math.Clamp(bitrateKbps, 300, 12000);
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
            $"-c:a aac -b:a {Math.Clamp(audioKbps, 32, 192)}k -ar 44100 -ac 2 -af aresample=async=1000 " +
            $"-f hls -hls_time {SegmentSeconds} -hls_list_size 8 -hls_delete_threshold 8 " +
            $"-hls_flags delete_segments+independent_segments+omit_endlist{(discontinuity ? "+discont_start" : "")} " +
            $"-start_number {Math.Max(0, startNumber)} " +
            $"-hls_segment_filename \"{segment}\" \"{playlist}\"";
    }

    private async Task<bool> LaunchAsync(int startNumber, bool discontinuity, CancellationToken cancellationToken)
    {
        StopEncoder();
        var directory = _directory ?? Path.Combine(Path.GetTempPath(), "eecc-live");
        // L'ancienne liste ne doit pas être relue pendant que le nouvel encodeur démarre.
        try { File.Delete(Path.Combine(directory, PlaylistName)); }
        catch { /* elle sera réécrite */ }
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                Arguments = BuildArguments(_port, _encoder, directory, _session, Quality.Height, Quality.VideoKbps,
                    Quality.AudioKbps, startNumber, discontinuity),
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
        // La boucle d'envoi publie la playlist dès que ses premiers segments sont en ligne.
        for (var attempt = 0; attempt < 60; attempt++)
        {
            if (_playlistPublished)
                return true;
            await Task.Delay(500, cancellationToken);
        }
        return _playlistPublished;
    }

    private volatile bool _playlistPublished;
    private volatile string? _lastUploadProblem;

    private async Task UploadLoop(CancellationToken cancellationToken)
    {
        var uploaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recent = new Queue<double>();
        var lastPlaylist = "";
        var changedAt = Stopwatch.StartNew();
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

                    // 1) Les segments, du plus ancien au plus récent. En retard de plus de deux,
                    //    on abandonne les plus anciens pour rester au plus près du direct.
                    var pending = referenced
                        .Where(n => !uploaded.Contains(n) && !skipped.Contains(n) && File.Exists(Path.Combine(directory!, n)))
                        .ToList();
                    var behind = pending.Count > 2 && uploaded.Count > 0;
                    if (behind)
                    {
                        foreach (var old in pending.Take(pending.Count - 2))
                            skipped.Add(old);
                        pending = pending.Skip(pending.Count - 2).ToList();
                    }

                    foreach (var name in pending)
                    {
                        var local = Path.Combine(directory!, name);
                        if (!File.Exists(local))
                            continue;
                        var bytes = await ReadSharedBytesAsync(local, cancellationToken);
                        var clock = Stopwatch.StartNew();
                        var problem = await UploadAsync(name, bytes, "video/mp2t", "max-age=3600", cancellationToken);
                        if (problem != null)
                        {
                            _lastUploadProblem = problem;
                            Detail = "Envoi du direct interrompu : " + problem;
                            break;
                        }
                        uploaded.Add(name);
                        lock (_remoteSegments) _remoteSegments.Add(name);
                        recent.Enqueue(clock.Elapsed.TotalSeconds);
                        while (recent.Count > 3)
                            recent.Dequeue();

                        // 2) La playlist après chaque segment : elle ne cite que des images en ligne.
                        lastPlaylist = await PublishPlaylist(text, uploaded, lastPlaylist, cancellationToken);
                    }

                    // 3) La connexion ne suit pas : on passe à la qualité inférieure.
                    var tooSlow = behind || (recent.Count == 3 && recent.Average() > SegmentSeconds * 0.9);
                    if (tooSlow && _quality < Qualities.Count - 1 && changedAt.Elapsed.TotalSeconds > 12)
                    {
                        _quality++;
                        changedAt.Restart();
                        recent.Clear();
                        Detail = "Connexion lente : " + Describe();
                        var next = referenced.Select(SegmentNumber).DefaultIfEmpty(-1).Max() + 2;
                        _restarts++;
                        await LaunchAsync(next, true, cancellationToken);
                    }

                    // 4) Ménage : segments sortis de la playlist depuis un moment.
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
            catch (Exception ex)
            {
                // Le prochain passage reprend l'envoi.
                _lastUploadProblem = "erreur réseau (" + ex.GetType().Name + ")";
            }

            try { await Task.Delay(200, cancellationToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<string> PublishPlaylist(string local, HashSet<string> uploaded, string last, CancellationToken cancellationToken)
    {
        var online = OnlinePlaylist(local, uploaded, _restarts);
        if (online == null || online == last)
            return last;
        var problem = await UploadAsync(PlaylistName, Encoding.UTF8.GetBytes(online), "application/vnd.apple.mpegurl", "no-cache, max-age=0", cancellationToken);
        if (problem != null)
        {
            _lastUploadProblem = problem;
            return last;
        }
        _playlistPublished = true;
        Interlocked.Exchange(ref _lastPlaylistUploadTicks, DateTime.UtcNow.Ticks);
        return online;
    }

    /// <summary>
    /// La playlist telle que les téléphones peuvent la lire : uniquement la dernière suite
    /// continue de segments réellement en ligne. Null s'il n'y en a aucun.
    /// </summary>
    public static string? OnlinePlaylist(string playlist, ISet<string> online, int restarts = 0)
    {
        var header = new List<string>();
        var entries = new List<(List<string> Tags, string Name)>();
        var tags = new List<string>();
        var sequence = 0;
        foreach (var raw in playlist.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.Ordinal))
                _ = int.TryParse(line.AsSpan(line.IndexOf(':') + 1), out sequence);
            else if (line.StartsWith("#EXT-X-DISCONTINUITY-SEQUENCE", StringComparison.Ordinal))
                continue;   // ffmpeg ne compte que depuis son dernier redémarrage : recalculé plus bas
            else if (line.StartsWith("#EXTINF", StringComparison.Ordinal) || line == "#EXT-X-DISCONTINUITY")
                tags.Add(line);
            else if (line.StartsWith('#'))
                header.Add(line);
            else
            {
                entries.Add((tags, line));
                tags = [];
            }
        }

        var last = entries.FindLastIndex(e => online.Contains(Path.GetFileName(e.Name)));
        if (last < 0)
            return null;
        var first = last;
        while (first > 0 && online.Contains(Path.GetFileName(entries[first - 1].Name)))
            first--;

        var text = new StringBuilder();
        foreach (var line in header)
            text.Append(line).Append('\n');
        text.Append("#EXT-X-MEDIA-SEQUENCE:").Append(sequence + first).Append('\n');
        // Changements de qualité déjà sortis de la liste : le lecteur doit continuer à les compter.
        var passed = restarts - entries.Skip(first).Take(last - first + 1).Count(e => e.Tags.Contains("#EXT-X-DISCONTINUITY"));
        if (passed > 0)
            text.Append("#EXT-X-DISCONTINUITY-SEQUENCE:").Append(passed).Append('\n');
        for (var i = first; i <= last; i++)
        {
            foreach (var tag in entries[i].Tags)
                text.Append(tag).Append('\n');
            text.Append(entries[i].Name).Append('\n');
        }
        return text.ToString();
    }

    private static int SegmentNumber(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        return int.TryParse(stem.AsSpan(stem.LastIndexOf('_') + 1), out var number) ? number : 0;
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

    /// <summary>Envoie un fichier. Null si tout va bien, sinon la réponse de Supabase.</summary>
    private static async Task<string?> UploadAsync(string name, byte[] bytes, string contentType, string cacheControl, CancellationToken cancellationToken)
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
        if (response.IsSuccessStatusCode)
            return null;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return "Supabase a répondu " + (int)response.StatusCode + " " + (body.Length > 160 ? body[..160] : body);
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

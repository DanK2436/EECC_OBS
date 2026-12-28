using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace EeccStudio.Broadcast;

/// <summary>
/// Même projet Supabase que l'application EECC TV.
/// La clé publiable est celle déjà livrée dans l'application. La clé service, si elle est définie, reste prioritaire.
/// </summary>
public static class EeccCloud
{
    public const string ProjectUrl = "https://rwojdiomftillhsamjal.supabase.co";
    public const string PublishableKey = "sb_publishable_GjqG64b82uXaDQzGJmo3Aw_pIcpjxKb";

    public static (string Url, string Key) Resolve()
    {
        var url = Environment.GetEnvironmentVariable("EECC_SUPABASE_URL");
        var service = Environment.GetEnvironmentVariable("EECC_SUPABASE_SERVICE_KEY");
        if (!string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(service))
            return (url.TrimEnd('/'), service.Trim());

        var anon = Environment.GetEnvironmentVariable("EECC_SUPABASE_ANON_KEY");
        return (string.IsNullOrWhiteSpace(url) ? ProjectUrl : url.TrimEnd('/'),
            string.IsNullOrWhiteSpace(anon) ? PublishableKey : anon.Trim());
    }
}

/// <summary>Résultat d'une publication du direct dans EECC TV.</summary>
public sealed record LivePublishResult(bool IsLive, string Message);

/// <summary>
/// Écrit le direct dans Supabase pour qu'EECC TV l'affiche.
///
/// Règle : EECC TV n'annonce « En direct » que si un flux est réellement lisible.
///   - le direct n'est publié qu'une fois la première playlist HLS en ligne ;
///   - tant qu'il dure, la régie envoie un battement de cœur toutes les 10 s,
///     seulement si le relais envoie encore des images ;
///   - sans battement de cœur pendant 45 s (régie fermée, plantée, Internet coupé),
///     Supabase ne présente plus le direct aux téléphones (voir get_studio_live).
/// </summary>
public static class EeccTvCatalog
{
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);

    private static readonly object HeartbeatGate = new();
    private static CancellationTokenSource? _heartbeat;
    private static bool _heartbeatNeedsRelay;

    /// <summary>Vrai tant que le direct est annoncé dans EECC TV par cette régie.</summary>
    public static bool IsLiveAnnounced { get; private set; }

    /// <summary>Compatibilité : publie et renvoie seulement le message.</summary>
    public static async Task<string> PublishLiveAsync(
        string playbackUrl,
        string title,
        string speaker = "",
        CancellationToken cancellationToken = default,
        int localPort = 8089) =>
        (await TryPublishLiveAsync(playbackUrl, title, speaker, cancellationToken, localPort)).Message;

    public static async Task<LivePublishResult> TryPublishLiveAsync(
        string playbackUrl,
        string title,
        string speaker = "",
        CancellationToken cancellationToken = default,
        int localPort = 8089)
    {
        var playback = playbackUrl;
        var usesRelay =
            playback.Contains("/live/", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(playback, PublicProgramRelay.PlaybackUrl, StringComparison.OrdinalIgnoreCase);

        if (usesRelay)
        {
            var localIngest = $"http://127.0.0.1:{(localPort > 0 ? localPort : 8089)}/live/stream";
            bool ready;
            try
            {
                ready = await PublicProgramRelay.Shared.StartAsync(localIngest, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ready = false;
            }

            if (!ready)
            {
                // Ne jamais annoncer un direct que les téléphones ne peuvent pas lire :
                // c'était la cause de l'écran noir dans EECC TV.
                var detail = PublicProgramRelay.Shared.Detail ?? "Le flux cloud n'a pas démarré.";
                PublicProgramRelay.Shared.Stop();
                return new LivePublishResult(false,
                    "Le direct n'est pas annoncé dans EECC TV : " + detail +
                    " Vérifiez la connexion Internet de la régie puis relancez la diffusion.");
            }
            playback = PublicProgramRelay.PlaybackUrl;
        }

        var (url, key) = EeccCloud.Resolve();
        var (ok, message) = await SendAsync(url, key, title, speaker, playback, live: true, cancellationToken);
        if (!ok)
        {
            if (usesRelay)
                PublicProgramRelay.Shared.Stop();
            return new LivePublishResult(false, message);
        }

        IsLiveAnnounced = true;
        StartHeartbeat(usesRelay);
        return new LivePublishResult(true, message + (usesRelay ? " " + PublicProgramRelay.Shared.Detail : ""));
    }

    /// <summary>
    /// Battement de cœur : prouve à Supabase que la régie diffuse encore.
    /// Rien n'est envoyé si le relais cloud ne publie plus d'images.
    /// </summary>
    private static void StartHeartbeat(bool needsRelay)
    {
        CancellationTokenSource cts;
        lock (HeartbeatGate)
        {
            _heartbeat?.Cancel();
            _heartbeat = cts = new CancellationTokenSource();
            _heartbeatNeedsRelay = needsRelay;
        }

        _ = Task.Run(async () =>
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(HeartbeatInterval, cts.Token);
                    if (_heartbeatNeedsRelay && !PublicProgramRelay.Shared.IsHealthy)
                        continue;
                    var (url, key) = EeccCloud.Resolve();
                    using var request = new HttpRequestMessage(HttpMethod.Post, url + "/rest/v1/rpc/studio_live_heartbeat")
                    {
                        Content = new StringContent(
                            JsonSerializer.Serialize(new { p_secret = StudioSecret.Current }),
                            Encoding.UTF8,
                            "application/json"),
                    };
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                    request.Headers.Add("apikey", key);
                    using var response = await http.SendAsync(request, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    // Raté réseau : le prochain battement réessaie.
                }
            }
        });
    }

    private static void StopHeartbeat()
    {
        lock (HeartbeatGate)
        {
            _heartbeat?.Cancel();
            _heartbeat = null;
        }
    }

    public static async Task UpdateCaptionAsync(string title, string speaker, string theme, CancellationToken cancellationToken = default)
    {
        var (url, key) = EeccCloud.Resolve();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        http.DefaultRequestHeaders.Add("apikey", key);
        using var request = new HttpRequestMessage(HttpMethod.Post, url + "/rest/v1/rpc/studio_set_live_caption")
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                p_title = title,
                p_speaker = speaker,
                p_theme = theme,
                p_secret = StudioSecret.Current,
            }), Encoding.UTF8, "application/json"),
        };
        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Supabase " + (int)response.StatusCode);
    }

    public static async Task<string> EndLiveAsync(CancellationToken cancellationToken = default)
    {
        StopHeartbeat();
        IsLiveAnnounced = false;
        PublicProgramRelay.Shared.Stop();
        var (url, key) = EeccCloud.Resolve();
        return (await SendAsync(url, key, "", "", "", live: false, cancellationToken)).Message;
    }

    /// <summary>
    /// À la fermeture de la régie : termine le direct sans bloquer plus de quelques secondes.
    /// Exécuté hors du fil de l'interface pour éviter tout blocage.
    /// </summary>
    public static void EndLiveOnExit(TimeSpan timeout)
    {
        if (!IsLiveAnnounced && _heartbeat == null)
        {
            PublicProgramRelay.Shared.Stop();
            return;
        }
        try
        {
            Task.Run(() => EndLiveAsync()).Wait(timeout);
        }
        catch
        {
            // Sans réseau, le direct s'éteint de lui-même dans EECC TV après 45 s.
        }
    }

    private static async Task<(bool Ok, string Message)> SendAsync(string baseUrl, string key, string title, string speaker, string playbackUrl, bool live, CancellationToken cancellationToken)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            http.DefaultRequestHeaders.Add("apikey", key);
            var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/rest/v1/rpc/publish_studio_live")
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    p_title = title,
                    p_speaker = speaker,
                    p_url = playbackUrl,
                    p_live = live,
                    p_secret = StudioSecret.Current,
                }), Encoding.UTF8, "application/json"),
            };
            var response = await http.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.IsSuccessStatusCode)
                return (true, live
                    ? "Le direct est publié dans Supabase. EECC TV peut l'afficher."
                    : "Le direct est terminé dans Supabase.");

            return (false, "Supabase a refusé la publication (" + (int)response.StatusCode + "). "
                + Trim(body)
                + " Appliquez la migration studio_live si la fonction publish_studio_live n'existe pas encore.");
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Net.Sockets.SocketException or TaskCanceledException or TimeoutException)
        {
            return (false, "Pas de connexion Internet : vérifiez le réseau de la régie.");
        }
        catch (Exception ex)
        {
            return (false, "Supabase n'a pas répondu (" + ex.GetType().Name + ").");
        }
    }

    private static string Trim(string body) =>
        body.Length <= 180 ? body : body[..180];
}

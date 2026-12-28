using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace EeccStudio.Broadcast;

/// <summary>
/// Le serveur auquel la régie parle : le même que l'application EECC TV.
/// Par défaut le projet Supabase ; sinon le serveur EECC dont l'adresse est saisie dans
/// Paramètres → Serveur. Les variables Windows EECC_SUPABASE_* restent prioritaires.
/// La clé publiable est celle déjà livrée dans l'application.
/// </summary>
public static class EeccCloud
{
    public const string ProjectUrl = "https://rwojdiomftillhsamjal.supabase.co";
    public const string PublishableKey = "sb_publishable_GjqG64b82uXaDQzGJmo3Aw_pIcpjxKb";

    private static string _settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EECC_Studio", "serveur.json");
    private static (string Url, string Key)? _saved;
    private static bool _read;

    /// <summary>Le fichier où l'adresse saisie est gardée.</summary>
    public static string SettingsPath
    {
        get => _settingsPath;
        set
        {
            _settingsPath = value;
            _read = false;
        }
    }

    /// <summary>Vrai si l'adresse est imposée par la variable Windows EECC_SUPABASE_URL.</summary>
    public static bool ForcedByEnvironment =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("EECC_SUPABASE_URL"));

    /// <summary>Le serveur saisi dans les paramètres, s'il y en a un.</summary>
    public static (string Url, string Key)? Saved
    {
        get
        {
            if (_read)
                return _saved;
            _saved = null;
            try
            {
                if (File.Exists(SettingsPath))
                {
                    using var json = JsonDocument.Parse(File.ReadAllText(SettingsPath));
                    var url = json.RootElement.GetProperty("url").GetString();
                    var key = json.RootElement.GetProperty("key").GetString();
                    if (!string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(key))
                        _saved = (url, key);
                }
            }
            catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException
                                          or InvalidOperationException or UnauthorizedAccessException)
            {
                // Fichier abîmé : la régie revient au réglage par défaut plutôt que de s'arrêter.
            }
            _read = true;
            return _saved;
        }
    }

    public static void Save(string url, string key)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new { url, key }));
        _read = false;
    }

    public static void Forget()
    {
        File.Delete(SettingsPath);
        _read = false;
    }

    /// <summary>« 192.168.1.20 » devient « http://192.168.1.20 ». Hors du réseau local, https.</summary>
    public static string NormalizeAddress(string text)
    {
        var typed = (text ?? "").Trim().TrimEnd('/');
        if (typed.Length > 0 && !typed.Contains("://", StringComparison.Ordinal))
        {
            var bare = typed.Split('/', ':')[0];
            typed = (IsLocalHost(bare) ? "http://" : "https://") + typed;
        }
        if (!Uri.TryCreate(typed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.UserInfo.Length > 0 || uri.Host.Length == 0)
            throw new ArgumentException("Adresse attendue : http://192.168.1.20 ou https://api.mon-eglise.org");
        if (uri.Scheme == Uri.UriSchemeHttp && !IsLocalHost(uri.Host))
            throw new ArgumentException("Hors du réseau de l'église, l'adresse doit commencer par https:// " +
                                        "(sinon les mots de passe circuleraient en clair).");
        return uri.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>Une adresse qui ne désigne quelque chose que sur ce PC ou ce réseau.</summary>
    public static bool IsLocalHost(string host)
    {
        if (System.Net.IPAddress.TryParse(host, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                   (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
        }
        return !host.Contains('.') || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Demande au serveur sa clé publique : l'adresse suffit à la personne.</summary>
    public static async Task<(string Url, string Key)> DiscoverAsync(
        string address, HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
    {
        var url = NormalizeAddress(address);
        using var http = handler == null ? new HttpClient() : new HttpClient(handler, false);
        http.Timeout = TimeSpan.FromSeconds(8);
        try
        {
            var body = await http.GetStringAsync(url + "/eecc/serveur", cancellationToken);
            using var json = JsonDocument.Parse(body);
            var key = json.RootElement.GetProperty("anon_key").GetString();
            if (json.RootElement.GetProperty("name").GetString() == "EECC" && !string.IsNullOrWhiteSpace(key))
                return (url, key);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException
                                      or InvalidOperationException or TaskCanceledException)
        {
            throw new InvalidOperationException(
                $"Aucun serveur EECC ne répond à {url}. Vérifiez l'adresse et que le serveur est allumé.", e);
        }
        throw new InvalidOperationException($"{url} n'est pas un serveur EECC.");
    }

    public static (string Url, string Key) Resolve()
    {
        var url = Environment.GetEnvironmentVariable("EECC_SUPABASE_URL");
        var service = Environment.GetEnvironmentVariable("EECC_SUPABASE_SERVICE_KEY");
        if (!string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(service))
            return (url.TrimEnd('/'), service.Trim());

        if (string.IsNullOrWhiteSpace(url) && Saved is { } server)
            return server;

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

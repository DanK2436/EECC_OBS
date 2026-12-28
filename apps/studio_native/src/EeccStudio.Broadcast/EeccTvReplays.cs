using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace EeccStudio.Broadcast;

/// <summary>Un replay publié dans EECC TV (la vidéo reste sur YouTube, Facebook, TikTok…).</summary>
public sealed record ReplayLink(string Id, string Platform, string Url, string Title, DateTimeOffset Date)
{
    public string PlatformLabel => EeccTvReplays.PlatformLabel(Platform);
}

/// <summary>
/// Liens de replay des cultes terminés, affichés dans l'onglet « Replays » d'EECC TV.
/// EECC TV n'héberge pas les vidéos : il ouvre le lien dans l'application de la plateforme.
/// </summary>
public static class EeccTvReplays
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    /// <summary>Plateforme reconnue à partir du lien (même règle que Supabase).</summary>
    public static string DetectPlatform(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return "other";
        var host = uri.Host.ToLowerInvariant();
        static bool Is(string host, string domain) => host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
        if (Is(host, "youtube.com") || Is(host, "youtu.be")) return "youtube";
        if (Is(host, "facebook.com") || Is(host, "fb.watch") || Is(host, "fb.com")) return "facebook";
        if (Is(host, "tiktok.com")) return "tiktok";
        if (Is(host, "vimeo.com")) return "vimeo";
        return "other";
    }

    public static string PlatformLabel(string platform) => platform switch
    {
        "youtube" => "YouTube",
        "facebook" => "Facebook",
        "tiktok" => "TikTok",
        "vimeo" => "Vimeo",
        _ => "Autre site",
    };

    /// <summary>Vrai si le lien peut être publié : https, ou une vidéo de notre propre serveur.</summary>
    public static bool IsValidLink(string url) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
        ((uri.Scheme == Uri.UriSchemeHttps && uri.Host.Contains('.', StringComparison.Ordinal)) ||
         url.Trim().StartsWith(EeccCloud.Resolve().Url + "/", StringComparison.OrdinalIgnoreCase));

    public static async Task<IReadOnlyList<ReplayLink>> ListAsync(CancellationToken cancellationToken = default)
    {
        var (url, key) = EeccCloud.Resolve();
        using var request = new HttpRequestMessage(HttpMethod.Get,
            url + "/rest/v1/platform_replays?select=id,platform,url,created_at,events(title,start_time)" +
            "&availability_status=in.(available,unverified)&order=created_at.desc&limit=100");
        Authorize(request, key);
        using var response = await Http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Supabase " + (int)response.StatusCode + " : " + Trim(body));

        var list = new List<ReplayLink>();
        using var json = JsonDocument.Parse(body);
        foreach (var row in json.RootElement.EnumerateArray())
        {
            var title = "Culte EECC";
            DateTimeOffset date = DateTimeOffset.Now;
            if (row.TryGetProperty("events", out var ev) && ev.ValueKind == JsonValueKind.Object)
            {
                if (ev.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } s)
                    title = s;
                if (ev.TryGetProperty("start_time", out var st) && st.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(st.GetString(), out var parsed))
                    date = parsed;
            }
            list.Add(new ReplayLink(
                row.GetProperty("id").GetString() ?? "",
                row.TryGetProperty("platform", out var p) ? p.GetString() ?? "other" : "other",
                row.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                title,
                date));
        }
        return list;
    }

    /// <summary>
    /// Publie un lien. Les liens d'un même culte (même titre, moins de 7 jours) sont regroupés.
    /// Titre vide = rattaché au dernier direct diffusé.
    /// </summary>
    public static async Task PublishAsync(string link, string title, string speaker, CancellationToken cancellationToken = default)
    {
        if (!IsValidLink(link))
            throw new ArgumentException("Collez un lien complet qui commence par https://");
        await CallAsync("studio_publish_replay", new
        {
            p_secret = StudioSecret.Current,
            p_url = link.Trim(),
            p_title = title.Trim(),
            p_speaker = speaker.Trim(),
        }, cancellationToken);
    }

    public static Task DeleteAsync(string id, CancellationToken cancellationToken = default) =>
        CallAsync("studio_delete_replay", new { p_secret = StudioSecret.Current, p_id = id }, cancellationToken);

    private static async Task CallAsync(string function, object payload, CancellationToken cancellationToken)
    {
        var (url, key) = EeccCloud.Resolve();
        using var request = new HttpRequestMessage(HttpMethod.Post, url + "/rest/v1/rpc/" + function)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        Authorize(request, key);
        using var response = await Http.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
            return;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if ((int)response.StatusCode == 404)
            throw new InvalidOperationException(
                "La fonction " + function + " n'existe pas encore dans Supabase. Appliquez la migration 20261221000000_live_heartbeat_and_replays.sql.");
        throw new InvalidOperationException("Supabase " + (int)response.StatusCode + " : " + Trim(body));
    }

    private static void Authorize(HttpRequestMessage request, string key)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Add("apikey", key);
    }

    private static string Trim(string body) => body.Length <= 200 ? body : body[..200];
}

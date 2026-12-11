using System.Text.Json;

namespace EeccStudio.Core.Pairing;

/// <summary>
/// Jeton d'appairage à usage unique. Il n'est pas un secret permanent du Studio.
/// </summary>
public sealed class PairingTicket
{
    public const int TokenByteLength = 16;

    public string Token { get; }
    public string StudioName { get; }
    public string LanIpv4 { get; }
    public int Port { get; }
    public DateTimeOffset ExpiresAt { get; }
    public bool Consumed { get; internal set; }

    internal PairingTicket(string token, string studioName, string lanIpv4, int port, DateTimeOffset expiresAt)
    {
        Token = token;
        StudioName = studioName;
        LanIpv4 = lanIpv4;
        Port = port;
        ExpiresAt = expiresAt;
    }

    public string ToQrJson() => ToQrJson(null, null, null, null);

    public string ToQrJson(string? routerGateway, string? sessionCode, string? supabaseUrl, string? supabaseAnonKey)
    {
        var payload = new Dictionary<string, object>
        {
            ["v"] = 1,
            ["studio_name"] = StudioName,
            ["studio_ip"] = LanIpv4,
            ["port"] = Port,
            ["token"] = Token,
            ["exp"] = ExpiresAt.ToUnixTimeSeconds(),
            ["path"] = "/camera/control",
            ["codec"] = "jpeg_stream",
            ["transport"] = string.IsNullOrWhiteSpace(sessionCode) ? "ws-jpeg" : "router-supabase-ws",
        };
        if (!string.IsNullOrWhiteSpace(routerGateway))
            payload["router_gateway"] = routerGateway;
        if (!string.IsNullOrWhiteSpace(sessionCode))
            payload["session_code"] = sessionCode;
        if (!string.IsNullOrWhiteSpace(supabaseUrl))
            payload["supabase_url"] = supabaseUrl;
        if (!string.IsNullOrWhiteSpace(supabaseAnonKey))
            payload["supabase_anon_key"] = supabaseAnonKey;
        return JsonSerializer.Serialize(payload);
    }
}

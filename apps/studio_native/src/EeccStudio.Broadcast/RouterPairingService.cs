using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace EeccStudio.Broadcast;

public sealed record RouterDeviceInfo(
    string DeviceId,
    string DeviceName,
    string Platform,
    string? LocalIp,
    bool IsConnected,
    bool IsMuted,
    DateTimeOffset LastHeartbeatAt);

/// <summary>
/// Synchronise la session d'appairage QR du Studio avec la table Supabase `camera_router_sessions`
/// et détecte la passerelle routeur afin de relier EECC Caméra via le routeur.
/// </summary>
public static class RouterPairingService
{
    public static string? DetectRouterGateway(string? localIpv4)
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;
                var props = nic.GetIPProperties();
                var matchesLan = string.IsNullOrWhiteSpace(localIpv4) ||
                    props.UnicastAddresses.Any(u =>
                        u.Address.AddressFamily == AddressFamily.InterNetwork &&
                        u.Address.ToString() == localIpv4);
                if (!matchesLan)
                    continue;

                var gw = props.GatewayAddresses
                    .Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().Equals("0.0.0.0", StringComparison.Ordinal));
                if (gw != null)
                    return gw.ToString();
            }
        }
        catch
        {
            // Fallback silencieux
        }
        return null;
    }

    public static async Task<(bool Ok, string Message)> UpsertSessionAsync(
        string sessionCode,
        string sessionToken,
        string studioName,
        string studioHost,
        string? routerGateway,
        int routerPort,
        int maxCameras = 32,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var (url, key) = EeccCloud.Resolve();
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            http.DefaultRequestHeaders.Add("apikey", key);
            var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/rest/v1/rpc/studio_upsert_router_session")
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    p_secret = StudioSecret.Current,
                    p_session_code = sessionCode,
                    p_session_token = sessionToken,
                    p_studio_name = studioName,
                    p_studio_host = studioHost,
                    p_router_gateway = routerGateway ?? "",
                    p_router_port = routerPort,
                    p_max_cameras = maxCameras,
                }), Encoding.UTF8, "application/json"),
            };

            using var resp = await http.SendAsync(req, cancellationToken);
            if (resp.IsSuccessStatusCode)
            {
                var gwText = string.IsNullOrWhiteSpace(routerGateway) ? studioHost : routerGateway;
                return (true, $"Session routeur ({gwText}) enregistrée dans Supabase.");
            }
            return (false, $"Supabase ({(int)resp.StatusCode})");
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or TaskCanceledException or TimeoutException)
        {
            return (false, "Veuillez Vérifier votre Connexion Internet");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static async Task<List<RouterDeviceInfo>> FetchSessionDevicesAsync(string sessionCode, CancellationToken cancellationToken = default)
    {
        try
        {
            var (url, key) = EeccCloud.Resolve();
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            http.DefaultRequestHeaders.Add("apikey", key);

            var sessResp = await http.GetAsync(
                $"{url}/rest/v1/camera_router_sessions?select=id&session_code=eq.{Uri.EscapeDataString(sessionCode)}&limit=1",
                cancellationToken);
            if (!sessResp.IsSuccessStatusCode)
                return new List<RouterDeviceInfo>();

            var sessJson = await sessResp.Content.ReadAsStringAsync(cancellationToken);
            using var sessDoc = JsonDocument.Parse(sessJson);
            if (sessDoc.RootElement.ValueKind != JsonValueKind.Array || sessDoc.RootElement.GetArrayLength() == 0)
                return new List<RouterDeviceInfo>();

            var sessionId = sessDoc.RootElement[0].GetProperty("id").GetString();
            if (string.IsNullOrWhiteSpace(sessionId))
                return new List<RouterDeviceInfo>();

            var devResp = await http.GetAsync(
                $"{url}/rest/v1/camera_router_devices?select=device_id,device_name,platform,local_ip,is_connected,is_muted,last_heartbeat_at&session_id=eq.{Uri.EscapeDataString(sessionId)}&order=last_heartbeat_at.desc",
                cancellationToken);
            if (!devResp.IsSuccessStatusCode)
                return new List<RouterDeviceInfo>();

            var devJson = await devResp.Content.ReadAsStringAsync(cancellationToken);
            using var devDoc = JsonDocument.Parse(devJson);
            var list = new List<RouterDeviceInfo>();
            foreach (var item in devDoc.RootElement.EnumerateArray())
            {
                list.Add(new RouterDeviceInfo(
                    item.TryGetProperty("device_id", out var dId) ? dId.GetString() ?? "" : "",
                    item.TryGetProperty("device_name", out var dName) ? dName.GetString() ?? "EECC Cam" : "EECC Cam",
                    item.TryGetProperty("platform", out var plat) ? plat.GetString() ?? "mobile" : "mobile",
                    item.TryGetProperty("local_ip", out var lip) && lip.ValueKind == JsonValueKind.String ? lip.GetString() : null,
                    item.TryGetProperty("is_connected", out var conn) && conn.ValueKind == JsonValueKind.True,
                    item.TryGetProperty("is_muted", out var muted) && muted.ValueKind == JsonValueKind.True,
                    item.TryGetProperty("last_heartbeat_at", out var hb) && hb.TryGetDateTimeOffset(out var dt) ? dt : DateTimeOffset.UtcNow
                ));
            }
            return list;
        }
        catch
        {
            return new List<RouterDeviceInfo>();
        }
    }
}

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace EeccStudio.Broadcast;

public sealed record AdminAuthSession(
    string AccessToken,
    string UserId,
    string Email,
    string Role,
    bool RequiresOtp,
    string? MaskedOtpEmail,
    int OtpValidityMinutes);

public sealed record DailyPoint(string Day, long Count);

public sealed record ContentStatRow(string ContentType, string ContentId, string ContentTitle, long Views, long Comments);

public sealed record CurrencyTotalRow(string Currency, decimal ConfirmedTotal, decimal PendingTotal, long ConfirmedCount);

public sealed record StudioAnalyticsData(
    long TotalUsers,
    long VerifiedUsers,
    long LiveViewers24h,
    long TotalViews,
    long TotalComments,
    List<DailyPoint> SignupsDaily,
    List<ContentStatRow> ContentStats,
    List<CurrencyTotalRow> DonationsByCurrency);

public sealed record DonationRow(
    string Reference,
    string DonorName,
    decimal Amount,
    string Currency,
    string Method,
    string Channel,
    string Status,
    DateTimeOffset CreatedAt);

public sealed record AuditLogRow(
    long Id,
    string Action,
    string EntityType,
    string EntityId,
    string MetadataJson,
    DateTimeOffset CreatedAt);

public sealed record WithdrawalRow(
    Guid Id,
    string Reference,
    decimal AmountGross,
    decimal AmountNet,
    string Currency,
    string Provider,
    string Destination,
    string Status,
    DateTimeOffset CreatedAt);

public sealed record TreasurySettingsDto(
    string VerifiedSecurityEmail,
    string SenderEmail,
    int OtpValidityMinutes,
    string AndroidStoreUrl,
    string IosStoreUrl,
    string ShareWebBaseUrl);

public sealed class TreasuryService
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public async Task<AdminAuthSession> SignInAdminAsync(string email, string password, CancellationToken ct = default)
    {
        var (url, anonKey) = EeccCloud.Resolve();
        using var authReq = new HttpRequestMessage(HttpMethod.Post, $"{url}/auth/v1/token?grant_type=password");
        authReq.Headers.Add("apikey", anonKey);
        authReq.Content = new StringContent(JsonSerializer.Serialize(new { email, password }), Encoding.UTF8, "application/json");

        using var authResp = await _http.SendAsync(authReq, ct);
        var authJson = await authResp.Content.ReadAsStringAsync(ct);
        if (!authResp.IsSuccessStatusCode)
        {
            using var errDoc = JsonDocument.Parse(string.IsNullOrWhiteSpace(authJson) ? "{}" : authJson);
            var msg = errDoc.RootElement.TryGetProperty("error_description", out var ed) ? ed.GetString()
                : errDoc.RootElement.TryGetProperty("msg", out var m) ? m.GetString()
                : "Identifiants administrateur invalides.";
            throw new InvalidOperationException(msg ?? "Identifiants invalides.");
        }

        using var doc = JsonDocument.Parse(authJson);
        var accessToken = doc.RootElement.GetProperty("access_token").GetString() ?? "";
        var userId = doc.RootElement.GetProperty("user").GetProperty("id").GetString() ?? "";

        // Vérifier le rôle & statut OTP via Supabase RPC
        using var secReq = new HttpRequestMessage(HttpMethod.Post, $"{url}/rest/v1/rpc/get_admin_security_status");
        secReq.Headers.Add("apikey", anonKey);
        secReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        secReq.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        using var secResp = await _http.SendAsync(secReq, ct);
        var secJson = await secResp.Content.ReadAsStringAsync(ct);
        if (!secResp.IsSuccessStatusCode)
            throw new InvalidOperationException(ExtractError(secJson, "Ce compte ne dispose pas des droits Administrateur ou Trésorier."));

        using var secDoc = JsonDocument.Parse(secJson);
        var root = secDoc.RootElement;
        return new AdminAuthSession(
            accessToken,
            userId,
            email,
            root.TryGetProperty("role", out var r) ? r.GetString() ?? "admin" : "admin",
            root.TryGetProperty("requires_otp", out var reqOtp) && reqOtp.ValueKind == JsonValueKind.True,
            root.TryGetProperty("masked_email", out var me) && me.ValueKind == JsonValueKind.String ? me.GetString() : null,
            root.TryGetProperty("otp_validity_minutes", out var vm) && vm.TryGetInt32(out var mins) ? mins : 5);
    }

    public async Task<string> SendAdminLoginOtpAsync(string accessToken, CancellationToken ct = default)
    {
        var (url, anonKey) = EeccCloud.Resolve();
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/functions/v1/brevo-send-otp");
        req.Headers.Add("apikey", anonKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Content = new StringContent(JsonSerializer.Serialize(new { purpose = "admin_login" }), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException(ExtractError(body, "Impossible d'envoyer le code OTP."));

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("masked_email", out var me) ? me.GetString() ?? "***" : "***";
    }

    public async Task VerifyAdminLoginOtpAsync(string accessToken, string otpCode, CancellationToken ct = default)
    {
        var (url, anonKey) = EeccCloud.Resolve();
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/functions/v1/verify-account-otp");
        req.Headers.Add("apikey", anonKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Content = new StringContent(JsonSerializer.Serialize(new { purpose = "admin_login", otp_code = otpCode }), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException(ExtractError(body, "Code OTP invalide."));
    }

    public async Task<StudioAnalyticsData> GetAnalyticsAsync(string accessToken, int days = 30, CancellationToken ct = default)
    {
        var (url, anonKey) = EeccCloud.Resolve();
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/rest/v1/rpc/get_studio_analytics");
        req.Headers.Add("apikey", anonKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Content = new StringContent(JsonSerializer.Serialize(new { p_days = days }), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException(ExtractError(body, "Impossible de charger les statistiques."));

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var signups = new List<DailyPoint>();
        if (root.TryGetProperty("signups_daily", out var sd) && sd.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in sd.EnumerateArray())
            {
                signups.Add(new DailyPoint(
                    item.GetProperty("day").GetString() ?? "",
                    item.GetProperty("count").GetInt64()));
            }
        }

        var content = new List<ContentStatRow>();
        if (root.TryGetProperty("content_stats", out var cs) && cs.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in cs.EnumerateArray())
            {
                content.Add(new ContentStatRow(
                    item.GetProperty("content_type").GetString() ?? "",
                    item.GetProperty("content_id").GetString() ?? "",
                    item.GetProperty("content_title").GetString() ?? "",
                    item.GetProperty("views").GetInt64(),
                    item.GetProperty("comments").GetInt64()));
            }
        }

        var donations = new List<CurrencyTotalRow>();
        if (root.TryGetProperty("donations_by_currency", out var dc) && dc.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in dc.EnumerateArray())
            {
                donations.Add(new CurrencyTotalRow(
                    item.GetProperty("currency").GetString() ?? "USD",
                    item.GetProperty("confirmed_total").GetDecimal(),
                    item.GetProperty("pending_total").GetDecimal(),
                    item.GetProperty("confirmed_count").GetInt64()));
            }
        }

        return new StudioAnalyticsData(
            root.TryGetProperty("total_users", out var tu) ? tu.GetInt64() : 0,
            root.TryGetProperty("verified_users", out var vu) ? vu.GetInt64() : 0,
            root.TryGetProperty("live_viewers_24h", out var lv) ? lv.GetInt64() : 0,
            root.TryGetProperty("total_views", out var tv) ? tv.GetInt64() : 0,
            root.TryGetProperty("total_comments", out var tc) ? tc.GetInt64() : 0,
            signups,
            content,
            donations);
    }

    public async Task<List<DonationRow>> GetDonationsAsync(string accessToken, CancellationToken ct = default)
    {
        var (url, anonKey) = EeccCloud.Resolve();
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"{url}/rest/v1/donations?select=reference,donor_name,amount,currency,method,payment_channel,status,created_at&order=created_at.desc&limit=100");
        req.Headers.Add("apikey", anonKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return [];

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var rows = new List<DonationRow>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            rows.Add(new DonationRow(
                el.TryGetProperty("reference", out var rf) ? rf.GetString() ?? "" : "",
                el.TryGetProperty("donor_name", out var dn) && dn.ValueKind == JsonValueKind.String ? dn.GetString() ?? "Fidèle" : "Fidèle",
                el.TryGetProperty("amount", out var am) ? am.GetDecimal() : 0m,
                el.TryGetProperty("currency", out var cu) ? cu.GetString() ?? "USD" : "USD",
                el.TryGetProperty("method", out var mt) ? mt.GetString() ?? "mobile_money" : "mobile_money",
                el.TryGetProperty("payment_channel", out var pc) && pc.ValueKind == JsonValueKind.String ? pc.GetString() ?? "-" : "-",
                el.TryGetProperty("status", out var st) ? st.GetString() ?? "pending" : "pending",
                el.TryGetProperty("created_at", out var ca) && ca.TryGetDateTimeOffset(out var dt) ? dt : DateTimeOffset.UtcNow));
        }
        return rows;
    }

    public async Task<List<AuditLogRow>> GetAuditLogsAsync(string accessToken, CancellationToken ct = default)
    {
        var (url, anonKey) = EeccCloud.Resolve();
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"{url}/rest/v1/audit_logs?select=id,action,entity_type,entity_id,metadata,created_at&order=created_at.desc&limit=120");
        req.Headers.Add("apikey", anonKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return [];

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var rows = new List<AuditLogRow>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            rows.Add(new AuditLogRow(
                el.TryGetProperty("id", out var id) ? id.GetInt64() : 0,
                el.TryGetProperty("action", out var ac) ? ac.GetString() ?? "" : "",
                el.TryGetProperty("entity_type", out var et) ? et.GetString() ?? "" : "",
                el.TryGetProperty("entity_id", out var ei) ? ei.GetString() ?? "" : "",
                el.TryGetProperty("metadata", out var md) ? md.GetRawText() : "{}",
                el.TryGetProperty("created_at", out var ca) && ca.TryGetDateTimeOffset(out var dt) ? dt : DateTimeOffset.UtcNow));
        }
        return rows;
    }

    public async Task<List<WithdrawalRow>> GetWithdrawalsAsync(string accessToken, CancellationToken ct = default)
    {
        var (url, anonKey) = EeccCloud.Resolve();
        using var req = new HttpRequestMessage(HttpMethod.Get,
            $"{url}/rest/v1/withdrawal_requests?select=id,reference,amount_gross,amount_net,currency,destination_provider,destination_account,status,created_at&order=created_at.desc&limit=50");
        req.Headers.Add("apikey", anonKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return [];

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var rows = new List<WithdrawalRow>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            rows.Add(new WithdrawalRow(
                el.TryGetProperty("id", out var id) && Guid.TryParse(id.GetString(), out var g) ? g : Guid.Empty,
                el.TryGetProperty("reference", out var rf) ? rf.GetString() ?? "" : "",
                el.TryGetProperty("amount_gross", out var ag) ? ag.GetDecimal() : 0m,
                el.TryGetProperty("amount_net", out var an) ? an.GetDecimal() : 0m,
                el.TryGetProperty("currency", out var cu) ? cu.GetString() ?? "USD" : "USD",
                el.TryGetProperty("destination_provider", out var dp) ? dp.GetString() ?? "" : "",
                el.TryGetProperty("destination_account", out var da) ? da.GetString() ?? "" : "",
                el.TryGetProperty("status", out var st) ? st.GetString() ?? "draft" : "draft",
                el.TryGetProperty("created_at", out var ca) && ca.TryGetDateTimeOffset(out var dt) ? dt : DateTimeOffset.UtcNow));
        }
        return rows;
    }

    public async Task<(Guid Id, string Reference)> CreateWithdrawalAndSendOtpAsync(
        string accessToken,
        decimal amountGross,
        string currency,
        string destinationProvider,
        string destinationAccount,
        CancellationToken ct = default)
    {
        var (url, anonKey) = EeccCloud.Resolve();
        var fee = Math.Round(amountGross * 0.025m, 2);
        var net = Math.Max(0.01m, amountGross - fee);

        using var createReq = new HttpRequestMessage(HttpMethod.Post, $"{url}/functions/v1/create-withdrawal-request");
        createReq.Headers.Add("apikey", anonKey);
        createReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        createReq.Content = new StringContent(JsonSerializer.Serialize(new
        {
            amount_gross = amountGross,
            fee,
            amount_net = net,
            currency,
            destination_account = destinationAccount,
            destination_provider = destinationProvider,
        }), Encoding.UTF8, "application/json");

        using var createResp = await _http.SendAsync(createReq, ct);
        var createBody = await createResp.Content.ReadAsStringAsync(ct);
        if (!createResp.IsSuccessStatusCode)
            throw new InvalidOperationException(ExtractError(createBody, "Création de retrait refusée."));

        using var createDoc = JsonDocument.Parse(createBody);
        var w = createDoc.RootElement.GetProperty("withdrawal");
        var wId = Guid.Parse(w.GetProperty("id").GetString()!);
        var wRef = w.GetProperty("reference").GetString() ?? "";

        using var otpReq = new HttpRequestMessage(HttpMethod.Post, $"{url}/functions/v1/brevo-send-otp");
        otpReq.Headers.Add("apikey", anonKey);
        otpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        otpReq.Content = new StringContent(JsonSerializer.Serialize(new { purpose = "withdrawal", withdrawal_id = wId }), Encoding.UTF8, "application/json");

        using var otpResp = await _http.SendAsync(otpReq, ct);
        var otpBody = await otpResp.Content.ReadAsStringAsync(ct);
        if (!otpResp.IsSuccessStatusCode)
            throw new InvalidOperationException(ExtractError(otpBody, "Envoi OTP de retrait impossible."));

        return (wId, wRef);
    }

    public async Task<string> VerifyWithdrawalOtpAsync(string accessToken, Guid withdrawalId, string otpCode, CancellationToken ct = default)
    {
        var (url, anonKey) = EeccCloud.Resolve();
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/functions/v1/withdrawal-verify-otp");
        req.Headers.Add("apikey", anonKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        req.Content = new StringContent(JsonSerializer.Serialize(new
        {
            withdrawal_id = withdrawalId,
            otp_code = otpCode,
        }), Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException(ExtractError(body, "Code OTP refusé."));

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("provider_reference", out var pr) ? pr.GetString() ?? "OK" : "OK";
    }

    public async Task<TreasurySettingsDto> GetSettingsAsync(string accessToken, CancellationToken ct = default)
    {
        var (url, anonKey) = EeccCloud.Resolve();

        string secEmail = "", senderEmail = "", androidUrl = "", iosUrl = "", shareBase = "";
        int validity = 5;

        using (var tReq = new HttpRequestMessage(HttpMethod.Get,
            $"{url}/rest/v1/treasury_settings?select=verified_security_email,sender_email,otp_validity_minutes&id=eq.1&limit=1"))
        {
            tReq.Headers.Add("apikey", anonKey);
            tReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var tResp = await _http.SendAsync(tReq, ct);
            if (tResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await tResp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.GetArrayLength() > 0)
                {
                    var row = doc.RootElement[0];
                    if (row.TryGetProperty("verified_security_email", out var ve) && ve.ValueKind == JsonValueKind.String)
                        secEmail = ve.GetString() ?? "";
                    if (row.TryGetProperty("sender_email", out var se) && se.ValueKind == JsonValueKind.String)
                        senderEmail = se.GetString() ?? "";
                    if (row.TryGetProperty("otp_validity_minutes", out var vm) && vm.TryGetInt32(out var v))
                        validity = v;
                }
            }
        }

        using (var cReq = new HttpRequestMessage(HttpMethod.Get,
            $"{url}/rest/v1/app_ecosystem_config?select=android_store_url,ios_store_url,share_web_base_url&id=eq.1&limit=1"))
        {
            cReq.Headers.Add("apikey", anonKey);
            cReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var cResp = await _http.SendAsync(cReq, ct);
            if (cResp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await cResp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.GetArrayLength() > 0)
                {
                    var row = doc.RootElement[0];
                    if (row.TryGetProperty("android_store_url", out var au) && au.ValueKind == JsonValueKind.String)
                        androidUrl = au.GetString() ?? "";
                    if (row.TryGetProperty("ios_store_url", out var iu) && iu.ValueKind == JsonValueKind.String)
                        iosUrl = iu.GetString() ?? "";
                    if (row.TryGetProperty("share_web_base_url", out var su) && su.ValueKind == JsonValueKind.String)
                        shareBase = su.GetString() ?? "";
                }
            }
        }

        return new TreasurySettingsDto(secEmail, senderEmail, validity, androidUrl, iosUrl, shareBase);
    }

    public async Task SaveSettingsAsync(string accessToken, string userId, TreasurySettingsDto dto, CancellationToken ct = default)
    {
        var (url, anonKey) = EeccCloud.Resolve();

        using (var tReq = new HttpRequestMessage(HttpMethod.Patch, $"{url}/rest/v1/treasury_settings?id=eq.1"))
        {
            tReq.Headers.Add("apikey", anonKey);
            tReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            tReq.Content = new StringContent(JsonSerializer.Serialize(new
            {
                verified_security_email = string.IsNullOrWhiteSpace(dto.VerifiedSecurityEmail) ? null : dto.VerifiedSecurityEmail.Trim(),
                email_verification_status = string.IsNullOrWhiteSpace(dto.VerifiedSecurityEmail) ? "pending" : "verified",
                sender_email = string.IsNullOrWhiteSpace(dto.SenderEmail) ? null : dto.SenderEmail.Trim(),
                otp_validity_minutes = Math.Clamp(dto.OtpValidityMinutes, 2, 60),
                updated_by = string.IsNullOrWhiteSpace(userId) ? null : userId,
                updated_at = DateTimeOffset.UtcNow,
            }), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(tReq, ct);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException(ExtractError(await resp.Content.ReadAsStringAsync(ct), "Sauvegarde sécurité impossible."));
        }

        using (var cReq = new HttpRequestMessage(HttpMethod.Patch, $"{url}/rest/v1/app_ecosystem_config?id=eq.1"))
        {
            cReq.Headers.Add("apikey", anonKey);
            cReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            cReq.Content = new StringContent(JsonSerializer.Serialize(new
            {
                android_store_url = dto.AndroidStoreUrl.Trim(),
                ios_store_url = dto.IosStoreUrl.Trim(),
                share_web_base_url = dto.ShareWebBaseUrl.Trim(),
                updated_by = string.IsNullOrWhiteSpace(userId) ? null : userId,
                updated_at = DateTimeOffset.UtcNow,
            }), Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(cReq, ct);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException(ExtractError(await resp.Content.ReadAsStringAsync(ct), "Sauvegarde liens stores impossible."));
        }
    }

    private static string ExtractError(string body, string fallback)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String)
                return err.GetString() ?? fallback;
            if (doc.RootElement.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                return msg.GetString() ?? fallback;
        }
        catch { }
        return string.IsNullOrWhiteSpace(body) ? fallback : body;
    }
}

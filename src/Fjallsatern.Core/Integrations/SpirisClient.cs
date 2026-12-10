using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Fjallsatern.Core.Integrations;

/// <summary>
/// Calls the Spiris (Visma eAccounting) API with the stored connection. For now only a connection
/// test; customer export builds on <see cref="SendAsync"/>.
/// </summary>
public class SpirisClient(OAuth2Service oauth, HttpClient http)
{
    /// <summary>Reads the company settings, to check the connection. Returns the company name.</summary>
    public async Task<string?> TestConnectionAsync(CancellationToken ct = default)
    {
        try
        {
            using var res = await SendAsync(HttpMethod.Get, "companysettings", ct);
            var json = await res.Content.ReadAsStringAsync(ct);
            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); }
            catch (JsonException ex) { throw new IntegrationException("Oväntat svar från Spiris.", ex); }
            using var _ = doc;
            var name = doc.RootElement.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            await oauth.RecordTestAsync(Providers.Spiris, name ?? "", null, ct);
            return name;
        }
        catch (IntegrationException ex)
        {
            await oauth.RecordTestAsync(Providers.Spiris, null, ex.Message, ct);
            throw;
        }
    }

    /// <summary>Sends an authorised request to a path under the API base URL, e.g. "customers".</summary>
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, CancellationToken ct = default, HttpContent? content = null)
    {
        var conn = await oauth.GetOrDefaultAsync(Providers.Spiris, ct);
        if (!conn.Enabled) throw new IntegrationException("Spiris-integrationen är avstängd.");
        var baseUrl = conn.ApiBaseUrl ?? throw new IntegrationException("API-adress saknas i inställningarna.");
        var token = await oauth.GetAccessTokenAsync(Providers.Spiris, ct);

        var req = new HttpRequestMessage(method, new Uri(new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/"), path)) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage res;
        try { res = await http.SendAsync(req, ct); }
        catch (HttpRequestException ex) { throw new IntegrationException("Kunde inte nå Spiris.", ex); }
        if (res.IsSuccessStatusCode) return res;

        var body = await res.Content.ReadAsStringAsync(ct);
        res.Dispose();
        throw new IntegrationException(res.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Spiris godkände inte åtkomsten. Anslut igen.",
            HttpStatusCode.Forbidden => "Spiris-användaren saknar behörighet för detta (kontrollera scopes och licens).",
            _ => $"Spiris svarade {(int)res.StatusCode}: {Trim(body)}",
        });
    }

    private static string Trim(string s) => s.Length > 300 ? s[..300] + "…" : s;
}

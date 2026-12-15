using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fjallsatern.Core.Integrations;

/// <summary>
/// Calls the Spiris (Visma eAccounting) API with the stored connection: a connection test and reading
/// customers (to link members); customer export builds on <see cref="SendAsync"/>.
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

    /// <summary>All customers in Spiris, read page by page.</summary>
    public async Task<List<SpirisCustomer>> GetCustomersAsync(CancellationToken ct = default)
    {
        const int pageSize = 500;
        var result = new List<SpirisCustomer>();
        for (var page = 1; page <= 200; page++)
        {
            using var res = await SendAsync(HttpMethod.Get, $"customers?$page={page}&$pagesize={pageSize}", ct);
            var json = await res.Content.ReadAsStringAsync(ct);
            int totalPages;
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (!root.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Array)
                    throw new IntegrationException("Oväntat svar från Spiris (kundlistan saknar Data).");
                foreach (var c in data.EnumerateArray())
                {
                    var id = Str(c, "Id");
                    if (string.IsNullOrEmpty(id)) continue;
                    result.Add(new SpirisCustomer(id, Str(c, "CustomerNumber"), Str(c, "CorporateIdentityNumber"),
                                                  Str(c, "Name") ?? "", !c.TryGetProperty("IsActive", out var a) || a.ValueKind != JsonValueKind.False,
                                                  Str(c, "EmailAddress")));
                }
                totalPages = root.TryGetProperty("Meta", out var meta) && meta.TryGetProperty("TotalNumberOfPages", out var tp)
                             && tp.TryGetInt32(out var n) ? n : (data.GetArrayLength() < pageSize ? page : page + 1);
            }
            catch (JsonException ex) { throw new IntegrationException("Oväntat svar från Spiris.", ex); }
            if (page >= totalPages) break;
        }
        return result;
    }

    /// <summary>One customer as Spiris stores it, to change some fields and send it back with <see cref="UpdateCustomerAsync"/>.</summary>
    public async Task<JsonObject> GetCustomerAsync(string customerId, CancellationToken ct = default)
    {
        using var res = await SendAsync(HttpMethod.Get, $"customers/{Uri.EscapeDataString(customerId)}", ct);
        var json = await res.Content.ReadAsStringAsync(ct);
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? throw new IntegrationException("Oväntat svar från Spiris (kunden).");
        }
        catch (JsonException ex) { throw new IntegrationException("Oväntat svar från Spiris.", ex); }
    }

    /// <summary>Replaces the customer in Spiris (PUT customers/{id}) with the given, complete customer.</summary>
    public async Task UpdateCustomerAsync(string customerId, JsonObject customer, CancellationToken ct = default)
    {
        using var content = new StringContent(customer.ToJsonString(), Encoding.UTF8, "application/json");
        using var _ = await SendAsync(HttpMethod.Put, $"customers/{Uri.EscapeDataString(customerId)}", ct, content);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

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

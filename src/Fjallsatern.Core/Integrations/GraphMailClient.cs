using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Fjallsatern.Core.Integrations;

/// <summary>
/// Microsoft 365 mail through Microsoft Graph, section "GraphMail". Uses an Entra app registration with the
/// application permission Mail.Send (client credentials), so no SMTP AUTH / basic auth is needed.
/// Keep ClientSecret on the server, never in git.
/// </summary>
public class GraphMailOptions
{
    /// <summary>Directory (tenant) id or domain, e.g. wijosolutions.se</summary>
    public string TenantId { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(TenantId) && !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

/// <summary>Sends one HTML mail as <c>from</c> (a mailbox in the tenant) with Graph <c>/users/{from}/sendMail</c>.</summary>
public class GraphMailClient(GraphMailOptions options, HttpClient http, TimeProvider clock)
{
    private string? _token;
    private DateTimeOffset _tokenExpires;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public bool IsConfigured => options.IsConfigured;

    public async Task SendAsync(string from, string fromName, string to, string subject, string html, CancellationToken ct = default)
    {
        var token = await GetTokenAsync(ct);
        var body = new
        {
            message = new
            {
                subject,
                body = new { contentType = "HTML", content = html },
                from = new { emailAddress = new { address = from, name = fromName } },
                toRecipients = new[] { new { emailAddress = new { address = to } } },
            },
            saveToSentItems = false,
        };
        using var req = new HttpRequestMessage(HttpMethod.Post,
            $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(from)}/sendMail")
        {
            Content = JsonContent.Create(body),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Microsoft Graph sendMail failed ({(int)res.StatusCode}): {Trim(text)}");
        }
    }

    private async Task<string> GetTokenAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_token is not null && clock.GetUtcNow() < _tokenExpires) return _token;
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"https://login.microsoftonline.com/{Uri.EscapeDataString(options.TenantId)}/oauth2/v2.0/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = options.ClientId,
                    ["client_secret"] = options.ClientSecret,
                    ["scope"] = "https://graph.microsoft.com/.default",
                    ["grant_type"] = "client_credentials",
                }),
            };
            using var res = await http.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                throw new InvalidOperationException($"Microsoft Entra token request failed ({(int)res.StatusCode}): {Trim(text)}");
            using var doc = JsonDocument.Parse(text);
            _token = doc.RootElement.GetProperty("access_token").GetString()
                     ?? throw new InvalidOperationException("Microsoft Entra returned no access_token.");
            var seconds = doc.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? s : 3600;
            _tokenExpires = clock.GetUtcNow().AddSeconds(Math.Max(60, seconds - 120));
            return _token;
        }
        finally
        {
            _lock.Release();
        }
    }

    private static string Trim(string s) => s.Length > 500 ? s[..500] : s;
}

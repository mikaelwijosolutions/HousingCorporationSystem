using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Integrations;

/// <summary>A problem with an external system, with a message that can be shown to staff.</summary>
public class IntegrationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// OAuth2 authorization-code flow for external systems: builds the authorize URL, swaps the code
/// for tokens, refreshes the access token when it is about to expire, and disconnects. Client secret
/// and tokens are encrypted at rest with <see cref="IFieldProtector"/>.
/// </summary>
public class OAuth2Service(ScopedDbContextFactory dbFactory, IFieldProtector protector, HttpClient http, TimeProvider? time = null)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RefreshLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Refresh this long before the access token expires.</summary>
    public static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(2);

    private DateTime UtcNow => _time.GetUtcNow().UtcDateTime;

    /// <summary>The stored row for a provider, or a new one with the provider's defaults (not saved).</summary>
    public async Task<IntegrationConnection> GetOrDefaultAsync(string provider, CancellationToken ct = default)
    {
        var info = Providers.Find(provider) ?? throw new IntegrationException($"Okänt system: {provider}");
        await using var db = await dbFactory.CreateAsync(DataScope.None, ct);
        return await db.IntegrationConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Provider == info.Key, ct)
               ?? Providers.NewConnection(info);
    }

    /// <summary>
    /// Saves the client registration. A null or empty <paramref name="newClientSecret"/> keeps the stored secret.
    /// Changing the client id or URLs drops existing tokens, since they belong to the old registration.
    /// </summary>
    public async Task SaveSettingsAsync(IntegrationConnection settings, string? newClientSecret, string user, CancellationToken ct = default)
    {
        var info = Providers.Find(settings.Provider) ?? throw new IntegrationException($"Okänt system: {settings.Provider}");
        await using var db = await dbFactory.CreateAsync(DataScope.None, ct);
        var row = await db.IntegrationConnections.SingleOrDefaultAsync(c => c.Provider == info.Key, ct);
        if (row is null)
        {
            row = Providers.NewConnection(info);
            db.IntegrationConnections.Add(row);
        }

        var registrationChanged = row.ClientId != Clean(settings.ClientId) || row.TokenUrl != Clean(settings.TokenUrl)
                                  || row.AuthorizeUrl != Clean(settings.AuthorizeUrl);
        row.Enabled = settings.Enabled;
        row.ClientId = Clean(settings.ClientId);
        row.AuthorizeUrl = Clean(settings.AuthorizeUrl);
        row.TokenUrl = Clean(settings.TokenUrl);
        row.RevocationUrl = Clean(settings.RevocationUrl);
        row.Scopes = Clean(settings.Scopes);
        row.AuthorizeExtraParameters = Clean(settings.AuthorizeExtraParameters)?.TrimStart('&', '?');
        row.ApiBaseUrl = Clean(settings.ApiBaseUrl);
        row.PushMemberEdits = settings.PushMemberEdits;
        row.PushApprovedChangeRequests = settings.PushApprovedChangeRequests;
        if (!string.IsNullOrWhiteSpace(newClientSecret))
        {
            row.ClientSecretEncrypted = protector.Encrypt(newClientSecret.Trim());
            registrationChanged = true;
        }
        if (registrationChanged && row.IsConnected) ClearTokens(row);
        row.UpdatedAt = UtcNow;
        row.UpdatedBy = user;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The URL to send the user to, to approve access in the external system.</summary>
    public string BuildAuthorizeUrl(IntegrationConnection c, string redirectUri, string state)
    {
        if (string.IsNullOrWhiteSpace(c.ClientId) || string.IsNullOrWhiteSpace(c.AuthorizeUrl))
            throw new IntegrationException("Ange klient-id och auktoriserings-URL innan du ansluter.");
        var q = new StringBuilder(c.AuthorizeUrl).Append(c.AuthorizeUrl.Contains('?') ? '&' : '?')
            .Append("client_id=").Append(Uri.EscapeDataString(c.ClientId))
            .Append("&redirect_uri=").Append(Uri.EscapeDataString(redirectUri))
            .Append("&response_type=code")
            .Append("&scope=").Append(Uri.EscapeDataString(c.Scopes ?? ""))
            .Append("&state=").Append(Uri.EscapeDataString(state));
        if (!string.IsNullOrWhiteSpace(c.AuthorizeExtraParameters)) q.Append('&').Append(c.AuthorizeExtraParameters);
        return q.ToString();
    }

    /// <summary>Swaps the authorization code from the callback for tokens and stores them.</summary>
    public async Task ExchangeCodeAsync(string provider, string code, string redirectUri, string user, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateAsync(DataScope.None, ct);
        var row = await LoadAsync(db, provider, ct);
        try
        {
            var token = await PostTokenAsync(row, new()
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
            }, ct);
            Store(row, token);
            row.ConnectedAt = UtcNow;
            row.ConnectedBy = user;
            row.AccountName = null;
            row.LastError = null;
        }
        catch (IntegrationException ex)
        {
            row.LastError = ex.Message;
            await db.SaveChangesAsync(ct);
            throw;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A valid access token, refreshed first if it is about to expire.</summary>
    public async Task<string> GetAccessTokenAsync(string provider, CancellationToken ct = default)
    {
        var gate = RefreshLocks.GetOrAdd(provider, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await dbFactory.CreateAsync(DataScope.None, ct);
            var row = await LoadAsync(db, provider, ct);
            if (!row.IsConnected) throw new IntegrationException("Systemet är inte anslutet. Anslut under Integrationer.");

            if (row.AccessTokenEncrypted is not null && row.AccessTokenExpiresAt is DateTime exp && exp - RefreshMargin > UtcNow)
                return protector.Decrypt(row.AccessTokenEncrypted)!;

            var refresh = protector.Decrypt(row.RefreshTokenEncrypted)
                          ?? throw new IntegrationException("Åtkomsten har gått ut och kan inte förnyas. Anslut igen under Integrationer.");
            try
            {
                var token = await PostTokenAsync(row, new()
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = refresh,
                }, ct);
                Store(row, token);
                row.LastError = null;
                await db.SaveChangesAsync(ct);
                return token.AccessToken!;
            }
            catch (IntegrationException ex) when (ex is TokenRejectedException)
            {
                // The refresh token is dead (revoked, expired or password changed): a new connect is needed.
                ClearTokens(row);
                row.LastError = "Anslutningen har gått ut. Anslut igen.";
                await db.SaveChangesAsync(ct);
                throw new IntegrationException(row.LastError, ex);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Records the connected company name, or an error, after a connection test.</summary>
    public async Task RecordTestAsync(string provider, string? accountName, string? error, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateAsync(DataScope.None, ct);
        var row = await LoadAsync(db, provider, ct);
        if (accountName is not null) row.AccountName = accountName;
        row.LastError = error;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Revokes the refresh token (best effort) and forgets all tokens.</summary>
    public async Task DisconnectAsync(string provider, string user, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateAsync(DataScope.None, ct);
        var row = await LoadAsync(db, provider, ct);
        var refresh = protector.Decrypt(row.RefreshTokenEncrypted);
        if (refresh is not null && !string.IsNullOrWhiteSpace(row.RevocationUrl))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, row.RevocationUrl)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["token"] = refresh,
                        ["token_type_hint"] = "refresh_token",
                    }),
                };
                req.Headers.Authorization = BasicAuth(row);
                using var _ = await http.SendAsync(req, ct);
            }
            catch (HttpRequestException) { /* The tokens are dropped here either way. */ }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
        }
        ClearTokens(row);
        row.LastError = null;
        row.UpdatedAt = UtcNow;
        row.UpdatedBy = user;
        await db.SaveChangesAsync(ct);
    }

    private static async Task<IntegrationConnection> LoadAsync(AppDbContext db, string provider, CancellationToken ct) =>
        await db.IntegrationConnections.SingleOrDefaultAsync(c => c.Provider == provider, ct)
        ?? throw new IntegrationException("Inställningarna för systemet är inte sparade än.");

    private static void ClearTokens(IntegrationConnection row)
    {
        row.AccessTokenEncrypted = null;
        row.RefreshTokenEncrypted = null;
        row.AccessTokenExpiresAt = null;
        row.ConnectedAt = null;
        row.ConnectedBy = null;
        row.AccountName = null;
    }

    private void Store(IntegrationConnection row, TokenResponse token)
    {
        if (string.IsNullOrEmpty(token.AccessToken)) throw new IntegrationException("Systemet skickade ingen åtkomsttoken.");
        row.AccessTokenEncrypted = protector.Encrypt(token.AccessToken);
        row.AccessTokenExpiresAt = UtcNow.AddSeconds(token.ExpiresIn > 0 ? token.ExpiresIn : 3600);
        // Providers that rotate refresh tokens send a new one; keep the old one if none was sent.
        if (!string.IsNullOrEmpty(token.RefreshToken)) row.RefreshTokenEncrypted = protector.Encrypt(token.RefreshToken);
    }

    private AuthenticationHeaderValue BasicAuth(IntegrationConnection row)
    {
        var secret = protector.Decrypt(row.ClientSecretEncrypted)
                     ?? throw new IntegrationException("Klienthemligheten saknas. Spara den under Integrationer.");
        // RFC 6749 2.3.1: form-encode id and secret before base64.
        var raw = $"{Uri.EscapeDataString(row.ClientId ?? "")}:{Uri.EscapeDataString(secret)}";
        return new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)));
    }

    private async Task<TokenResponse> PostTokenAsync(IntegrationConnection row, Dictionary<string, string> form, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(row.TokenUrl)) throw new IntegrationException("Token-URL saknas i inställningarna.");
        using var req = new HttpRequestMessage(HttpMethod.Post, row.TokenUrl) { Content = new FormUrlEncodedContent(form) };
        req.Headers.Authorization = BasicAuth(row);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        HttpResponseMessage res;
        try { res = await http.SendAsync(req, ct); }
        catch (HttpRequestException ex) { throw new IntegrationException("Kunde inte nå systemets inloggningstjänst.", ex); }
        using (res)
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                var error = TryParse<TokenError>(body);
                var text = error?.ErrorDescription ?? error?.Error ?? $"HTTP {(int)res.StatusCode}";
                if (error?.Error is "invalid_grant") throw new TokenRejectedException($"Systemet nekade begäran: {text}");
                throw new IntegrationException($"Systemet nekade begäran: {text}");
            }
            return TryParse<TokenResponse>(body) ?? throw new IntegrationException("Oväntat svar från systemets inloggningstjänst.");
        }
    }

    private static T? TryParse<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json); }
        catch (JsonException) { return null; }
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private sealed class TokenRejectedException(string message) : IntegrationException(message);

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")] public string? AccessToken { get; set; }
        [JsonPropertyName("refresh_token")] public string? RefreshToken { get; set; }
        [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
    }

    private sealed class TokenError
    {
        [JsonPropertyName("error")] public string? Error { get; set; }
        [JsonPropertyName("error_description")] public string? ErrorDescription { get; set; }
    }
}

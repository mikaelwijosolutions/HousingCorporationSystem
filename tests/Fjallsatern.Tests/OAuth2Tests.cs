using System.Net;
using System.Security.Cryptography;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Integrations;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Tests;

public class OAuth2Tests
{
    private static readonly AesGcmFieldProtector Protector = new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];
        public Queue<HttpResponseMessage> Responses { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return Responses.Dequeue();
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    private static async Task<(TestDb Db, OAuth2Service Service, FakeHandler Http, Clock Clock)> SetupAsync()
    {
        var t = new TestDb();
        var http = new FakeHandler();
        var clock = new Clock(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        var svc = new OAuth2Service(t.Factory, Protector, new HttpClient(http), clock);
        var settings = await svc.GetOrDefaultAsync(Providers.Spiris);
        settings.ClientId = "my-client";
        settings.Enabled = true;
        await svc.SaveSettingsAsync(settings, "s3cret", "admin@x.se");
        return (t, svc, http, clock);
    }

    [Fact]
    public async Task Client_secret_is_stored_encrypted()
    {
        var (t, _, _, _) = await SetupAsync();
        using var _t = t;
        await using var db = await t.Factory.CreateAsync(DataScope.None);
        var row = await db.IntegrationConnections.SingleAsync();
        Assert.NotNull(row.ClientSecretEncrypted);
        Assert.DoesNotContain("s3cret", row.ClientSecretEncrypted);
        Assert.Equal("s3cret", Protector.Decrypt(row.ClientSecretEncrypted));
    }

    [Fact]
    public async Task Authorize_url_has_client_scopes_state_and_extras()
    {
        var (t, svc, _, _) = await SetupAsync();
        using var _t = t;
        var url = svc.BuildAuthorizeUrl(await svc.GetOrDefaultAsync(Providers.Spiris), "https://hcs.example/integrations/spiris/callback", "abc");
        Assert.StartsWith("https://identity.vismaonline.com/connect/authorize?client_id=my-client", url);
        Assert.Contains("redirect_uri=https%3A%2F%2Fhcs.example%2Fintegrations%2Fspiris%2Fcallback", url);
        Assert.Contains("scope=ea%3Aapi%20offline_access%20ea%3Asales", url);
        Assert.Contains("&state=abc", url);
        Assert.Contains("acr_values=service:", url);
    }

    [Fact]
    public async Task Code_exchange_stores_encrypted_tokens_and_uses_basic_auth()
    {
        var (t, svc, http, _) = await SetupAsync();
        using var _t = t;
        http.Responses.Enqueue(Json("""{"access_token":"AT1","refresh_token":"RT1","expires_in":3600,"token_type":"Bearer"}"""));

        await svc.ExchangeCodeAsync(Providers.Spiris, "the-code", "https://cb", "admin@x.se");

        var (req, body) = http.Calls.Single();
        Assert.Equal("https://identity.vismaonline.com/connect/token", req.RequestUri!.ToString());
        Assert.Equal("Basic", req.Headers.Authorization!.Scheme);
        Assert.Equal("my-client:s3cret", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(req.Headers.Authorization.Parameter!)));
        Assert.Contains("grant_type=authorization_code", body);
        Assert.Contains("code=the-code", body);

        await using var db = await t.Factory.CreateAsync(DataScope.None);
        var row = await db.IntegrationConnections.SingleAsync();
        Assert.Equal("RT1", Protector.Decrypt(row.RefreshTokenEncrypted));
        Assert.Equal("admin@x.se", row.ConnectedBy);
        Assert.Equal("AT1", await svc.GetAccessTokenAsync(Providers.Spiris));
        Assert.Single(http.Calls); // still valid, no refresh
    }

    [Fact]
    public async Task Expired_access_token_is_refreshed_and_rotated()
    {
        var (t, svc, http, clock) = await SetupAsync();
        using var _t = t;
        http.Responses.Enqueue(Json("""{"access_token":"AT1","refresh_token":"RT1","expires_in":3600}"""));
        await svc.ExchangeCodeAsync(Providers.Spiris, "c", "https://cb", "a");

        clock.Now = clock.Now.AddMinutes(59);
        http.Responses.Enqueue(Json("""{"access_token":"AT2","refresh_token":"RT2","expires_in":3600}"""));
        Assert.Equal("AT2", await svc.GetAccessTokenAsync(Providers.Spiris));
        Assert.Contains("refresh_token=RT1", http.Calls[1].Body);

        await using var db = await t.Factory.CreateAsync(DataScope.None);
        Assert.Equal("RT2", Protector.Decrypt((await db.IntegrationConnections.SingleAsync()).RefreshTokenEncrypted));
    }

    [Fact]
    public async Task Rejected_refresh_token_clears_connection()
    {
        var (t, svc, http, clock) = await SetupAsync();
        using var _t = t;
        http.Responses.Enqueue(Json("""{"access_token":"AT1","refresh_token":"RT1","expires_in":3600}"""));
        await svc.ExchangeCodeAsync(Providers.Spiris, "c", "https://cb", "a");

        clock.Now = clock.Now.AddHours(2);
        http.Responses.Enqueue(Json("""{"error":"invalid_grant"}""", HttpStatusCode.BadRequest));
        await Assert.ThrowsAsync<IntegrationException>(() => svc.GetAccessTokenAsync(Providers.Spiris));

        var row = await svc.GetOrDefaultAsync(Providers.Spiris);
        Assert.False(row.IsConnected);
        Assert.NotNull(row.LastError);
    }

    [Fact]
    public async Task Changing_client_secret_drops_tokens()
    {
        var (t, svc, http, _) = await SetupAsync();
        using var _t = t;
        http.Responses.Enqueue(Json("""{"access_token":"AT1","refresh_token":"RT1","expires_in":3600}"""));
        await svc.ExchangeCodeAsync(Providers.Spiris, "c", "https://cb", "a");

        var settings = await svc.GetOrDefaultAsync(Providers.Spiris);
        await svc.SaveSettingsAsync(settings, null, "a");
        Assert.True((await svc.GetOrDefaultAsync(Providers.Spiris)).IsConnected); // nothing changed

        await svc.SaveSettingsAsync(settings, "new-secret", "a");
        Assert.False((await svc.GetOrDefaultAsync(Providers.Spiris)).IsConnected);
    }
}

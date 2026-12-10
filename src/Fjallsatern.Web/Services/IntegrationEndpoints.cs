using System.Security.Cryptography;
using Fjallsatern.Core.Integrations;
using Microsoft.AspNetCore.DataProtection;

namespace Fjallsatern.Web.Services;

/// <summary>
/// The browser side of the OAuth2 connect flow: /integrations/{provider}/connect sends the user to the
/// external system, and /integrations/{provider}/callback receives the code. The state value is kept in a
/// short-lived, encrypted cookie bound to the user, which stops cross-site request forgery of the callback.
/// </summary>
public static class IntegrationEndpoints
{
    private const string Purpose = "Fjallsatern.OAuth2State";
    private static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);
    private const string SettingsPage = "/admin/integrationer";

    public static string CallbackPath(string provider) => $"/integrations/{provider}/callback";

    public static void MapIntegrationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/integrations/{provider}").RequireAuthorization(Policies.Integrate);

        group.MapGet("/connect", async (string provider, HttpContext ctx, OAuth2Service oauth, IDataProtectionProvider dp) =>
        {
            var info = Providers.Find(provider);
            if (info is null) return Results.NotFound();
            try
            {
                var conn = await oauth.GetOrDefaultAsync(info.Key, ctx.RequestAborted);
                if (!conn.HasClientSecret) throw new IntegrationException("Spara klient-id och klienthemlighet först.");
                var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                var protector = dp.CreateProtector(Purpose).ToTimeLimitedDataProtector();
                ctx.Response.Cookies.Append(CookieName(info.Key),
                    protector.Protect($"{info.Key}|{state}|{UserId(ctx)}", StateLifetime),
                    new CookieOptions
                    {
                        HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, IsEssential = true,
                        Path = "/integrations", MaxAge = StateLifetime,
                    });
                return Results.Redirect(oauth.BuildAuthorizeUrl(conn, RedirectUri(ctx, info.Key), state));
            }
            catch (IntegrationException ex)
            {
                return Results.LocalRedirect(Back(info.Key, error: ex.Message));
            }
        });

        group.MapGet("/callback", async (string provider, HttpContext ctx, OAuth2Service oauth, IDataProtectionProvider dp,
                                        ILoggerFactory loggers) =>
        {
            var info = Providers.Find(provider);
            if (info is null) return Results.NotFound();
            var q = ctx.Request.Query;
            var cookie = ctx.Request.Cookies[CookieName(info.Key)];
            ctx.Response.Cookies.Delete(CookieName(info.Key), new CookieOptions { Path = "/integrations" });

            if (q["error"].ToString() is { Length: > 0 } error)
                return Results.LocalRedirect(Back(info.Key, error: $"Anslutningen avbröts: {q["error_description"].FirstOrDefault() ?? error}"));

            string? expected = null;
            try
            {
                if (cookie is not null)
                    expected = dp.CreateProtector(Purpose).ToTimeLimitedDataProtector().Unprotect(cookie);
            }
            catch (CryptographicException) { }
            var stateOk = expected is not null
                          && CryptographicOperations.FixedTimeEquals(
                              System.Text.Encoding.UTF8.GetBytes(expected),
                              System.Text.Encoding.UTF8.GetBytes($"{info.Key}|{q["state"]}|{UserId(ctx)}"));
            if (!stateOk) return Results.LocalRedirect(Back(info.Key, error: "Anslutningen gick ut eller kunde inte verifieras. Försök igen."));

            var code = q["code"].ToString();
            if (string.IsNullOrEmpty(code)) return Results.LocalRedirect(Back(info.Key, error: "Ingen kod kom tillbaka från systemet."));

            var user = ctx.User.Identity?.Name ?? "?";
            try
            {
                await oauth.ExchangeCodeAsync(info.Key, code, RedirectUri(ctx, info.Key), user, ctx.RequestAborted);
            }
            catch (IntegrationException ex)
            {
                return Results.LocalRedirect(Back(info.Key, error: ex.Message));
            }
            loggers.CreateLogger("Integrations").LogInformation("Audit: {User} connected {Provider}", user, info.Key);
            return Results.LocalRedirect(Back(info.Key, connected: true));
        });
    }

    /// <summary>The redirect URI to register with the external system for this site.</summary>
    public static string RedirectUri(HttpContext ctx, string provider) =>
        $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.PathBase}{CallbackPath(provider)}";

    private static string CookieName(string provider) => $".fjs.oauth.{provider}";

    private static string UserId(HttpContext ctx) =>
        ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "";

    private static string Back(string provider, string? error = null, bool connected = false)
    {
        var url = $"{SettingsPage}?system={Uri.EscapeDataString(provider)}";
        if (connected) url += "&ansluten=1";
        if (error is not null) url += "&fel=" + Uri.EscapeDataString(error);
        return url;
    }
}

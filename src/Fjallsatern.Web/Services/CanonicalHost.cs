namespace Fjallsatern.Web.Services;

/// <summary>
/// "App:PublicHost", e.g. app.fjallsatern.se. When set, requests for any other host name of the site
/// (such as hcs.wijosolutions.se) are sent there with a redirect, so links in e-mails, cookies and
/// BankID/Spiris callbacks always use one address. Let's Encrypt challenges (/.well-known) are never
/// redirected, so certificates for the old names keep renewing.
/// </summary>
public static class CanonicalHost
{
    public static IApplicationBuilder UseCanonicalHost(this IApplicationBuilder app, string? publicHost)
    {
        if (string.IsNullOrWhiteSpace(publicHost)) return app;
        var host = publicHost.Trim().TrimEnd('/');
        if (host.Contains("://")) host = new Uri(host).Authority;

        return app.Use(async (ctx, next) =>
        {
            var req = ctx.Request;
            if (string.Equals(req.Host.Value, host, StringComparison.OrdinalIgnoreCase)
                || req.Path.StartsWithSegments("/.well-known")
                || IsLocal(req.Host.Host))
            {
                await next();
                return;
            }
            var target = $"https://{host}{req.PathBase}{req.Path}{req.QueryString}";
            // Temporary (302/307) so the choice of address can be changed later without browsers caching it.
            ctx.Response.Redirect(target, permanent: false, preserveMethod: !HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method));
        });
    }

    private static bool IsLocal(string host) =>
        host is "localhost" or "127.0.0.1" or "[::1]";
}

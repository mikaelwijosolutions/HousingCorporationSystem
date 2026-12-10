using Fjallsatern.Core.Services;
using Microsoft.Net.Http.Headers;

namespace Fjallsatern.Web.Services;

/// <summary>Serves the logo and tab icon uploaded in Systeminställningar. Public: the login page shows the logo.</summary>
public static class BrandingEndpoints
{
    public static void MapBrandingEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/branding/{key}", async (string key, HttpContext ctx, SystemSettings settings) =>
        {
            var file = await settings.GetFileAsync(key, ctx.RequestAborted);
            if (file is null)
                return Results.Redirect(key == SystemSettings.FaviconKey ? "/favicon.png" : "/img/lodjuret.webp");
            // The URL carries the upload's version (?v=...), so a new upload is a new URL and this can be cached long.
            ctx.Response.Headers[HeaderNames.CacheControl] = ctx.Request.Query.ContainsKey("v")
                ? "public, max-age=31536000, immutable" : "public, max-age=300";
            ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'";
            return Results.File(file.Data, file.ContentType, lastModified: new DateTimeOffset(DateTime.SpecifyKind(file.UpdatedAtUtc, DateTimeKind.Utc)));
        }).AllowAnonymous();
    }
}

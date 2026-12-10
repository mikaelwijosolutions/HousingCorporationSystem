using Fjallsatern.Core.Data;
using Fjallsatern.Core.Services;

namespace Fjallsatern.Web.Services;

/// <summary>File downloads for the Exportera permission.</summary>
public static class ExportEndpoints
{
    public const string MembersPath = "/export/medlemmar.xlsx";

    /// <summary>The download link for the member register with the list's current filter.</summary>
    public static string MembersUrl(MemberFilter f)
    {
        var q = new List<string>();
        if (!string.IsNullOrWhiteSpace(f.Search)) q.Add("search=" + Uri.EscapeDataString(f.Search.Trim()));
        if (f.ShowFormer) q.Add("former=true");
        if (f.OnlyReview) q.Add("review=true");
        if (f.OnlyBoard) q.Add("board=true");
        return MembersPath.TrimStart('/') + (q.Count > 0 ? "?" + string.Join("&", q) : "");
    }

    public static void MapExportEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(MembersPath, async (string? search, bool? former, bool? review, bool? board, HttpContext ctx,
                                       ScopedDbContextFactory factory, Fjallsatern.Core.Security.IFieldProtector protector, ILogger<ExportLog> logger) =>
            {
                await using var db = await factory.CreateAsync(MemberData.ScopeFor(ctx.User), ctx.RequestAborted);
                var filter = new MemberFilter(search, former == true, review == true, board == true);
                var rows = await MemberRegister.LoadAsync(db, filter, protector, ctx.RequestAborted);
                logger.LogInformation("Audit: {User} exported the member register ({Count} rows, filter {Filter})",
                                      ctx.User.Identity?.Name, rows.Count, filter);
                ctx.Response.Headers.CacheControl = "no-store";
                return Results.File(MemberRegister.ToExcel(rows),
                                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                                    MemberRegister.FileName(DateTime.Now));
            })
            // Excel export needs Rapporter (Mikael, 2026-12-10).
            .RequireAuthorization(Policies.Reports);
    }

    /// <summary>Logger category for export audit lines.</summary>
    public sealed class ExportLog;
}

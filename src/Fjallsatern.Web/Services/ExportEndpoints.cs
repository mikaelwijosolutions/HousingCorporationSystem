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

    public const string ShareWeeksPath = "/export/andelsveckor.xlsx";

    /// <summary>The download link for the share-week search with the page's current filter.</summary>
    public static string ShareWeeksUrl(ShareWeekFilter f)
    {
        var q = new List<string>();
        if (f.MinAge is int min) q.Add($"minAge={min}");
        if (f.MaxAge is int max) q.Add($"maxAge={max}");
        if (f.Gender != Gender.Unknown) q.Add($"gender={(int)f.Gender}");
        if (f.IncludeCoOwners) q.Add("coOwners=true");
        if (f.House is int h) q.Add($"house={h}");
        if (f.Week is int w) q.Add($"week={w}");
        if (f.Usage != UsageFilter.All) q.Add($"usage={(int)f.Usage}");
        q.Add($"years={f.Years}");
        if (!f.NotAnsweredCountsAsUnused) q.Add("strict=true");
        return ShareWeeksPath.TrimStart('/') + "?" + string.Join("&", q);
    }

    public static void MapExportEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(ShareWeeksPath, async (int? minAge, int? maxAge, int? gender, bool? coOwners, int? house, int? week,
                                          int? usage, int? years, bool? strict, HttpContext ctx, ScopedDbContextFactory factory,
                                          Fjallsatern.Core.Security.IFieldProtector protector, ILogger<ExportLog> logger) =>
            {
                await using var db = await factory.CreateAsync(MemberData.ScopeFor(ctx.User), ctx.RequestAborted);
                var filter = new ShareWeekFilter(minAge, maxAge,
                    Enum.IsDefined(typeof(Gender), gender ?? 0) ? (Gender)(gender ?? 0) : Gender.Unknown,
                    coOwners == true, house, week,
                    Enum.IsDefined(typeof(UsageFilter), usage ?? 0) ? (UsageFilter)(usage ?? 0) : UsageFilter.All,
                    years ?? 3, strict != true);
                var rows = await ShareWeekFinder.SearchAsync(db, filter, protector, ArrivalText.Today(), ctx.RequestAborted);
                logger.LogInformation("Audit: {User} exported share-weeks ({Count} rows, filter {Filter})",
                                      ctx.User.Identity?.Name, rows.Count, filter);
                ctx.Response.Headers.CacheControl = "no-store";
                return Results.File(ShareWeekFinder.ToExcel(rows),
                                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                                    ShareWeekFinder.FileName(DateTime.Now));
            })
            // The search is an admin page; the Excel file needs Rapporter as well.
            .RequireAuthorization(Policies.Admin, Policies.Reports);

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

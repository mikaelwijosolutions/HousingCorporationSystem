using ClosedXML.Excel;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>How a share-week's use is filtered.</summary>
public enum UsageFilter
{
    All = 0,
    /// <summary>No "Kommer" at any of the last N times the week has been (and at least one counted time).</summary>
    Unused = 1,
    /// <summary>The owner has answered "Kommer inte" for the next time the week comes.</summary>
    NotComingNext = 2,
    /// <summary>No answer yet for the next time the week comes.</summary>
    NotAnsweredNext = 3,
}

/// <summary>The search on the Sök andelsveckor page and its Excel export.</summary>
public sealed record ShareWeekFilter(
    int? MinAge = null, int? MaxAge = null, Gender Gender = Gender.Unknown, bool IncludeCoOwners = false,
    int? House = null, int? Week = null,
    UsageFilter Usage = UsageFilter.All, int Years = 3, bool NotAnsweredCountsAsUnused = true)
{
    public bool HasPersonFilter => MinAge is not null || MaxAge is not null || Gender != Gender.Unknown;
}

/// <summary>An owner as shown in the search: age and gender, never the personnummer.</summary>
public sealed record FinderOwner(int MemberId, string MemberCode, string Name, OwnerCategory Category, int? Age, Gender Gender,
                                 string? Phone, string? MobilePhone, string? Email, string? CareOf, string? StreetAddress,
                                 string? PostalAddress);

/// <summary>One house-week with its owners, the next time it comes, and how it was used the last N times.</summary>
public sealed record FinderRow(int ShareWeekId, int ShareId, string SearchCode, int House, int WeekNumber,
                               List<FinderOwner> Owners,
                               int? NextYear, DateOnly? NextStart, ArrivalStatus NextStatus,
                               int CountedTimes, int Coming, int NotComing, int NotAnswered, int? LastComingYear)
{
    public FinderOwner? MainOwner => Owners.FirstOrDefault(o => o.Category == OwnerCategory.Invoiced)
                                     ?? Owners.FirstOrDefault(o => o.Category == OwnerCategory.Arrival);
    public string MainName => MainOwner?.Name ?? "";
    public int? MainAge => MainOwner?.Age;
    public string MainGender => MainOwner is null ? "" : PersonalNumberInfo.Text(MainOwner.Gender);
}

/// <summary>
/// Finds share-weeks (andelsveckor) by the owners' age and gender and by how the weeks are used, so the
/// association can see which weeks may be free to rent out. Staff only.
/// </summary>
/// <remarks>
/// Use comes from the arrival answers (ArrivalNotices). A time counts when the week has ended and its year is
/// on or after the first year anyone answered in the app; earlier years are unknown, not unused.
/// </remarks>
public static class ShareWeekFinder
{
    public static async Task<List<FinderRow>> SearchAsync(AppDbContext db, ShareWeekFilter f, IFieldProtector protector,
                                                          DateOnly today, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Only staff can search share-weeks.");

        var q = db.ShareWeeks.AsNoTracking().Where(w => w.WeekNumber >= 1 && w.WeekNumber <= 53);
        if (f.House is int h) q = q.Where(w => w.House == h);
        if (f.Week is int wk) q = q.Where(w => w.WeekNumber == wk);
        var weeks = await q
            .OrderBy(w => w.WeekNumber).ThenBy(w => w.House).ThenBy(w => w.ShareId)
            .Select(w => new { w.Id, w.ShareId, w.Share!.SearchCode, w.House, w.WeekNumber })
            .ToListAsync(ct);

        var shareIds = weeks.Select(w => w.ShareId).Distinct().ToList();
        var ownerships = await db.Ownerships.AsNoTracking()
            .Where(o => o.ShareId != null && shareIds.Contains(o.ShareId.Value))
            .Select(o => new { ShareId = o.ShareId!.Value, o.Category, o.Member })
            .ToListAsync(ct);
        var people = new Dictionary<int, (int? Age, Gender Gender)>();
        (int? Age, Gender Gender) Person(Member m)
        {
            if (people.TryGetValue(m.Id, out var p)) return p;
            var pn = protector.DecryptForDisplay(m.PersonalNumberEncrypted);
            var age = PersonalNumberInfo.Age(pn, today);
            return people[m.Id] = (age, age is null ? Gender.Unknown : PersonalNumberInfo.GenderOf(pn));
        }
        var ownersByShare = ownerships
            .Where(o => o.Member is not null)
            .GroupBy(o => o.ShareId)
            .ToDictionary(g => g.Key, g => g
                .OrderBy(o => o.Category).ThenBy(o => o.Member!.LastName).ThenBy(o => o.Member!.FirstName)
                .Select(o =>
                {
                    var m = o.Member!;
                    var (age, gender) = Person(m);
                    return new FinderOwner(m.Id, m.MemberCode, m.FullName, o.Category, age, gender, m.Phone, m.MobilePhone,
                                           m.Email, m.CareOf, m.StreetAddress, m.PostalAddress);
                })
                .ToList());

        var ids = weeks.Select(w => w.Id).ToList();
        var firstYear = await db.ArrivalNotices.AsNoTracking().Select(n => (int?)n.Year).MinAsync(ct)
                        ?? ArrivalService.WeekOf(today).Year;
        var years = Math.Clamp(f.Years, 1, 10);
        var notices = (await db.ArrivalNotices.AsNoTracking()
                .Where(n => ids.Contains(n.ShareWeekId) && n.Year >= firstYear && n.Year >= today.Year - 7 * years - 8)
                .Select(n => new { n.ShareWeekId, n.Year, n.Status })
                .ToListAsync(ct))
            .ToDictionary(n => (n.ShareWeekId, n.Year), n => n.Status);
        ArrivalStatus StatusOf(int id, int year) => notices.GetValueOrDefault((id, year), ArrivalStatus.NotAnswered);

        var rows = new List<FinderRow>();
        foreach (var w in weeks)
        {
            var allOwners = ownersByShare.GetValueOrDefault(w.ShareId) ?? [];
            // Städveckor (10) are not member weeks.
            if (allOwners.Count > 0 && allOwners.All(o => o.Category == OwnerCategory.Excluded)) continue;
            var owners = allOwners.Where(o => o.Category != OwnerCategory.Excluded).ToList();

            var next = NextYearFor(w.WeekNumber, today);
            var past = PastYearsFor(w.WeekNumber, today, years).Where(y => y >= firstYear).ToList();
            var statuses = past.Select(y => (Year: y, Status: StatusOf(w.Id, y))).ToList();
            var row = new FinderRow(w.Id, w.ShareId, w.SearchCode, w.House, w.WeekNumber, owners,
                next, next is int ny ? ArrivalService.DatesOf(ny, w.WeekNumber).Start : null,
                next is int ny2 ? StatusOf(w.Id, ny2) : ArrivalStatus.NotAnswered,
                statuses.Count,
                statuses.Count(s => s.Status == ArrivalStatus.Coming),
                statuses.Count(s => s.Status == ArrivalStatus.NotComing),
                statuses.Count(s => s.Status == ArrivalStatus.NotAnswered),
                statuses.Where(s => s.Status == ArrivalStatus.Coming).Select(s => (int?)s.Year).Max());
            if (Matches(row, f)) rows.Add(row);
        }
        return rows;
    }

    public static bool Matches(FinderRow r, ShareWeekFilter f)
    {
        if (f.HasPersonFilter)
        {
            var who = f.IncludeCoOwners
                ? r.Owners.Where(o => o.Category is OwnerCategory.Invoiced or OwnerCategory.CoOwner)
                : r.Owners.Where(o => o.Category == OwnerCategory.Invoiced);
            if (!who.Any(o => (f.MinAge is null || o.Age >= f.MinAge)
                              && (f.MaxAge is null || o.Age <= f.MaxAge)
                              && (f.Gender == Gender.Unknown || o.Gender == f.Gender)))
                return false;
        }
        return f.Usage switch
        {
            UsageFilter.Unused => r.CountedTimes > 0 && r.Coming == 0
                                  && (f.NotAnsweredCountsAsUnused || r.NotAnswered == 0),
            UsageFilter.NotComingNext => r.NextYear is not null && r.NextStatus == ArrivalStatus.NotComing,
            UsageFilter.NotAnsweredNext => r.NextYear is not null && r.NextStatus == ArrivalStatus.NotAnswered,
            _ => true,
        };
    }

    /// <summary>Year of the next time the week comes; the current week counts until it ends.</summary>
    public static int? NextYearFor(int week, DateOnly today)
    {
        var (thisYear, _) = ArrivalService.WeekOf(today);
        for (var y = thisYear; y <= thisYear + 6; y++)
            if (week <= ArrivalService.WeeksIn(y) && ArrivalService.DatesOf(y, week).End >= today) return y;
        return null;
    }

    /// <summary>The years of the last <paramref name="count"/> times the week has ended, latest first.</summary>
    public static IEnumerable<int> PastYearsFor(int week, DateOnly today, int count)
    {
        var (thisYear, _) = ArrivalService.WeekOf(today);
        var found = 0;
        for (var y = thisYear; y >= thisYear - 7 * count - 7 && found < count; y--)
        {
            if (week > ArrivalService.WeeksIn(y) || ArrivalService.DatesOf(y, week).End >= today) continue;
            found++;
            yield return y;
        }
    }

    public static string StatusText(ArrivalStatus s) => s switch
    {
        ArrivalStatus.Coming => "Kommer",
        ArrivalStatus.NotComing => "Kommer inte",
        _ => "Ej svarat",
    };

    private static readonly string[] Headers =
    [
        "Stuga", "Vecka", "Andel", "Nästa gång", "Svar nästa gång", "Gånger räknade", "Kommer", "Kommer inte", "Ej svarat",
        "Senast kommit", "Ägar-id", "Huvudägare", "Ålder", "Kön", "Medägare", "Telefon", "Mobil", "E-post", "c/o", "Adress",
        "Postadress",
    ];

    /// <summary>An .xlsx with the rows as a filterable Excel table. Age and gender only, no personnummer.</summary>
    public static byte[] ToExcel(IReadOnlyList<FinderRow> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Andelsveckor");
        for (var c = 0; c < Headers.Length; c++) ws.Cell(1, c + 1).SetValue(Headers[c]);
        var r = 2;
        foreach (var x in rows)
        {
            var m = x.MainOwner;
            ws.Cell(r, 1).SetValue(x.House);
            ws.Cell(r, 2).SetValue(x.WeekNumber);
            ws.Cell(r, 3).SetValue(x.SearchCode);
            if (x.NextStart is DateOnly d)
            {
                ws.Cell(r, 4).SetValue(d.ToDateTime(TimeOnly.MinValue));
                ws.Cell(r, 4).Style.DateFormat.Format = "yyyy-mm-dd";
            }
            ws.Cell(r, 5).SetValue(x.NextYear is null ? "" : StatusText(x.NextStatus));
            ws.Cell(r, 6).SetValue(x.CountedTimes);
            ws.Cell(r, 7).SetValue(x.Coming);
            ws.Cell(r, 8).SetValue(x.NotComing);
            ws.Cell(r, 9).SetValue(x.NotAnswered);
            if (x.LastComingYear is int ly) ws.Cell(r, 10).SetValue(ly);
            ws.Cell(r, 11).SetValue(m?.MemberCode ?? "");
            ws.Cell(r, 12).SetValue(m?.Name ?? "");
            if (m?.Age is int age) ws.Cell(r, 13).SetValue(age);
            ws.Cell(r, 14).SetValue(m is null ? "" : PersonalNumberInfo.Text(m.Gender));
            ws.Cell(r, 15).SetValue(string.Join(", ", x.Owners.Where(o => o.Category == OwnerCategory.CoOwner)
                .Select(o => o.Age is int a ? $"{o.Name} ({a})" : o.Name)));
            ws.Cell(r, 16).SetValue(m?.Phone ?? "");
            ws.Cell(r, 17).SetValue(m?.MobilePhone ?? "");
            ws.Cell(r, 18).SetValue(m?.Email ?? "");
            ws.Cell(r, 19).SetValue(m?.CareOf ?? "");
            ws.Cell(r, 20).SetValue(m?.StreetAddress ?? "");
            ws.Cell(r, 21).SetValue(m?.PostalAddress ?? "");
            r++;
        }
        var table = ws.Range(1, 1, Math.Max(r - 1, 2), Headers.Length).CreateTable("Andelsveckor");
        table.Theme = XLTableTheme.TableStyleMedium2;
        table.ShowAutoFilter = true;
        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents(1, Math.Min(r, 500), 6, 50);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static string FileName(DateTime now) => $"Andelsveckor {now:yyyy-MM-dd}.xlsx";
}

using System.Globalization;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>One owner of a share, as shown on the weekly arrival list.</summary>
public sealed record ArrivalOwner(int MemberId, string MemberCode, string Name, OwnerCategory Category,
                                  string? Phone, string? MobilePhone, string? Email);

/// <summary>One house-week in a given week, with its owners and their answer.</summary>
public sealed record ArrivalRow(int ShareWeekId, int ShareId, string SearchCode, int House, int WeekNumber, int Year,
                                List<ArrivalOwner> Owners, ArrivalStatus Status, string? Note,
                                DateTime? UpdatedAtUtc, string? UpdatedBy);

/// <summary>One house-week of a share and its owners.</summary>
public sealed record OccupancyRow(int ShareWeekId, int ShareId, string SearchCode, int House, int WeekNumber,
                                  List<ArrivalOwner> Owners);

/// <summary>A week the signed-in member owns, at its next occurrence.</summary>
public sealed record MyWeek(int ShareWeekId, int House, int WeekNumber, int Year, DateOnly Start, DateOnly End,
                            ArrivalStatus Status, string? Note, DateTime? UpdatedAtUtc, string? UpdatedBy);

/// <summary>
/// Who is coming which week (the old "Ankomstlista" report), plus the owners' own answers.
/// </summary>
public class ArrivalService
{
    /// <summary>ISO week (year, number) for a date.</summary>
    public static (int Year, int Week) WeekOf(DateOnly date)
    {
        var dt = date.ToDateTime(TimeOnly.MinValue);
        return (ISOWeek.GetYear(dt), ISOWeek.GetWeekOfYear(dt));
    }

    /// <summary>Monday to Sunday of an ISO week.</summary>
    public static (DateOnly Start, DateOnly End) DatesOf(int year, int week)
    {
        var monday = DateOnly.FromDateTime(ISOWeek.ToDateTime(year, week, DayOfWeek.Monday));
        return (monday, monday.AddDays(6));
    }

    public static int WeeksIn(int year) => ISOWeek.GetWeeksInYear(year);

    /// <summary>All house-weeks for the week, with owners and answers for that year. Staff only.</summary>
    public async Task<List<ArrivalRow>> GetWeekAsync(AppDbContext db, int year, int week, CancellationToken ct = default)
    {
        var rows = await GetOccupancyAsync(db, week, null, ct);
        var ids = rows.Select(r => r.ShareWeekId).ToList();
        var notices = await db.ArrivalNotices.AsNoTracking()
            .Where(n => n.Year == year && ids.Contains(n.ShareWeekId))
            .ToDictionaryAsync(n => n.ShareWeekId, ct);

        return rows.Select(r =>
        {
            notices.TryGetValue(r.ShareWeekId, out var n);
            return new ArrivalRow(r.ShareWeekId, r.ShareId, r.SearchCode, r.House, r.WeekNumber, year, r.Owners,
                n?.Status ?? ArrivalStatus.NotAnswered, n?.Note, n?.UpdatedAtUtc, n?.UpdatedBy);
        }).ToList();
    }

    /// <summary>
    /// Who has which cabin which week (Access: "Medlemslista per vecka"/"per hus"), optionally filtered
    /// by week number, house, or both. Staff only.
    /// </summary>
    public async Task<List<OccupancyRow>> GetOccupancyAsync(AppDbContext db, int? week, int? house, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Only staff can see who owns which week.");

        var q = db.ShareWeeks.AsNoTracking();
        if (week is not null) q = q.Where(w => w.WeekNumber == week);
        if (house is not null) q = q.Where(w => w.House == house);

        return await q
            .OrderBy(w => w.WeekNumber).ThenBy(w => w.House).ThenBy(w => w.ShareId)
            .Select(w => new OccupancyRow(w.Id, w.ShareId, w.Share!.SearchCode, w.House, w.WeekNumber,
                w.Share.Ownerships
                    .Where(o => o.Category != OwnerCategory.Excluded)
                    .OrderBy(o => o.Category).ThenBy(o => o.Member!.LastName)
                    .Select(o => new ArrivalOwner(o.MemberId, o.Member!.MemberCode,
                        (o.Member.FirstName + " " + o.Member.LastName).Trim(), o.Category,
                        o.Member.Phone, o.Member.MobilePhone, o.Member.Email))
                    .ToList()))
            .ToListAsync(ct);
    }

    /// <summary>Distinct house numbers, for filters.</summary>
    public async Task<List<int>> GetHousesAsync(AppDbContext db, CancellationToken ct = default) =>
        await db.ShareWeeks.AsNoTracking().Select(w => w.House).Distinct().OrderBy(h => h).ToListAsync(ct);

    /// <summary>
    /// The member's own weeks at their next occurrence from <paramref name="today"/> (the current week
    /// counts until it ends), soonest first. Uses the member-scoped context, so only their shares appear.
    /// </summary>
    public async Task<List<MyWeek>> GetMyWeeksAsync(AppDbContext db, DateOnly today, CancellationToken ct = default)
    {
        if (db.Scope.MemberId is null) return [];

        var shareWeeks = await db.Ownerships.AsNoTracking()
            .Where(o => o.Category != OwnerCategory.Excluded && o.ShareId != null)
            .SelectMany(o => o.Share!.Weeks)
            .Select(w => new { w.Id, w.ShareId, w.House, w.WeekNumber })
            .Distinct()
            .ToListAsync(ct);

        var (thisYear, thisWeek) = WeekOf(today);
        var occurrences = shareWeeks
            .Select(w => new { w, Year = NextYearFor(w.WeekNumber, thisYear, thisWeek) })
            .Where(x => x.Year is not null)
            .ToList();

        var ids = occurrences.Select(x => x.w.Id).ToList();
        var years = occurrences.Select(x => x.Year!.Value).Distinct().ToList();
        var notices = await db.ArrivalNotices.AsNoTracking()
            .Where(n => ids.Contains(n.ShareWeekId) && years.Contains(n.Year))
            .ToListAsync(ct);

        return occurrences
            .Select(x =>
            {
                var year = x.Year!.Value;
                var n = notices.FirstOrDefault(n => n.ShareWeekId == x.w.Id && n.Year == year);
                var (start, end) = DatesOf(year, x.w.WeekNumber);
                return new MyWeek(x.w.Id, x.w.House, x.w.WeekNumber, year, start, end,
                    n?.Status ?? ArrivalStatus.NotAnswered, n?.Note, n?.UpdatedAtUtc, n?.UpdatedBy);
            })
            .OrderBy(w => w.Start).ThenBy(w => w.House)
            .ToList();
    }

    /// <summary>Year of the next occurrence of a week number, or null if it never comes (week 53 in a 52-week stretch).</summary>
    private static int? NextYearFor(int week, int thisYear, int thisWeek)
    {
        if (week < 1 || week > 53) return null;
        for (var y = week >= thisWeek ? thisYear : thisYear + 1; y <= thisYear + 6; y++)
            if (week <= WeeksIn(y)) return y;
        return null;
    }

    /// <summary>
    /// Records an answer. Staff can set any week; a member only weeks of shares they own and only
    /// until the week has ended. <see cref="ArrivalStatus.NotAnswered"/> removes the answer.
    /// </summary>
    public async Task SetAsync(AppDbContext db, int shareWeekId, int year, ArrivalStatus status, string? note,
                               string updatedBy, DateOnly today, CancellationToken ct = default)
    {
        var shareWeek = await db.ShareWeeks.SingleOrDefaultAsync(w => w.Id == shareWeekId, ct)
                        ?? throw new InvalidOperationException("Veckan finns inte.");
        if (shareWeek.WeekNumber > WeeksIn(year)) throw new InvalidOperationException($"År {year} har ingen vecka {shareWeek.WeekNumber}.");

        int? memberId = null;
        if (!db.Scope.IsStaff)
        {
            memberId = db.Scope.MemberId ?? throw new UnauthorizedAccessException("Inte inloggad som medlem.");
            var owns = await db.Ownerships.AnyAsync(o => o.ShareId == shareWeek.ShareId && o.Category != OwnerCategory.Excluded, ct);
            if (!owns) throw new UnauthorizedAccessException("Du äger inte den här veckan.");
            if (DatesOf(year, shareWeek.WeekNumber).End < today)
                throw new InvalidOperationException("Veckan har redan varit.");
        }

        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note?.Length > 200) note = note[..200];

        var existing = await db.ArrivalNotices.SingleOrDefaultAsync(n => n.ShareWeekId == shareWeekId && n.Year == year, ct);
        if (status == ArrivalStatus.NotAnswered)
        {
            if (existing is not null) db.ArrivalNotices.Remove(existing);
        }
        else
        {
            if (existing is null)
            {
                existing = new ArrivalNotice { ShareWeekId = shareWeekId, ShareId = shareWeek.ShareId, Year = year };
                db.ArrivalNotices.Add(existing);
            }
            existing.Status = status;
            existing.Note = note;
            existing.UpdatedAtUtc = DateTime.UtcNow;
            existing.UpdatedBy = updatedBy.Length > 120 ? updatedBy[..120] : updatedBy;
            existing.UpdatedByMemberId = memberId;
        }
        await db.SaveChangesAsync(ct);
    }
}

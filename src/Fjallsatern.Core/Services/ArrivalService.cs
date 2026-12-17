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
                                DateTime? UpdatedAtUtc, string? UpdatedBy,
                                ArrivalNotice? Notice = null, CheckOutReport? CheckOut = null);

/// <summary>One house-week of a share and its owners.</summary>
public sealed record OccupancyRow(int ShareWeekId, int ShareId, string SearchCode, int House, int WeekNumber,
                                  List<ArrivalOwner> Owners);

/// <summary>How a week on Mina sidor relates to renting.</summary>
public enum WeekRental
{
    /// <summary>The member's own week, used as usual.</summary>
    None = 0,
    /// <summary>Own week, put out for rental (uthyrningsuppdrag), not rented yet.</summary>
    OfferedOut = 1,
    /// <summary>Own week that the association has rented out this year: the renter sends the arrival notice.</summary>
    RentedOut = 2,
    /// <summary>A week the member rents from the association.</summary>
    Rented = 3,
}

/// <summary>A week the signed-in member owns (at its next occurrence) or rents.</summary>
public sealed record MyWeek(int ShareWeekId, int House, int WeekNumber, int Year, DateOnly Start, DateOnly End,
                            ArrivalStatus Status, string? Note, DateTime? UpdatedAtUtc, string? UpdatedBy,
                            ArrivalNotice? Notice = null, CheckOutReport? CheckOut = null,
                            WeekRental Rental = WeekRental.None, int? OfferId = null)
{
    /// <summary>Whether the member sends the arrival notice and check-out for this week.</summary>
    public bool IsMine => Rental != WeekRental.RentedOut;
}

/// <summary>One answer in the administrators' arrival inbox.</summary>
public sealed record InboxRow(ArrivalNotice Notice, int House, int WeekNumber, string SearchCode);

/// <summary>What the arrival form (Ankomstanmälan) asks for, besides the week.</summary>
public sealed record ArrivalDetails(string? GuestName, string? ContactEmail, string? ContactPhone, int? Guests,
                                    string? CarRegistration, bool? Pets, int LinenSets, int FirewoodCartons, string? Message,
                                    bool CleaningOrdered = false);

/// <summary>What the check-out form (Utcheckning) asks for, besides the week.</summary>
public sealed record CheckOutDetails(bool KeyReturned, bool FireplaceCleaned, bool EverythingPaid, bool FinalCleaningDone,
                                     string? Message, string? GuestName, string? ContactEmail, string? ContactPhone);

/// <summary>
/// Who is coming which week (the old "Ankomstlista" report), plus the owners' own answers.
/// </summary>
public class ArrivalService
{
    /// <summary>
    /// The week (year, number) a date belongs to. Weeks are numbered as ISO weeks, but the stay runs from the
    /// Saturday before (cabin change), so a Saturday already belongs to the next week.
    /// </summary>
    public static (int Year, int Week) WeekOf(DateOnly date)
    {
        var dt = date.AddDays(2).ToDateTime(TimeOnly.MinValue);
        return (ISOWeek.GetYear(dt), ISOWeek.GetWeekOfYear(dt));
    }

    /// <summary>
    /// The stay of a week: from the Saturday before the ISO week to the Saturday at its end, because the cabins
    /// change on Saturdays (Mikael, 2026-12-11). Week 2 of 2027 is Saturday 9 to Saturday 16 January.
    /// </summary>
    public static (DateOnly Start, DateOnly End) DatesOf(int year, int week)
    {
        var monday = DateOnly.FromDateTime(ISOWeek.ToDateTime(year, week, DayOfWeek.Monday));
        return (monday.AddDays(-2), monday.AddDays(5));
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
        var checkOuts = await db.CheckOutReports.AsNoTracking()
            .Where(c => c.Year == year && ids.Contains(c.ShareWeekId))
            .ToDictionaryAsync(c => c.ShareWeekId, ct);

        return rows.Select(r =>
        {
            notices.TryGetValue(r.ShareWeekId, out var n);
            checkOuts.TryGetValue(r.ShareWeekId, out var c);
            return new ArrivalRow(r.ShareWeekId, r.ShareId, r.SearchCode, r.House, r.WeekNumber, year, r.Owners,
                n?.Status ?? ArrivalStatus.NotAnswered, n?.Note, n?.UpdatedAtUtc, n?.UpdatedBy, n, c);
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
    public Task<List<MyWeek>> GetMyWeeksAsync(AppDbContext db, DateOnly today, CancellationToken ct = default)
    {
        var (thisYear, thisWeek) = WeekOf(today);
        return GetMyOccurrencesAsync(db, w => NextYearFor(w, thisYear, thisWeek) is { } y ? [y] : [],
                                     (y, w) => DatesOf(y, w).End >= today, ct);
    }

    /// <summary>How long after a week has ended its guests can still check out.</summary>
    public const int CheckOutDaysAfter = 14;

    /// <summary>
    /// The member's weeks that can be checked out now: from the day before arrival until the week ended at most <see cref="CheckOutDaysAfter"/> days ago. Latest first.
    /// </summary>
    public async Task<List<MyWeek>> GetMyCheckOutWeeksAsync(AppDbContext db, DateOnly today, CancellationToken ct = default)
    {
        var (thisYear, _) = WeekOf(today);
        var weeks = await GetMyOccurrencesAsync(db, w =>
            new[] { thisYear - 1, thisYear }.Where(y => w <= WeeksIn(y) && CanCheckOut(y, w, today)),
            (y, w) => CanCheckOut(y, w, today), ct);
        return weeks.OrderByDescending(w => w.Start).ThenBy(w => w.House).ToList();
    }

    private static bool CanCheckOut(int year, int week, DateOnly today)
    {
        var (start, end) = DatesOf(year, week);
        return start.AddDays(-1) <= today && today <= end.AddDays(CheckOutDaysAfter);
    }

    /// <param name="yearsFor">The years of an owned week number to show.</param>
    /// <param name="showRented">Whether a rented week (year, week number) is shown.</param>
    private static async Task<List<MyWeek>> GetMyOccurrencesAsync(AppDbContext db, Func<int, IEnumerable<int>> yearsFor,
                                                                  Func<int, int, bool> showRented, CancellationToken ct)
    {
        if (db.Scope.MemberId is not int memberId) return [];

        var shareWeeks = await db.Ownerships.AsNoTracking()
            .Where(o => o.Category != OwnerCategory.Excluded && o.ShareId != null)
            .SelectMany(o => o.Share!.Weeks)
            .Select(w => new { w.Id, w.ShareId, w.House, w.WeekNumber })
            .Distinct()
            .ToListAsync(ct);

        var occurrences = shareWeeks
            .Where(w => w.WeekNumber is >= 1 and <= 53)
            .SelectMany(w => yearsFor(w.WeekNumber).Select(y => new { w, Year = y, Rented = false }))
            .ToList();

        // Weeks the member rents from the association (the filter only returns their own bookings).
        var rented = await db.RentalRequestWeeks.AsNoTracking()
            .Where(r => r.Status == RentalWeekStatus.Approved)
            .Select(r => new { r.ShareWeekId, r.ShareId, r.ShareWeek!.House, r.ShareWeek.WeekNumber, r.Year })
            .ToListAsync(ct);
        foreach (var r in rented.Where(r => showRented(r.Year, r.WeekNumber)))
            if (!occurrences.Any(o => o.w.Id == r.ShareWeekId && o.Year == r.Year))
                occurrences.Add(new { w = new { Id = r.ShareWeekId, r.ShareId, r.House, r.WeekNumber }, r.Year, Rented = true });

        var ids = occurrences.Select(x => x.w.Id).Distinct().ToList();
        var years = occurrences.Select(x => x.Year).Distinct().ToList();
        var notices = await db.ArrivalNotices.AsNoTracking()
            .Where(n => ids.Contains(n.ShareWeekId) && years.Contains(n.Year))
            .ToListAsync(ct);
        var checkOuts = await db.CheckOutReports.AsNoTracking()
            .Where(c => ids.Contains(c.ShareWeekId) && years.Contains(c.Year))
            .ToListAsync(ct);
        // The owner's own offers, and whether someone else has rented the week: only ids, past the renter filter.
        var offers = await db.RentalOffers.AsNoTracking()
            .Where(o => ids.Contains(o.ShareWeekId) && years.Contains(o.Year) && o.Status != RentalOfferStatus.Withdrawn)
            .Select(o => new { o.Id, o.ShareWeekId, o.Year, o.Status })
            .ToListAsync(ct);
        var rentedOut = (await db.RentalRequestWeeks.IgnoreQueryFilters().AsNoTracking()
            .Where(r => ids.Contains(r.ShareWeekId) && years.Contains(r.Year) && r.Status == RentalWeekStatus.Approved
                        && r.MemberId != memberId)
            .Select(r => new { r.ShareWeekId, r.Year })
            .ToListAsync(ct)).ToHashSet();

        return occurrences
            .Select(x =>
            {
                var rentedByOther = rentedOut.Contains(new { ShareWeekId = x.w.Id, x.Year });
                var offer = offers.FirstOrDefault(o => o.ShareWeekId == x.w.Id && o.Year == x.Year);
                var rental = x.Rented ? WeekRental.Rented
                    : rentedByOther ? WeekRental.RentedOut
                    : offer?.Status == RentalOfferStatus.Open ? WeekRental.OfferedOut
                    : WeekRental.None;
                // The owner of a rented-out week does not see the renter's arrival details.
                var n = rental == WeekRental.RentedOut ? null : notices.FirstOrDefault(n => n.ShareWeekId == x.w.Id && n.Year == x.Year);
                var c = rental == WeekRental.RentedOut ? null : checkOuts.FirstOrDefault(c => c.ShareWeekId == x.w.Id && c.Year == x.Year);
                var (start, end) = DatesOf(x.Year, x.w.WeekNumber);
                return new MyWeek(x.w.Id, x.w.House, x.w.WeekNumber, x.Year, start, end,
                    n?.Status ?? ArrivalStatus.NotAnswered, n?.Note, n?.UpdatedAtUtc, n?.UpdatedBy, n, c,
                    rental, offer?.Status == RentalOfferStatus.Open ? offer.Id : null);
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
    /// Arrival form details already stored are kept.
    /// </summary>
    public async Task SetAsync(AppDbContext db, int shareWeekId, int year, ArrivalStatus status, string? note,
                               string updatedBy, DateOnly today, CancellationToken ct = default)
    {
        var (shareWeek, memberId) = await AuthorizeAsync(db, shareWeekId, year, ct);
        if (memberId is not null && DatesOf(year, shareWeek.WeekNumber).End < today)
            throw new InvalidOperationException("Veckan har redan varit.");

        var existing = await db.ArrivalNotices.SingleOrDefaultAsync(n => n.ShareWeekId == shareWeekId && n.Year == year, ct);
        if (status == ArrivalStatus.NotAnswered)
        {
            if (existing is not null) db.ArrivalNotices.Remove(existing);
        }
        else
        {
            existing = Upsert(db, existing, shareWeek, year);
            existing.Status = status;
            existing.Note = Clean(note, 1000);
            Stamp(existing, updatedBy, memberId);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Ankomstanmälan: marks the week as coming and stores the form. Same access rules as <see cref="SetAsync"/>.
    /// </summary>
    /// <param name="cleaning">The settings and Swedish time now, to stop a member changing the cleaning order after its deadline.</param>
    public async Task RegisterArrivalAsync(AppDbContext db, int shareWeekId, int year, ArrivalDetails d,
                                           string updatedBy, DateOnly today, CancellationToken ct = default,
                                           (SettingsValues Settings, DateTime NowLocal)? cleaning = null)
    {
        var (shareWeek, memberId) = await AuthorizeAsync(db, shareWeekId, year, ct);
        if (memberId is not null && DatesOf(year, shareWeek.WeekNumber).End < today)
            throw new InvalidOperationException("Veckan har redan varit.");
        if (d.Guests is < 1 or > 30) throw new InvalidOperationException("Ange antal personer (1–30).");
        if (d.LinenSets is < 0 or > 30) throw new InvalidOperationException("Ange antal linneset (0–30).");
        if (d.FirewoodCartons is < 0 or > 30) throw new InvalidOperationException("Ange antal kartonger ved (0–30).");

        var n = Upsert(db, await db.ArrivalNotices.SingleOrDefaultAsync(n => n.ShareWeekId == shareWeekId && n.Year == year, ct),
                       shareWeek, year);
        n.Status = ArrivalStatus.Coming;
        n.Note = Clean(d.Message, 1000);
        n.GuestName = Clean(d.GuestName, 120);
        n.ContactEmail = Clean(d.ContactEmail, 100);
        n.ContactPhone = Clean(d.ContactPhone, 30);
        n.Guests = d.Guests;
        n.CarRegistration = Clean(d.CarRegistration?.ToUpperInvariant(), 40);
        n.Pets = d.Pets;
        n.LinenSets = d.LinenSets;
        n.FirewoodCartons = d.FirewoodCartons;
        if (n.CleaningOrdered != d.CleaningOrdered)
        {
            if (memberId is not null && cleaning is { } c && !CleaningRules.IsOpen(c.Settings, year, shareWeek.WeekNumber, c.NowLocal))
                throw new InvalidOperationException(
                    $"Städning kunde beställas eller avbeställas senast {CleaningRules.Format(CleaningRules.Deadline(c.Settings, year, shareWeek.WeekNumber))}. Kontakta receptionen.");
            n.CleaningOrdered = d.CleaningOrdered;
            n.CleaningChangedAtUtc = DateTime.UtcNow;
        }
        Stamp(n, updatedBy, memberId);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Utcheckning. Staff can report any week; a member only weeks of shares they own, from the day
    /// before arrival until <see cref="CheckOutDaysAfter"/> days after it. Sending again replaces the report.
    /// </summary>
    public async Task CheckOutAsync(AppDbContext db, int shareWeekId, int year, CheckOutDetails d,
                                    string submittedBy, DateOnly today, CancellationToken ct = default)
    {
        var (shareWeek, memberId) = await AuthorizeAsync(db, shareWeekId, year, ct);
        if (memberId is not null && !CanCheckOut(year, shareWeek.WeekNumber, today))
            throw new InvalidOperationException("Utcheckning kan bara göras under veckan och upp till två veckor efter.");

        var r = await db.CheckOutReports.SingleOrDefaultAsync(c => c.ShareWeekId == shareWeekId && c.Year == year, ct);
        if (r is null)
        {
            r = new CheckOutReport { ShareWeekId = shareWeekId, ShareId = shareWeek.ShareId, Year = year };
            db.CheckOutReports.Add(r);
        }
        r.KeyReturned = d.KeyReturned;
        r.FireplaceCleaned = d.FireplaceCleaned;
        r.EverythingPaid = d.EverythingPaid;
        r.FinalCleaningDone = d.FinalCleaningDone;
        r.Message = Clean(d.Message, 1000);
        r.GuestName = Clean(d.GuestName, 120);
        r.ContactEmail = Clean(d.ContactEmail, 100);
        r.ContactPhone = Clean(d.ContactPhone, 30);
        r.SubmittedAtUtc = DateTime.UtcNow;
        r.SubmittedBy = Clean(submittedBy, 120);
        r.SubmittedByMemberId = memberId;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Loads the share-week and checks the caller may act on it. Returns the member id, or null for staff.</summary>
    private static async Task<(ShareWeek ShareWeek, int? MemberId)> AuthorizeAsync(AppDbContext db, int shareWeekId, int year,
                                                                                   CancellationToken ct)
    {
        var shareWeek = await db.ShareWeeks.SingleOrDefaultAsync(w => w.Id == shareWeekId, ct)
                        ?? throw new InvalidOperationException("Veckan finns inte.");
        if (shareWeek.WeekNumber > WeeksIn(year)) throw new InvalidOperationException($"År {year} har ingen vecka {shareWeek.WeekNumber}.");
        if (db.Scope.IsStaff) return (shareWeek, null);

        var memberId = db.Scope.MemberId ?? throw new UnauthorizedAccessException("Inte inloggad som medlem.");
        // A renter acts for the week they rent that year (the filter only returns their own bookings).
        if (await db.RentalRequestWeeks.AnyAsync(r => r.ShareWeekId == shareWeekId && r.Year == year
                                                      && r.Status == RentalWeekStatus.Approved, ct))
            return (shareWeek, memberId);
        var owns = await db.Ownerships.AnyAsync(o => o.ShareId == shareWeek.ShareId && o.Category != OwnerCategory.Excluded, ct);
        if (!owns) throw new UnauthorizedAccessException("Du äger inte den här veckan.");
        if (await RentalService.IsRentedAsync(db, shareWeekId, year, ct))
            throw new InvalidOperationException("Veckan är uthyrd via föreningen det året. Den som hyr gör ankomstanmälan.");
        return (shareWeek, memberId);
    }

    private static ArrivalNotice Upsert(AppDbContext db, ArrivalNotice? existing, ShareWeek shareWeek, int year)
    {
        if (existing is not null) return existing;
        existing = new ArrivalNotice { ShareWeekId = shareWeek.Id, ShareId = shareWeek.ShareId, Year = year };
        db.ArrivalNotices.Add(existing);
        return existing;
    }

    private static void Stamp(ArrivalNotice n, string updatedBy, int? memberId)
    {
        n.UpdatedAtUtc = DateTime.UtcNow;
        n.UpdatedBy = Clean(updatedBy, 120);
        n.UpdatedByMemberId = memberId;
        // A member's answer lands in the administrators' inbox as unseen; staff who register it have seen it.
        n.SeenAtUtc = memberId is null ? n.UpdatedAtUtc : null;
        n.SeenBy = memberId is null ? Clean(updatedBy, 256) : null;
    }

    // ---- Inkorg: arrival answers from members for the administrators to tick off ----

    /// <summary>How many answers no administrator has ticked off yet. Staff only.</summary>
    public async Task<int> CountUnseenAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) return 0;
        return await db.ArrivalNotices.CountAsync(n => n.SeenAtUtc == null, ct);
    }

    /// <summary>The inbox: unseen answers first, then (if asked) the seen ones, newest first. Staff only.</summary>
    public async Task<List<InboxRow>> GetInboxAsync(AppDbContext db, bool includeSeen, int take = 500, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Only staff can see the arrival inbox.");
        var q = db.ArrivalNotices.AsNoTracking();
        if (!includeSeen) q = q.Where(n => n.SeenAtUtc == null);
        var rows = await q
            .OrderBy(n => n.SeenAtUtc == null ? 0 : 1).ThenByDescending(n => n.UpdatedAtUtc)
            .Take(take)
            .Select(n => new { Notice = n, n.ShareWeek!.House, n.ShareWeek.WeekNumber, n.ShareWeek.Share!.SearchCode })
            .ToListAsync(ct);
        return rows.Select(r => new InboxRow(r.Notice, r.House, r.WeekNumber, r.SearchCode)).ToList();
    }

    /// <summary>Ticks answers off as seen, or back to unseen. Staff only.</summary>
    public async Task SetSeenAsync(AppDbContext db, IReadOnlyCollection<int> noticeIds, bool seen, string by, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Only staff can tick off arrivals.");
        var ids = noticeIds.ToList();
        var notices = await db.ArrivalNotices.Where(n => ids.Contains(n.Id)).ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var n in notices)
        {
            if (seen && n.SeenAtUtc is not null) continue;
            n.SeenAtUtc = seen ? now : null;
            n.SeenBy = seen ? Clean(by, 256) : null;
        }
        await db.SaveChangesAsync(ct);
    }

    private static string? Clean(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        return s.Length > max ? s[..max] : s;
    }
}

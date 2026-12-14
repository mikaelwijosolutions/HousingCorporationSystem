using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>A house-week that can be rented, as the public page shows it. No owner data.</summary>
public sealed record AvailableWeek(int ShareWeekId, int Year, int House, int WeekNumber, DateOnly Start, DateOnly End,
                                   bool AssociationWeek)
{
    public string Key => $"{ShareWeekId}:{Year}";
}

/// <summary>What the public form (Hyr en vecka) sends.</summary>
public sealed class RentalApplication
{
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? PersonalNumber { get; set; }
    public string? StreetAddress { get; set; }
    public string? PostalAddress { get; set; }
    public string? Email { get; set; }
    public string? MobilePhone { get; set; }
    public string? Phone { get; set; }
    public int? Guests { get; set; }
    public string? Message { get; set; }
    public bool GdprAccepted { get; set; }

    /// <summary>The chosen weeks, as <see cref="AvailableWeek.Key"/>.</summary>
    public List<string> WeekKeys { get; set; } = [];
}

/// <summary>Result of a submitted application.</summary>
public sealed record RentalSubmitResult(int? RequestId, int? MemberId, bool LoginReady, IReadOnlyList<string> Errors)
{
    public bool Succeeded => Errors.Count == 0;
}

/// <summary>One request in the administrators' list.</summary>
public sealed record RentalRequestRow(RentalRequest Request, string MemberCode, bool MemberIsTemporary,
                                      List<RentalWeekRow> Weeks);

/// <summary>A week of a request, with what stands in the way of approving it.</summary>
public sealed record RentalWeekRow(RentalRequestWeek Week, int House, int WeekNumber, DateOnly Start, DateOnly End,
                                   bool AssociationWeek, string? Conflict);

/// <summary>Which owners' weeks the administrators' search covers.</summary>
public enum OfferSearchOwners { Association = 0, Members = 1, All = 2 }

/// <summary>Criteria for searching weeks to put out (Uthyrningsuppdrag, Mikael 2026-12-14).</summary>
public sealed record OfferSearch(DateOnly From, DateOnly To, int? House = null, string? Owner = null,
                                 OfferSearchOwners Owners = OfferSearchOwners.Association);

/// <summary>
/// A house-week found by <see cref="RentalService.SearchWeeksAsync"/>. <see cref="Blocked"/> says why it can't be put out
/// (already out, rented, arrival registered); null when it can.
/// </summary>
public sealed record OfferCandidate(int ShareWeekId, int Year, int House, int WeekNumber, DateOnly Start, DateOnly End,
                                    bool AssociationWeek, string Owners, int? OwnerMemberId, string? Blocked)
{
    public string Key => $"{ShareWeekId}:{Year}";
    public bool CanOffer => Blocked is null;
}

/// <summary>An owner's open or rented offer, for the administrators.</summary>
public sealed record RentalOfferRow(RentalOffer Offer, int House, int WeekNumber, DateOnly Start, DateOnly End);

/// <summary>
/// Uthyrning: the association's own weeks (category 22) and the weeks owners have put out for rental
/// (uthyrningsuppdrag) can be requested on a public page without logging in. An administrator approves
/// or declines each request; an approved week shows on the renter's Mina sidor, where they send the
/// arrival notice and check out like an owner.
/// </summary>
public static class RentalService
{
    /// <summary>How far ahead the public page shows weeks.</summary>
    public const int HorizonDays = 400;

    /// <summary>Most weeks in one request.</summary>
    public const int MaxWeeksPerRequest = 8;

    /// <summary>Most requests waiting for a decision for the same person (personnummer or e-mail).</summary>
    public const int MaxPendingPerPerson = 3;

    /// <summary>Most new requests from the public page per hour, all together: a brake on misuse of the open form.</summary>
    public const int MaxRequestsPerHour = 40;

    /// <summary>Version of the personal data text the person accepts; stored on each request.</summary>
    public const string GdprVersion = "2026-12";

    /// <summary>
    /// Weeks that can be requested: only open offers (uthyrningsuppdrag), from owners or for the association's own
    /// weeks, from tomorrow and
    /// <see cref="HorizonDays"/> ahead, minus weeks already rented out or where someone has said they are coming.
    /// Needs a staff context; returns nothing about owners.
    /// </summary>
    public static async Task<List<AvailableWeek>> GetAvailableAsync(AppDbContext db, DateOnly today, CancellationToken ct = default)
    {
        RequireStaff(db);
        var last = today.AddDays(HorizonDays);
        var (firstYear, _) = ArrivalService.WeekOf(today);
        var years = Enumerable.Range(firstYear, last.Year - firstYear + 2).ToList();

        // Only weeks that are explicitly put out for rental (Mikael, 2026-12-11), also the association's own.
        var associationShares = await AssociationShareIdsAsync(db, ct);
        var offers = await db.RentalOffers.AsNoTracking()
            .Where(o => o.Status == RentalOfferStatus.Open && years.Contains(o.Year))
            .Select(o => new { o.ShareWeekId, o.ShareId, o.Year, o.ShareWeek!.House, o.ShareWeek.WeekNumber })
            .ToListAsync(ct);
        var candidates = new List<AvailableWeek>();
        foreach (var o in offers)
            if (Occurs(o.Year, o.WeekNumber, today, last) is { } d
                && !candidates.Any(c => c.ShareWeekId == o.ShareWeekId && c.Year == o.Year))
                candidates.Add(new AvailableWeek(o.ShareWeekId, o.Year, o.House, o.WeekNumber, d.Start, d.End,
                                                 associationShares.Contains(o.ShareId)));

        var taken = await TakenAsync(db, years, ct);
        return candidates
            .Where(c => !taken.Contains((c.ShareWeekId, c.Year)))
            .OrderBy(c => c.Start).ThenBy(c => c.House)
            .ToList();
    }

    /// <summary>Whether someone has rented the house-week that year (true or false only; any context).</summary>
    public static Task<bool> IsRentedAsync(AppDbContext db, int shareWeekId, int year, CancellationToken ct = default) =>
        db.RentalRequestWeeks.IgnoreQueryFilters()
            .AnyAsync(r => r.ShareWeekId == shareWeekId && r.Year == year && r.Status == RentalWeekStatus.Approved, ct);

    /// <summary>
    /// Saves an application from the public page. The person is matched on personnummer: an existing member gets
    /// the request (their register data is left as it is), otherwise a temporary member is created. A login may
    /// only be made from the form when the person is new or gave the e-mail the register already has, so nobody
    /// can reach a member's data by typing their personnummer. Needs a staff context.
    /// </summary>
    public static async Task<RentalSubmitResult> SubmitAsync(AppDbContext db, IFieldProtector protector, RentalApplication a,
                                                             DateOnly today, CancellationToken ct = default)
    {
        RequireStaff(db);
        var errors = new List<string>();
        Required(errors, "förnamn", a.FirstName);
        Required(errors, "efternamn", a.LastName);
        Required(errors, "personnummer", a.PersonalNumber);
        Required(errors, "gatuadress", a.StreetAddress);
        Required(errors, "postnummer och ort", a.PostalAddress);
        Required(errors, "e-post", a.Email);
        Required(errors, "mobilnummer", a.MobilePhone);
        Max(errors, "Förnamn", a.FirstName, 60);
        Max(errors, "Efternamn", a.LastName, 60);
        Max(errors, "Gatuadress", a.StreetAddress, 60);
        Max(errors, "Postnummer och ort", a.PostalAddress, 60);
        Max(errors, "E-post", a.Email, 100);
        Max(errors, "Mobil", a.MobilePhone, 30);
        Max(errors, "Telefon", a.Phone, 30);
        Max(errors, "Meddelande", a.Message, 1000);
        var email = Clean(a.Email);
        if (email is not null && !(System.Net.Mail.MailAddress.TryCreate(email, out var parsed) && parsed.Address == email))
            errors.Add("E-postadressen är inte giltig.");
        if (Clean(a.MobilePhone) is { } mobile && mobile.Count(char.IsAsciiDigit) < 7)
            errors.Add("Mobilnumret är inte giltigt.");
        var pn = Clean(a.PersonalNumber);
        var lookup = pn is null ? null : protector.PersonalNumberLookup(pn);
        if (pn is not null && lookup is null) errors.Add("Personnumret ska ha 10 eller 12 siffror, t.ex. 680202-0575.");
        if (a.Guests is < 1 or > 30) errors.Add("Antal personer ska vara 1–30.");
        if (!a.GdprAccepted) errors.Add("Du behöver godkänna hur vi behandlar dina personuppgifter.");

        var keys = a.WeekKeys.Distinct().ToList();
        if (keys.Count == 0) errors.Add("Välj minst en vecka.");
        if (keys.Count > MaxWeeksPerRequest) errors.Add($"Välj högst {MaxWeeksPerRequest} veckor i samma anmälan.");
        if (errors.Count > 0) return Fail(errors);

        var available = (await GetAvailableAsync(db, today, ct)).ToDictionary(w => w.Key);
        var chosen = new List<AvailableWeek>();
        foreach (var k in keys)
            if (available.TryGetValue(k, out var w)) chosen.Add(w);
            else errors.Add("En av veckorna går inte längre att hyra. Ladda om sidan och välj igen.");
        if (errors.Count > 0) return Fail(errors.Distinct().ToList());

        var now = DateTime.UtcNow;
        if (await db.RentalRequests.CountAsync(r => r.CreatedAtUtc > now.AddHours(-1), ct) >= MaxRequestsPerHour)
            return Fail(["Just nu kommer det in väldigt många anmälningar. Försök igen om en stund."]);

        // Existing member with the personnummer: active first, otherwise a former member.
        var existing = await db.Members.IgnoreQueryFilters()
            .Where(m => m.PersonalNumberLookup == lookup)
            .OrderBy(m => m.Status).ThenBy(m => m.Id)
            .FirstOrDefaultAsync(ct);

        var pendingForPerson = await db.RentalRequests.CountAsync(r => r.Status == RentalRequestStatus.Pending
            && (r.Email == email || (existing != null && r.MemberId == existing.Id)), ct);
        if (pendingForPerson >= MaxPendingPerPerson)
            return Fail([$"Du har redan {pendingForPerson} anmälningar som väntar på besked. Vänta på svar innan du skickar fler."]);

        Member member;
        var created = false;
        var loginReady = true;
        string? remark = null;
        if (existing is not null)
        {
            member = existing;
            var hasLogin = await db.Users.AnyAsync(u => u.MemberId == member.Id, ct);
            if (!string.Equals(member.Email?.Trim(), email, StringComparison.OrdinalIgnoreCase))
            {
                loginReady = hasLogin;
                remark = hasLogin
                    ? "E-postadressen skiljer sig från registret. Personen har redan en inloggning."
                    : "E-postadressen skiljer sig från registret, så ingen inloggning skapades från formuläret. "
                      + "Personen kan logga in med BankID, eller bjud in från medlemssidan när uppgifterna är kontrollerade.";
            }
        }
        else
        {
            member = new Member
            {
                MemberCode = await CoOwners.NewMemberCodeAsync(db, a.FirstName, a.LastName, ct),
                FirstName = a.FirstName.Trim(),
                LastName = a.LastName.Trim(),
                PersonalNumberEncrypted = protector.Encrypt(pn),
                PersonalNumberLookup = lookup,
                StreetAddress = Clean(a.StreetAddress),
                PostalAddress = Clean(a.PostalAddress),
                Email = email,
                MobilePhone = Clean(a.MobilePhone),
                Phone = Clean(a.Phone),
                Status = MemberStatus.Active,
                IsTemporary = true,
            };
            db.Members.Add(member);
            await db.SaveChangesAsync(ct);
            created = true;
        }

        var offerIds = await db.RentalOffers
            .Where(o => o.Status == RentalOfferStatus.Open)
            .Select(o => new { o.Id, o.ShareWeekId, o.Year })
            .ToListAsync(ct);
        var request = new RentalRequest
        {
            Member = member,
            CreatedMember = created,
            LoginReady = loginReady,
            Remark = remark,
            FirstName = a.FirstName.Trim(),
            LastName = a.LastName.Trim(),
            StreetAddress = Clean(a.StreetAddress),
            PostalAddress = Clean(a.PostalAddress),
            Email = email!,
            MobilePhone = Clean(a.MobilePhone)!,
            Phone = Clean(a.Phone),
            Guests = a.Guests,
            Message = Clean(a.Message),
            GdprAcceptedAtUtc = now,
            GdprVersion = GdprVersion,
            Status = RentalRequestStatus.Pending,
            CreatedAtUtc = now,
        };
        foreach (var w in chosen)
        {
            var sw = await db.ShareWeeks.AsNoTracking().SingleAsync(x => x.Id == w.ShareWeekId, ct);
            request.Weeks.Add(new RentalRequestWeek
            {
                MemberId = member.Id,
                ShareWeekId = w.ShareWeekId,
                ShareId = sw.ShareId,
                Year = w.Year,
                OfferId = offerIds.FirstOrDefault(o => o.ShareWeekId == w.ShareWeekId && o.Year == w.Year)?.Id,
                Status = RentalWeekStatus.Pending,
            });
        }
        db.RentalRequests.Add(request);
        await db.SaveChangesAsync(ct);
        return new(request.Id, member.Id, loginReady, []);
    }

    // ---- Administrators ----

    /// <summary>Requests waiting for a decision. Staff only.</summary>
    public static Task<int> CountPendingAsync(AppDbContext db, CancellationToken ct = default) =>
        db.Scope.IsStaff ? db.RentalRequests.CountAsync(r => r.Status == RentalRequestStatus.Pending, ct) : Task.FromResult(0);

    /// <summary>The requests, waiting ones first and then newest first. Staff only.</summary>
    public static async Task<List<RentalRequestRow>> ListAsync(AppDbContext db, bool includeClosed, int? memberId = null,
                                                               CancellationToken ct = default)
    {
        RequireStaff(db);
        var q = db.RentalRequests.AsNoTracking().Include(r => r.Weeks).AsQueryable();
        if (!includeClosed) q = q.Where(r => r.Status == RentalRequestStatus.Pending);
        if (memberId is int mid) q = q.Where(r => r.MemberId == mid);
        var requests = await q.OrderBy(r => r.Status == RentalRequestStatus.Pending ? 0 : 1)
            .ThenByDescending(r => r.CreatedAtUtc).Take(500).ToListAsync(ct);
        if (requests.Count == 0) return [];

        var memberIds = requests.Select(r => r.MemberId).Distinct().ToList();
        var members = await db.Members.AsNoTracking().Where(m => memberIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => new { m.MemberCode, m.IsTemporary }, ct);
        var weekIds = requests.SelectMany(r => r.Weeks).Select(w => w.ShareWeekId).Distinct().ToList();
        var shareWeeks = await db.ShareWeeks.AsNoTracking().Where(w => weekIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, ct);
        var associationShares = await AssociationShareIdsAsync(db, ct);
        var years = requests.SelectMany(r => r.Weeks).Select(w => w.Year).Distinct().ToList();
        var approved = await db.RentalRequestWeeks.AsNoTracking()
            .Where(w => w.Status == RentalWeekStatus.Approved && weekIds.Contains(w.ShareWeekId) && years.Contains(w.Year))
            .Select(w => new { w.ShareWeekId, w.Year, w.RequestId })
            .ToListAsync(ct);
        var coming = await db.ArrivalNotices.AsNoTracking()
            .Where(n => n.Status == ArrivalStatus.Coming && weekIds.Contains(n.ShareWeekId) && years.Contains(n.Year))
            .Select(n => new { n.ShareWeekId, n.Year })
            .ToListAsync(ct);
        var offers = await db.RentalOffers.AsNoTracking()
            .Where(o => weekIds.Contains(o.ShareWeekId) && years.Contains(o.Year))
            .Select(o => new { o.Id, o.ShareWeekId, o.Year, o.Status })
            .ToListAsync(ct);

        return requests.Select(r =>
        {
            var m = members.GetValueOrDefault(r.MemberId);
            var rows = r.Weeks.OrderBy(w => w.Year).ThenBy(w => shareWeeks.GetValueOrDefault(w.ShareWeekId)?.WeekNumber).Select(w =>
            {
                var sw = shareWeeks.GetValueOrDefault(w.ShareWeekId);
                var weekNo = sw?.WeekNumber ?? 0;
                var (start, end) = weekNo is >= 1 and <= 53 ? ArrivalService.DatesOf(w.Year, weekNo) : default;
                var assoc = sw is not null && associationShares.Contains(sw.ShareId);
                string? conflict = null;
                if (w.Status == RentalWeekStatus.Pending)
                {
                    if (approved.Any(x => x.ShareWeekId == w.ShareWeekId && x.Year == w.Year && x.RequestId != r.Id))
                        conflict = "Redan uthyrd i ett annat ärende";
                    else if (coming.Any(x => x.ShareWeekId == w.ShareWeekId && x.Year == w.Year))
                        conflict = "Någon har anmält ankomst den veckan";
                    else if (!offers.Any(o => o.ShareWeekId == w.ShareWeekId && o.Year == w.Year && o.Status == RentalOfferStatus.Open))
                        conflict = "Veckan är inte längre utlagd för uthyrning";
                }
                return new RentalWeekRow(w, sw?.House ?? 0, weekNo, start, end, assoc, conflict);
            }).ToList();
            return new RentalRequestRow(r, m?.MemberCode ?? "?", m?.IsTemporary ?? false, rows);
        }).ToList();
    }

    /// <summary>
    /// Approves the chosen weeks of a pending request and declines the rest. Each approved week becomes a booking:
    /// it may not be rented to anyone else, the owner's offer is marked rented, and the renter sees it on Mina sidor.
    /// Returns the problems (in Swedish), and saves nothing if there are any. Staff only.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ApproveAsync(AppDbContext db, int requestId, IReadOnlyCollection<int> weekIds,
                                                                decimal? fee, string? note, string decidedBy, CancellationToken ct = default)
    {
        RequireStaff(db);
        var r = await db.RentalRequests.Include(x => x.Weeks).SingleOrDefaultAsync(x => x.Id == requestId, ct);
        if (r is null) return ["Ärendet finns inte."];
        if (r.Status != RentalRequestStatus.Pending) return ["Ärendet är redan avgjort."];
        var approve = r.Weeks.Where(w => weekIds.Contains(w.Id)).ToList();
        if (approve.Count == 0) return ["Välj minst en vecka att godkänna, eller avböj ärendet."];
        if (fee is < 0 or > 10_000_000) return ["Ange en giltig avgift."];
        if (note?.Trim().Length > 1000) return ["Meddelandet får vara högst 1000 tecken."];

        var errors = new List<string>();
        foreach (var w in approve)
        {
            var label = await LabelAsync(db, w, ct);
            if (await db.RentalRequestWeeks.AnyAsync(x => x.ShareWeekId == w.ShareWeekId && x.Year == w.Year
                                                          && x.Status == RentalWeekStatus.Approved && x.Id != w.Id, ct))
                errors.Add($"{label} är redan uthyrd i ett annat ärende.");
        }
        if (errors.Count > 0) return errors;

        var now = DateTime.UtcNow;
        foreach (var w in r.Weeks)
            w.Status = approve.Contains(w) ? RentalWeekStatus.Approved : RentalWeekStatus.Declined;
        foreach (var w in approve)
        {
            var offers = await db.RentalOffers.Where(o => o.ShareWeekId == w.ShareWeekId && o.Year == w.Year
                                                          && o.Status == RentalOfferStatus.Open).ToListAsync(ct);
            foreach (var o in offers)
            {
                o.Status = RentalOfferStatus.Rented;
                o.ClosedAtUtc = now;
                w.OfferId ??= o.Id;
            }
        }
        r.Status = RentalRequestStatus.Approved;
        r.Fee = fee;
        r.DecisionNote = Clean(note);
        r.DecidedAtUtc = now;
        r.DecidedBy = Cut(decidedBy, 256);
        await db.SaveChangesAsync(ct);
        return [];
    }

    /// <summary>Declines a pending request, with the explanation sent to the person. Staff only.</summary>
    public static async Task<IReadOnlyList<string>> DeclineAsync(AppDbContext db, int requestId, string? note, string decidedBy,
                                                                CancellationToken ct = default)
    {
        RequireStaff(db);
        var r = await db.RentalRequests.Include(x => x.Weeks).SingleOrDefaultAsync(x => x.Id == requestId, ct);
        if (r is null) return ["Ärendet finns inte."];
        if (r.Status != RentalRequestStatus.Pending) return ["Ärendet är redan avgjort."];
        if (note?.Trim().Length > 1000) return ["Meddelandet får vara högst 1000 tecken."];
        foreach (var w in r.Weeks) w.Status = RentalWeekStatus.Declined;
        r.Status = RentalRequestStatus.Declined;
        r.DecisionNote = Clean(note);
        r.DecidedAtUtc = DateTime.UtcNow;
        r.DecidedBy = Cut(decidedBy, 256);
        await db.SaveChangesAsync(ct);
        return [];
    }

    /// <summary>Marks the rent as paid (or not paid with null). Staff only.</summary>
    public static async Task SetPaidAsync(AppDbContext db, int requestId, DateOnly? paidOn, CancellationToken ct = default)
    {
        RequireStaff(db);
        var r = await db.RentalRequests.SingleOrDefaultAsync(x => x.Id == requestId, ct)
                ?? throw new InvalidOperationException("Ärendet finns inte.");
        r.PaidOn = paidOn;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Owners' open and rented offers from <paramref name="today"/> on. Staff only.</summary>
    public static async Task<List<RentalOfferRow>> ListOffersAsync(AppDbContext db, DateOnly today, CancellationToken ct = default)
    {
        RequireStaff(db);
        var (thisYear, _) = ArrivalService.WeekOf(today);
        var rows = await db.RentalOffers.AsNoTracking()
            .Where(o => o.Status != RentalOfferStatus.Withdrawn && o.Year >= thisYear)
            .Select(o => new { Offer = o, o.ShareWeek!.House, o.ShareWeek.WeekNumber })
            .ToListAsync(ct);
        return rows
            .Select(x =>
            {
                var (start, end) = ArrivalService.DatesOf(x.Offer.Year, x.WeekNumber);
                return new RentalOfferRow(x.Offer, x.House, x.WeekNumber, start, end);
            })
            .Where(x => x.End >= today)
            .OrderBy(x => x.Start).ThenBy(x => x.House)
            .ToList();
    }

    // ---- Owners: uthyrningsuppdrag ----

    /// <summary>
    /// Puts an owned week out for rental for one year. A member may do it for weeks of shares they own, before the
    /// week starts; staff for any week. Returns the offer id.
    /// </summary>
    /// <param name="forMemberId">Staff only: the owner the administrator puts the week out for, kept on the offer.</param>
    public static async Task<int> OfferAsync(AppDbContext db, int shareWeekId, int year, string? note, string offeredBy,
                                             DateOnly today, CancellationToken ct = default, int? forMemberId = null)
    {
        var sw = await db.ShareWeeks.SingleOrDefaultAsync(w => w.Id == shareWeekId, ct)
                 ?? throw new InvalidOperationException("Veckan finns inte.");
        if (sw.WeekNumber < 1 || sw.WeekNumber > ArrivalService.WeeksIn(year))
            throw new InvalidOperationException($"År {year} har ingen vecka {sw.WeekNumber}.");
        if (ArrivalService.DatesOf(year, sw.WeekNumber).Start <= today)
            throw new InvalidOperationException("Veckan har redan börjat.");
        int? memberId = db.Scope.IsStaff ? forMemberId : null;
        if (!db.Scope.IsStaff)
        {
            memberId = db.Scope.MemberId ?? throw new UnauthorizedAccessException("Inte inloggad som medlem.");
            if (!await db.Ownerships.AnyAsync(o => o.ShareId == sw.ShareId && o.Category != OwnerCategory.Excluded, ct))
                throw new UnauthorizedAccessException("Du äger inte den här veckan.");
        }
        if (await IsRentedAsync(db, shareWeekId, year, ct)) throw new InvalidOperationException("Veckan är redan uthyrd.");
        if (await db.RentalOffers.IgnoreQueryFilters().AnyAsync(o => o.ShareWeekId == shareWeekId && o.Year == year
                                                                     && o.Status == RentalOfferStatus.Open, ct))
            throw new InvalidOperationException("Veckan är redan utlagd för uthyrning.");
        if (Clean(note)?.Length > 500) throw new InvalidOperationException("Meddelandet får vara högst 500 tecken.");

        var offer = new RentalOffer
        {
            ShareWeekId = shareWeekId,
            ShareId = sw.ShareId,
            Year = year,
            OfferedByMemberId = memberId,
            OfferedBy = Cut(offeredBy, 130),
            Note = Clean(note),
            Status = RentalOfferStatus.Open,
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.RentalOffers.Add(offer);
        await db.SaveChangesAsync(ct);
        return offer.Id;
    }

    /// <summary>
    /// Puts all the association's own weeks (category 22) of a year out for rental, except those that have started,
    /// are already out, rented, or where someone has said they are coming. Staff only. Returns how many were added.
    /// </summary>
    public static Task<int> OfferAssociationWeeksAsync(AppDbContext db, int year, string offeredBy, DateOnly today,
                                                       CancellationToken ct = default) =>
        OfferAssociationWeeksAsync(db, YearStart(year), YearLastStart(year), offeredBy, today, ct);

    /// <summary>
    /// Same as the year version, for the weeks whose stay starts between <paramref name="from"/> and <paramref name="to"/>
    /// (both included), so the association can put out a week or a month at a time (Mikael, 2026-12-14).
    /// </summary>
    public static async Task<int> OfferAssociationWeeksAsync(AppDbContext db, DateOnly from, DateOnly to, string offeredBy,
                                                             DateOnly today, CancellationToken ct = default)
    {
        var weeks = await AssociationWeeksToOfferAsync(db, from, to, today, ct);
        var now = DateTime.UtcNow;
        foreach (var w in weeks)
        {
            db.RentalOffers.Add(new RentalOffer
            {
                ShareWeekId = w.Week.Id, ShareId = w.Week.ShareId, Year = w.Year, OfferedBy = Cut(offeredBy, 130),
                Note = "Föreningens vecka", Status = RentalOfferStatus.Open, CreatedAtUtc = now,
            });
        }
        await db.SaveChangesAsync(ct);
        return weeks.Count;
    }

    /// <summary>
    /// The association's house-weeks that <see cref="OfferAssociationWeeksAsync(AppDbContext, int, string, DateOnly, CancellationToken)"/>
    /// would put out for this year: not started, not already open, rented or with a registered arrival.
    /// </summary>
    public static async Task<List<ShareWeek>> AssociationWeeksToOfferAsync(AppDbContext db, int year, DateOnly today,
                                                                          CancellationToken ct = default) =>
        (await AssociationWeeksToOfferAsync(db, YearStart(year), YearLastStart(year), today, ct)).Select(x => x.Week).ToList();

    /// <summary>
    /// The association's house-weeks whose stay starts between <paramref name="from"/> and <paramref name="to"/> that can be
    /// put out: not started, not already open, rented or with a registered arrival. Shown to the administrator first.
    /// </summary>
    public static async Task<List<(ShareWeek Week, int Year, DateOnly Start)>> AssociationWeeksToOfferAsync(
        AppDbContext db, DateOnly from, DateOnly to, DateOnly today, CancellationToken ct = default)
    {
        RequireStaff(db);
        if (to < from) return [];
        var shares = await AssociationShareIdsAsync(db, ct);
        var weeks = await db.ShareWeeks.AsNoTracking().Where(w => shares.Contains(w.ShareId)).ToListAsync(ct);
        var years = Enumerable.Range(ArrivalService.WeekOf(from).Year, ArrivalService.WeekOf(to).Year - ArrivalService.WeekOf(from).Year + 1).ToList();
        var busy = await TakenAsync(db, years, ct);
        var open = (await db.RentalOffers.Where(o => years.Contains(o.Year) && o.Status == RentalOfferStatus.Open)
            .Select(o => new { o.ShareWeekId, o.Year }).ToListAsync(ct)).Select(o => (o.ShareWeekId, o.Year)).ToHashSet();
        var result = new List<(ShareWeek Week, int Year, DateOnly Start)>();
        foreach (var y in years)
            foreach (var w in weeks.Where(w => w.WeekNumber >= 1 && w.WeekNumber <= ArrivalService.WeeksIn(y)))
            {
                var start = ArrivalService.DatesOf(y, w.WeekNumber).Start;
                if (start < from || start > to || start <= today) continue;
                if (open.Contains((w.Id, y)) || busy.Contains((w.Id, y))) continue;
                result.Add((w, y, start));
            }
        return result.OrderBy(x => x.Start).ThenBy(x => x.Week.House).ToList();
    }

    /// <summary>Most rows a search returns.</summary>
    public const int MaxSearchRows = 3000;

    /// <summary>
    /// Searches house-weeks whose stay starts between From and To (and after today), optionally for one cabin and/or
    /// owners whose name or member number contains <see cref="OfferSearch.Owner"/>. Weeks that can't be put out are
    /// returned too, with the reason, so the administrator sees everything the search found. Städveckor (category 10)
    /// are left out. Staff only.
    /// </summary>
    public static async Task<List<OfferCandidate>> SearchWeeksAsync(AppDbContext db, OfferSearch q, DateOnly today,
                                                                    CancellationToken ct = default)
    {
        RequireStaff(db);
        var from = q.From > today ? q.From : today.AddDays(1);
        if (q.To < from) return [];
        var owners = await db.Ownerships.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.ShareId != null && o.Member!.Status == MemberStatus.Active)
            .Select(o => new { ShareId = o.ShareId!.Value, o.Category, o.MemberId, o.Member!.FirstName, o.Member.LastName, o.Member.MemberCode })
            .ToListAsync(ct);
        var byShare = owners.GroupBy(o => o.ShareId).ToDictionary(g => g.Key, g => g.ToList());
        var text = Clean(q.Owner)?.ToLowerInvariant();

        var query = db.ShareWeeks.AsNoTracking();
        if (q.House is int house) query = query.Where(w => w.House == house);
        var weeks = await query.ToListAsync(ct);

        var y1 = ArrivalService.WeekOf(from).Year;
        var y2 = ArrivalService.WeekOf(q.To).Year;
        var years = Enumerable.Range(y1, Math.Max(0, y2 - y1) + 1).ToList();
        var busy = await TakenAsync(db, years, ct);
        var open = (await db.RentalOffers.Where(o => years.Contains(o.Year) && o.Status == RentalOfferStatus.Open)
            .Select(o => new { o.ShareWeekId, o.Year }).ToListAsync(ct)).Select(o => (o.ShareWeekId, o.Year)).ToHashSet();

        var result = new List<OfferCandidate>();
        foreach (var w in weeks)
        {
            var own = byShare.GetValueOrDefault(w.ShareId) ?? [];
            if (own.Count == 0 || own.All(o => o.Category == OwnerCategory.Excluded)) continue;
            var association = own.Any(o => o.Category == OwnerCategory.Arrival);
            if (q.Owners == OfferSearchOwners.Association && !association) continue;
            if (q.Owners == OfferSearchOwners.Members && association) continue;
            var people = own.Where(o => o.Category != OwnerCategory.Excluded)
                .OrderBy(o => o.Category == OwnerCategory.Invoiced || o.Category == OwnerCategory.Arrival ? 0 : 1).ToList();
            if (text is not null && !people.Any(o => $"{o.FirstName} {o.LastName}".ToLowerInvariant().Contains(text)
                                                    || o.MemberCode.ToLowerInvariant().Contains(text))) continue;
            var names = string.Join(", ", people.Select(o => $"{o.FirstName} {o.LastName}".Trim()).Distinct());
            int? main = association ? null : people.FirstOrDefault(o => o.Category == OwnerCategory.Invoiced)?.MemberId
                                                ?? people.FirstOrDefault()?.MemberId;
            foreach (var y in years)
            {
                if (w.WeekNumber < 1 || w.WeekNumber > ArrivalService.WeeksIn(y)) continue;
                var (start, end) = ArrivalService.DatesOf(y, w.WeekNumber);
                if (start < from || start > q.To) continue;
                string? blocked = open.Contains((w.Id, y)) ? "Redan utlagd"
                    : busy.Contains((w.Id, y)) ? "Uthyrd eller anmäld ankomst" : null;
                result.Add(new OfferCandidate(w.Id, y, w.House, w.WeekNumber, start, end, association, names, main, blocked));
                if (result.Count >= MaxSearchRows) break;
            }
            if (result.Count >= MaxSearchRows) break;
        }
        return result.OrderBy(x => x.Start).ThenBy(x => x.House).ToList();
    }

    /// <summary>
    /// Puts the chosen weeks from <see cref="SearchWeeksAsync"/> out for rental. A member's week is kept on the offer
    /// as put out for its main owner. Weeks that have become taken since the search are skipped. Returns how many were added.
    /// </summary>
    public static async Task<int> OfferWeeksAsync(AppDbContext db, IEnumerable<OfferCandidate> weeks, string offeredBy,
                                                  DateOnly today, CancellationToken ct = default)
    {
        RequireStaff(db);
        var n = 0;
        foreach (var w in weeks.Where(w => w.CanOffer).DistinctBy(w => w.Key))
        {
            try
            {
                await OfferAsync(db, w.ShareWeekId, w.Year, w.AssociationWeek ? "Föreningens vecka" : "Utlagd av administratör",
                                 w.AssociationWeek ? offeredBy : $"{w.Owners.Split(", ")[0]} (via {offeredBy})",
                                 today, ct, forMemberId: w.OwnerMemberId);
                n++;
            }
            catch (InvalidOperationException)
            {
                db.ChangeTracker.Clear();
            }
        }
        return n;
    }

    private static DateOnly YearStart(int year) => ArrivalService.DatesOf(year, 1).Start;
    private static DateOnly YearLastStart(int year) => ArrivalService.DatesOf(year, ArrivalService.WeeksIn(year)).Start;

    // ---- When a share changes owner ----

    /// <summary>What happens to the share's rentals when it changes owner: open offers are removed, bookings stay.</summary>
    public sealed record TransferRentalInfo(List<string> OffersToRemove, List<string> BookingsKept);

    /// <summary>The share's open offers (removed on a transfer) and coming rentals (kept), for the confirmation. Staff only.</summary>
    public static async Task<TransferRentalInfo> ForTransferAsync(AppDbContext db, int shareId, DateOnly today, CancellationToken ct = default)
    {
        RequireStaff(db);
        var offers = await db.RentalOffers.AsNoTracking()
            .Where(o => o.ShareId == shareId && o.Status == RentalOfferStatus.Open)
            .Select(o => new { o.Year, o.ShareWeek!.House, o.ShareWeek.WeekNumber }).ToListAsync(ct);
        var bookings = await db.RentalRequestWeeks.AsNoTracking()
            .Where(w => w.ShareId == shareId && w.Status == RentalWeekStatus.Approved)
            .Select(w => new { w.Year, w.ShareWeek!.House, w.ShareWeek.WeekNumber, w.Request!.FirstName, w.Request.LastName })
            .ToListAsync(ct);
        string Label(int house, int week, int year) => $"stuga {house}, vecka {week} {year}";
        return new(
            offers.Where(o => ArrivalService.DatesOf(o.Year, o.WeekNumber).End >= today)
                  .OrderBy(o => o.Year).ThenBy(o => o.WeekNumber).Select(o => Label(o.House, o.WeekNumber, o.Year)).ToList(),
            bookings.Where(b => ArrivalService.DatesOf(b.Year, b.WeekNumber).End >= today)
                    .OrderBy(b => b.Year).ThenBy(b => b.WeekNumber)
                    .Select(b => $"{Label(b.House, b.WeekNumber, b.Year)}, uthyrd till {b.FirstName} {b.LastName}".Trim()).ToList());
    }

    /// <summary>
    /// Called by a transfer: the share's open offers were made by the old owner, so they are withdrawn (Mikael, 2026-12-14).
    /// Approved rentals stay; the association has promised the week to the renter. Returns the withdrawn weeks.
    /// </summary>
    public static async Task<List<string>> WithdrawOffersOnTransferAsync(AppDbContext db, int shareId, CancellationToken ct = default)
    {
        var offers = await db.RentalOffers.Include(o => o.ShareWeek)
            .Where(o => o.ShareId == shareId && o.Status == RentalOfferStatus.Open).ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var o in offers)
        {
            o.Status = RentalOfferStatus.Withdrawn;
            o.ClosedAtUtc = now;
        }
        return offers.OrderBy(o => o.Year).ThenBy(o => o.ShareWeek?.WeekNumber)
            .Select(o => $"vecka {o.ShareWeek?.WeekNumber} {o.Year}").ToList();
    }

    /// <summary>The house-week with this house and week number, for an administrator putting a week out by hand.</summary>
    public static async Task<int?> FindShareWeekAsync(AppDbContext db, int house, int week, CancellationToken ct = default) =>
        await db.ShareWeeks.AsNoTracking().Where(w => w.House == house && w.WeekNumber == week)
            .OrderBy(w => w.Id).Select(w => (int?)w.Id).FirstOrDefaultAsync(ct);

    /// <summary>Takes an open offer back. The owners of the share, or staff. A rented week can't be taken back here.</summary>
    public static async Task WithdrawOfferAsync(AppDbContext db, int offerId, CancellationToken ct = default)
    {
        // The filter limits a member to offers on shares they own.
        var offer = await db.RentalOffers.SingleOrDefaultAsync(o => o.Id == offerId, ct)
                    ?? throw new InvalidOperationException("Uthyrningsuppdraget finns inte.");
        if (offer.Status != RentalOfferStatus.Open)
            throw new InvalidOperationException("Veckan är redan uthyrd. Kontakta föreningen om du behöver den.");
        offer.Status = RentalOfferStatus.Withdrawn;
        offer.ClosedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    // ---- Helpers ----

    /// <summary>Shares owned by the association itself (category 22, BRFFS).</summary>
    private static async Task<List<int>> AssociationShareIdsAsync(AppDbContext db, CancellationToken ct) =>
        await db.Ownerships.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.Category == OwnerCategory.Arrival && o.ShareId != null)
            .Select(o => o.ShareId!.Value).Distinct().ToListAsync(ct);

    /// <summary>House-weeks already rented out, or where someone said they are coming.</summary>
    private static async Task<HashSet<(int, int)>> TakenAsync(AppDbContext db, List<int> years, CancellationToken ct)
    {
        var rented = await db.RentalRequestWeeks.AsNoTracking()
            .Where(w => w.Status == RentalWeekStatus.Approved && years.Contains(w.Year))
            .Select(w => new { w.ShareWeekId, w.Year }).ToListAsync(ct);
        var coming = await db.ArrivalNotices.AsNoTracking()
            .Where(n => n.Status == ArrivalStatus.Coming && years.Contains(n.Year))
            .Select(n => new { n.ShareWeekId, n.Year }).ToListAsync(ct);
        return rented.Select(x => (x.ShareWeekId, x.Year)).Concat(coming.Select(x => (x.ShareWeekId, x.Year))).ToHashSet();
    }

    /// <summary>The week's dates if it exists that year and starts after today and within the horizon.</summary>
    private static (DateOnly Start, DateOnly End)? Occurs(int year, int week, DateOnly today, DateOnly last)
    {
        if (week < 1 || week > ArrivalService.WeeksIn(year)) return null;
        var d = ArrivalService.DatesOf(year, week);
        return d.Start > today && d.Start <= last ? d : null;
    }

    private static async Task<string> LabelAsync(AppDbContext db, RentalRequestWeek w, CancellationToken ct)
    {
        var sw = await db.ShareWeeks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == w.ShareWeekId, ct);
        return sw is null ? "Veckan" : $"Stuga {sw.House} vecka {sw.WeekNumber} {w.Year}";
    }

    private static void RequireStaff(AppDbContext db)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Kräver administratör.");
    }

    private static RentalSubmitResult Fail(IReadOnlyList<string> errors) => new(null, null, false, errors);

    private static void Required(List<string> errors, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) errors.Add($"Ange {label}.");
    }

    private static void Max(List<string> errors, string label, string? value, int max)
    {
        if (value is not null && value.Trim().Length > max) errors.Add($"{label} får vara högst {max} tecken.");
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? Cut(string? s, int max) => s is { } v && v.Length > max ? v[..max] : s;
}

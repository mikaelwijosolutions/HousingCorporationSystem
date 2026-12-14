using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>A delägare as the huvudägare sees them on Mina sidor.</summary>
/// <param name="HasLogin">An e-mail login (invited) is linked to the delägare.</param>
/// <param name="CanUseBankId">The delägare has a personnummer, so they can log in with BankID without an invitation.</param>
public sealed record CoOwnerInfo(int MemberId, string Name, string? Email, bool HasLogin, bool CanUseBankId);

/// <summary>A share where the signed-in member is huvudägare, with its delägare and open requests.</summary>
public sealed record OwnedShare(int ShareId, string SearchCode, int House, List<int> Weeks, List<CoOwnerInfo> CoOwners,
                                List<CoOwnerChangeRequest> Requests);

/// <summary>A request as the administrators' list shows it.</summary>
public sealed record CoOwnerRequestRow(CoOwnerChangeRequest Request, string RequesterName, string RequesterCode, string SearchCode,
                                       string? CoOwnerName, string? ExistingMemberName);

/// <summary>Result of an approval: the delägare added (or removed), and the e-mail to invite, if any.</summary>
/// <param name="RemovedEmail">Remove: the address to tell the former delägare (their own, or their login's).</param>
public sealed record CoOwnerDecision(IReadOnlyList<string> Errors, int? MemberId = null, string? InviteEmail = null,
                                     string? RemovedEmail = null, string? RemovedName = null, string? ShareText = null)
{
    public bool Succeeded => Errors.Count == 0;
}

/// <summary>
/// A huvudägare (11) asks on Mina sidor to add or remove a delägare (12) on their share; Systemadmin or
/// Administratör approves or rejects it (Mikael, 2026-12-14). Every step goes to the share log.
/// </summary>
public static class CoOwnerChangeRequests
{
    /// <summary>The shares where the signed-in member is huvudägare, with delägare and the latest requests.</summary>
    public static async Task<List<OwnedShare>> MySharesAsync(AppDbContext db, int recentDays = 30, CancellationToken ct = default)
    {
        if (db.Scope.MemberId is not int me) return [];
        var shareIds = await MainOwnerSharesAsync(db, me, ct);
        if (shareIds.Count == 0) return [];
        // The member-scoped context only shows the member's own rows: read the share's other owners explicitly,
        // limited to the shares where the member is huvudägare (checked above).
        var shares = await db.Shares.IgnoreQueryFilters().AsNoTracking().Include(s => s.Weeks)
            .Where(s => shareIds.Contains(s.Id)).OrderBy(s => s.House).ThenBy(s => s.SearchCode).ToListAsync(ct);
        var coOwners = await db.Ownerships.IgnoreQueryFilters().AsNoTracking()
            .Where(o => o.ShareId != null && shareIds.Contains(o.ShareId.Value) && o.Category == OwnerCategory.CoOwner && o.MemberId != me)
            .Select(o => new { ShareId = o.ShareId!.Value, o.MemberId, o.Member!.FirstName, o.Member.LastName, o.Member.Email,
                               HasPn = o.Member.PersonalNumberLookup != null })
            .ToListAsync(ct);
        var ids = coOwners.Select(c => c.MemberId).Distinct().ToList();
        var withLogin = await db.Users.AsNoTracking()
            .Where(u => u.MemberId != null && ids.Contains(u.MemberId.Value) && (u.Email != null || u.PasswordHash != null))
            .Select(u => u.MemberId!.Value).ToListAsync(ct);
        var since = DateTime.UtcNow.AddDays(-recentDays);
        var requests = await db.CoOwnerChangeRequests.AsNoTracking()
            .Where(r => r.RequestedByMemberId == me && shareIds.Contains(r.ShareId)
                        && (r.Status == ChangeRequestStatus.Pending || r.DecidedAtUtc >= since))
            .OrderByDescending(r => r.RequestedAtUtc).ToListAsync(ct);
        return shares.Select(s => new OwnedShare(s.Id, s.SearchCode, s.House, s.Weeks.Select(w => w.WeekNumber).Order().ToList(),
                coOwners.Where(c => c.ShareId == s.Id)
                    .Select(c => new CoOwnerInfo(c.MemberId, $"{c.FirstName} {c.LastName}".Trim(), c.Email, withLogin.Contains(c.MemberId), c.HasPn))
                    .OrderBy(c => c.Name).ToList(),
                requests.Where(r => r.ShareId == s.Id).ToList()))
            .ToList();
    }

    /// <summary>Whether <paramref name="mainOwnerId"/> is huvudägare of a share where <paramref name="coOwnerId"/> is delägare.</summary>
    public static Task<bool> IsMainOwnerOfAsync(AppDbContext db, int mainOwnerId, int coOwnerId, CancellationToken ct = default) =>
        (from main in db.Ownerships.IgnoreQueryFilters()
         join co in db.Ownerships.IgnoreQueryFilters() on main.ShareId equals co.ShareId
         where main.MemberId == mainOwnerId && main.Category == OwnerCategory.Invoiced
               && co.MemberId == coOwnerId && co.Category == OwnerCategory.CoOwner && main.ShareId != null
         select co.Id).AnyAsync(ct);

    /// <summary>The huvudägare asks to add a new delägare. Returns errors in Swedish, or none.</summary>
    public static async Task<IReadOnlyList<string>> SubmitAddAsync(AppDbContext db, IFieldProtector protector, int shareId,
                                                                   CoOwnerRequest req, string requestedBy, CancellationToken ct = default)
    {
        var me = db.Scope.MemberId ?? throw new UnauthorizedAccessException("Inte inloggad som medlem.");
        if (!(await MainOwnerSharesAsync(db, me, ct)).Contains(shareId))
            return ["Bara huvudägaren kan lägga till delägare på andelen."];

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(req.FirstName) || string.IsNullOrWhiteSpace(req.LastName))
            errors.Add("Ange förnamn och efternamn.");
        Max(errors, "Förnamn", req.FirstName, 60);
        Max(errors, "Efternamn", req.LastName, 60);
        Max(errors, "Gatuadress", req.StreetAddress, 60);
        Max(errors, "Postnummer och ort", req.PostalAddress, 60);
        Max(errors, "E-post", req.Email, 100);
        Max(errors, "Mobil", req.MobilePhone, 30);
        if (Clean(req.Email) is { } email && !System.Net.Mail.MailAddress.TryCreate(email, out _))
            errors.Add("E-postadressen är inte giltig.");
        var pn = Clean(req.PersonalNumber);
        var lookup = pn is null ? null : protector.PersonalNumberLookup(pn);
        // Ownership is reported to Skatteverket (KU55) with personnummer, and it lets the delägare log in with BankID.
        if (pn is null) errors.Add("Ange delägarens personnummer.");
        else if (lookup is null) errors.Add("Personnumret ska ha 10 eller 12 siffror, t.ex. 680202-0575.");
        if (errors.Count > 0) return errors;

        var existing = await db.Members.IgnoreQueryFilters().Where(m => m.PersonalNumberLookup == lookup).Select(m => m.Id).FirstOrDefaultAsync(ct);
        if (existing == me) return ["Det är ditt eget personnummer."];
        if (existing != 0 && await db.Ownerships.IgnoreQueryFilters().AnyAsync(o => o.ShareId == shareId && o.MemberId == existing, ct))
            return ["Personen äger redan andelen."];
        if (await db.CoOwnerChangeRequests.AnyAsync(r => r.ShareId == shareId && r.Status == ChangeRequestStatus.Pending
                                                          && r.Kind == CoOwnerChangeKind.Add && r.PersonalNumberLookup == lookup, ct))
            return ["Du har redan skickat en begäran för den personen."];

        var r = new CoOwnerChangeRequest
        {
            Kind = CoOwnerChangeKind.Add,
            ShareId = shareId,
            RequestedByMemberId = me,
            FirstName = Clean(req.FirstName),
            LastName = Clean(req.LastName),
            PersonalNumberEncrypted = protector.Encrypt(pn),
            PersonalNumberLookup = lookup,
            StreetAddress = Clean(req.StreetAddress),
            PostalAddress = Clean(req.PostalAddress),
            Email = Clean(req.Email),
            MobilePhone = Clean(req.MobilePhone),
            Status = ChangeRequestStatus.Pending,
            RequestedAtUtc = DateTime.UtcNow,
            RequestedBy = Cut(requestedBy, 130),
        };
        db.CoOwnerChangeRequests.Add(r);
        await db.SaveChangesAsync(ct);
        await ShareLog.AddAsync(db, new ShareActor(requestedBy, false), shareId, "coowner.requested",
            $"Huvudägaren begärde att {r.FullName} läggs till som delägare", me, ct: ct);
        await db.SaveChangesAsync(ct);
        return [];
    }

    /// <summary>The huvudägare asks to take a delägare off the share.</summary>
    public static async Task<IReadOnlyList<string>> SubmitRemoveAsync(AppDbContext db, int shareId, int coOwnerMemberId, string requestedBy,
                                                                      CancellationToken ct = default)
    {
        var me = db.Scope.MemberId ?? throw new UnauthorizedAccessException("Inte inloggad som medlem.");
        if (!(await MainOwnerSharesAsync(db, me, ct)).Contains(shareId))
            return ["Bara huvudägaren kan ta bort delägare från andelen."];
        var name = await db.Ownerships.IgnoreQueryFilters()
            .Where(o => o.ShareId == shareId && o.MemberId == coOwnerMemberId && o.Category == OwnerCategory.CoOwner)
            .Select(o => (o.Member!.FirstName + " " + o.Member.LastName).Trim()).FirstOrDefaultAsync(ct);
        if (name is null) return ["Personen är inte delägare på andelen."];
        if (await db.CoOwnerChangeRequests.AnyAsync(r => r.ShareId == shareId && r.Status == ChangeRequestStatus.Pending
                                                          && r.Kind == CoOwnerChangeKind.Remove && r.CoOwnerMemberId == coOwnerMemberId, ct))
            return ["Du har redan begärt att personen tas bort."];
        var parts = name.Split(' ', 2);
        db.CoOwnerChangeRequests.Add(new CoOwnerChangeRequest
        {
            Kind = CoOwnerChangeKind.Remove,
            ShareId = shareId,
            RequestedByMemberId = me,
            CoOwnerMemberId = coOwnerMemberId,
            FirstName = Cut(parts[0], 60),
            LastName = parts.Length > 1 ? Cut(parts[1], 60) : null,
            Status = ChangeRequestStatus.Pending,
            RequestedAtUtc = DateTime.UtcNow,
            RequestedBy = Cut(requestedBy, 130),
        });
        await db.SaveChangesAsync(ct);
        await ShareLog.AddAsync(db, new ShareActor(requestedBy, false), shareId, "coowner.removal-requested",
            $"Huvudägaren begärde att {name} tas bort som delägare", coOwnerMemberId, ct: ct);
        await db.SaveChangesAsync(ct);
        return [];
    }

    /// <summary>The huvudägare takes back a pending request.</summary>
    public static async Task<IReadOnlyList<string>> WithdrawAsync(AppDbContext db, int requestId, string requestedBy, CancellationToken ct = default)
    {
        var me = db.Scope.MemberId ?? throw new UnauthorizedAccessException("Inte inloggad som medlem.");
        var r = await db.CoOwnerChangeRequests.SingleOrDefaultAsync(x => x.Id == requestId && x.RequestedByMemberId == me, ct);
        if (r is null) return ["Begäran finns inte."];
        if (r.Status != ChangeRequestStatus.Pending) return ["Begäran är redan hanterad."];
        db.CoOwnerChangeRequests.Remove(r);
        await ShareLog.AddAsync(db, new ShareActor(requestedBy, false), r.ShareId, "coowner.request-withdrawn",
            $"Huvudägaren återkallade begäran om att {(r.Kind == CoOwnerChangeKind.Add ? "lägga till" : "ta bort")} {r.FullName}",
            r.CoOwnerMemberId, ct: ct);
        await db.SaveChangesAsync(ct);
        return [];
    }

    public static async Task<int> CountPendingAsync(AppDbContext db, CancellationToken ct = default) =>
        db.Scope.IsStaff ? await db.CoOwnerChangeRequests.CountAsync(r => r.Status == ChangeRequestStatus.Pending, ct) : 0;

    /// <summary>Pending requests, oldest first, then (if asked) the latest decided ones. Staff only.</summary>
    public static async Task<List<CoOwnerRequestRow>> ListAsync(AppDbContext db, bool includeDecided, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Bara administratörer ser begäranden om delägare.");
        var q = db.CoOwnerChangeRequests.AsNoTracking().Include(r => r.RequestedByMember).Include(r => r.Share);
        var pending = await q.Where(r => r.Status == ChangeRequestStatus.Pending).OrderBy(r => r.RequestedAtUtc).ToListAsync(ct);
        var decided = includeDecided
            ? await q.Where(r => r.Status != ChangeRequestStatus.Pending).OrderByDescending(r => r.DecidedAtUtc).Take(200).ToListAsync(ct)
            : [];
        var all = pending.Concat(decided).ToList();
        var lookups = all.Where(r => r.Kind == CoOwnerChangeKind.Add && r.PersonalNumberLookup != null).Select(r => r.PersonalNumberLookup!).ToList();
        var existing = await db.Members.IgnoreQueryFilters().AsNoTracking().Where(m => lookups.Contains(m.PersonalNumberLookup!))
            .Select(m => new { m.PersonalNumberLookup, Name = (m.FirstName + " " + m.LastName).Trim(), m.MemberCode }).ToListAsync(ct);
        var memberIds = all.Where(r => r.CoOwnerMemberId != null).Select(r => r.CoOwnerMemberId!.Value).ToList();
        var names = await db.Members.IgnoreQueryFilters().AsNoTracking().Where(m => memberIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => (m.FirstName + " " + m.LastName).Trim(), ct);
        return all.Select(r => new CoOwnerRequestRow(r, r.RequestedByMember?.FullName ?? "?", r.RequestedByMember?.MemberCode ?? "",
                r.Share?.SearchCode ?? "",
                r.CoOwnerMemberId is int cid ? names.GetValueOrDefault(cid) : null,
                r.Status == ChangeRequestStatus.Pending && existing.FirstOrDefault(e => e.PersonalNumberLookup == r.PersonalNumberLookup) is { } ex
                    ? $"{ex.Name} ({ex.MemberCode})" : null))
            .ToList();
    }

    /// <summary>
    /// Carries out the request. Add: the person becomes delägare (12), as an existing member when the personnummer
    /// is already registered, else as a new member; the e-mail to invite is returned when they have no login yet.
    /// Remove: the delägare leaves the share. Staff only.
    /// </summary>
    public static async Task<CoOwnerDecision> ApproveAsync(AppDbContext db, IFieldProtector protector, int requestId, string decidedBy,
                                                           CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Bara administratörer kan godkänna.");
        var r = await db.CoOwnerChangeRequests.SingleOrDefaultAsync(x => x.Id == requestId, ct);
        if (r is null) return new(["Begäran finns inte."]);
        if (r.Status != ChangeRequestStatus.Pending) return new(["Begäran är redan hanterad."]);
        if (!(await MainOwnerSharesAsync(db, r.RequestedByMemberId, ct)).Contains(r.ShareId))
            return new(["Den som skickade begäran är inte längre huvudägare på andelen. Avvisa den."]);
        var actor = new ShareActor($"{decidedBy} (begärt av {r.RequestedBy})", true);

        int? memberId;
        string? invite = null, removedEmail = null, removedName = null, shareText = null;
        if (r.Kind == CoOwnerChangeKind.Add)
        {
            var existing = r.PersonalNumberLookup is null ? null
                : await db.Members.IgnoreQueryFilters().FirstOrDefaultAsync(m => m.PersonalNumberLookup == r.PersonalNumberLookup, ct);
            var req = existing is not null
                ? new CoOwnerRequest { ExistingMemberId = existing.Id }
                : new CoOwnerRequest
                {
                    FirstName = r.FirstName ?? "", LastName = r.LastName ?? "", PersonalNumber = protector.Decrypt(r.PersonalNumberEncrypted),
                    StreetAddress = r.StreetAddress, PostalAddress = r.PostalAddress, Email = r.Email, MobilePhone = r.MobilePhone,
                };
            var added = await CoOwners.AddAsync(db, protector, r.ShareId, req, actor, ct);
            if (!added.Succeeded) return new(added.Errors);
            memberId = added.MemberId;
            if (existing is not null && existing.Email is null && r.Email is not null) existing.Email = r.Email;
            var email = existing?.Email ?? r.Email;
            var hasLogin = await db.Users.AnyAsync(u => u.MemberId == memberId && (u.Email != null || u.PasswordHash != null), ct);
            if (email is not null && !hasLogin) invite = email;
        }
        else
        {
            if (r.CoOwnerMemberId is not int cid) return new(["Begäran saknar delägare."]);
            var removed = await db.Members.IgnoreQueryFilters().Where(m => m.Id == cid)
                .Select(m => new { m.Email, Name = (m.FirstName + " " + m.LastName).Trim() }).SingleOrDefaultAsync(ct);
            removedName = removed?.Name;
            removedEmail = removed?.Email
                ?? await db.Users.Where(u => u.MemberId == cid && u.Email != null).Select(u => u.Email).FirstOrDefaultAsync(ct);
            var share = await db.Shares.IgnoreQueryFilters().AsNoTracking().Include(s => s.Weeks).SingleOrDefaultAsync(s => s.Id == r.ShareId, ct);
            shareText = share is null ? null
                : $"stuga {share.House}, vecka {string.Join(", ", share.Weeks.Select(w => w.WeekNumber).Order())}";
            var errors = await CoOwners.RemoveAsync(db, r.ShareId, cid, actor, ct);
            if (errors.Count > 0) return new(errors);
            memberId = cid;
        }

        r.CoOwnerMemberId = memberId;
        r.Status = ChangeRequestStatus.Applied;
        r.DecidedAtUtc = DateTime.UtcNow;
        r.DecidedBy = Cut(decidedBy, 256);
        // The personnummer is now on the member (or was already); the request doesn't need its copy.
        r.PersonalNumberEncrypted = null;
        await db.SaveChangesAsync(ct);
        return new([], memberId, invite, removedEmail, removedName, shareText);
    }

    /// <summary>Turns the request down; the huvudägare sees the reason on Mina sidor. Staff only.</summary>
    public static async Task<IReadOnlyList<string>> RejectAsync(AppDbContext db, int requestId, string? note, string decidedBy,
                                                                CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Bara administratörer kan avvisa.");
        var r = await db.CoOwnerChangeRequests.SingleOrDefaultAsync(x => x.Id == requestId, ct);
        if (r is null) return ["Begäran finns inte."];
        if (r.Status != ChangeRequestStatus.Pending) return ["Begäran är redan hanterad."];
        r.Status = ChangeRequestStatus.Rejected;
        r.DecidedAtUtc = DateTime.UtcNow;
        r.DecidedBy = Cut(decidedBy, 256);
        r.DecisionNote = Cut(Clean(note), 500);
        r.PersonalNumberEncrypted = null;
        await ShareLog.AddAsync(db, new ShareActor(decidedBy, true), r.ShareId, "coowner.request-rejected",
            $"Avvisade begäran om att {(r.Kind == CoOwnerChangeKind.Add ? "lägga till" : "ta bort")} {r.FullName} som delägare"
            + (r.DecisionNote is null ? "" : $": {r.DecisionNote}"), r.CoOwnerMemberId, ct: ct);
        await db.SaveChangesAsync(ct);
        return [];
    }

    private static Task<List<int>> MainOwnerSharesAsync(AppDbContext db, int memberId, CancellationToken ct) =>
        db.Ownerships.IgnoreQueryFilters()
            .Where(o => o.MemberId == memberId && o.Category == OwnerCategory.Invoiced && o.ShareId != null)
            .Select(o => o.ShareId!.Value).Distinct().ToListAsync(ct);

    private static void Max(List<string> errors, string label, string? v, int max)
    {
        if (v is not null && v.Trim().Length > max) errors.Add($"{label} får vara högst {max} tecken.");
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}

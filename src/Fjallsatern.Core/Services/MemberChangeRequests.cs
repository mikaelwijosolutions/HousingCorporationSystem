using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>The name and contact details a member can change themselves on Mina sidor (not c/o: Mikael, 2026-12-11).</summary>
public sealed record ContactDetails(string? FirstName, string? LastName, string? StreetAddress, string? PostalAddress,
                                    string? Email, string? Phone, string? MobilePhone)
{
    public static ContactDetails Of(Member m) =>
        new ContactDetails(m.FirstName, m.LastName, m.StreetAddress, m.PostalAddress, m.Email, m.Phone, m.MobilePhone).Cleaned();
    public static ContactDetails Of(MemberChangeRequest r) =>
        new(r.FirstName, r.LastName, r.StreetAddress, r.PostalAddress, r.Email, r.Phone, r.MobilePhone);

    /// <summary>Trimmed, with empty values as null.</summary>
    public ContactDetails Cleaned() =>
        new(C(FirstName), C(LastName), C(StreetAddress), C(PostalAddress), C(Email), C(Phone), C(MobilePhone));

    /// <summary>Each field with its Swedish label, in form order.</summary>
    public IEnumerable<(string Label, string? Value)> Fields()
    {
        yield return ("Förnamn", FirstName);
        yield return ("Efternamn", LastName);
        yield return ("Gatuadress", StreetAddress);
        yield return ("Postnummer och ort", PostalAddress);
        yield return ("E-post", Email);
        yield return ("Telefon", Phone);
        yield return ("Mobil", MobilePhone);
    }

    /// <summary>The fields that differ: label, from, to.</summary>
    public static List<(string Label, string? From, string? To)> Diff(ContactDetails from, ContactDetails to) =>
        from.Fields().Zip(to.Fields(), (a, b) => (a.Label, From: a.Value, To: b.Value))
            .Where(x => !string.Equals(x.From, x.To, StringComparison.Ordinal)).ToList();

    private static string? C(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>A change request as the administrators' list shows it.</summary>
public sealed record ChangeRequestRow(MemberChangeRequest Request, string MemberName, string MemberCode, ContactDetails Current);

/// <summary>
/// Moderated changes of members' own contact details: the member sends a request, Systemadmin or Administratör
/// applies or rejects it. Every step goes to the member change log.
/// </summary>
public static class MemberChangeRequests
{
    public const string LogField = "Ändringsförfrågan";

    /// <summary>
    /// Sends (or replaces) the signed-in member's pending request. Returns errors in Swedish, or none.
    /// Uses the member-scoped context, so a member can only ask for changes to their own details.
    /// </summary>
    public static async Task<IReadOnlyList<string>> SubmitAsync(AppDbContext db, ContactDetails wanted, string requestedBy,
                                                                CancellationToken ct = default)
    {
        var memberId = db.Scope.MemberId ?? throw new UnauthorizedAccessException("Inte inloggad som medlem.");
        var member = await db.Members.SingleOrDefaultAsync(m => m.Id == memberId, ct)
                     ?? throw new UnauthorizedAccessException("Medlemmen finns inte.");
        wanted = wanted.Cleaned();
        var errors = Validate(wanted);
        if (errors.Count > 0) return errors;

        var pending = await db.MemberChangeRequests
            .SingleOrDefaultAsync(r => r.MemberId == memberId && r.Status == ChangeRequestStatus.Pending, ct);
        var diff = ContactDetails.Diff(ContactDetails.Of(member), wanted);
        if (diff.Count == 0)
        {
            if (pending is null) return ["Du har inte ändrat något."];
            // Back to the current values: the request is no longer needed.
            db.MemberChangeRequests.Remove(pending);
            Log(db, member, null, "Återkallad av medlemmen", requestedBy);
            await db.SaveChangesAsync(ct);
            return [];
        }

        if (pending is null)
        {
            pending = new MemberChangeRequest { MemberId = memberId, Status = ChangeRequestStatus.Pending };
            db.MemberChangeRequests.Add(pending);
        }
        Copy(wanted, pending);
        pending.RequestedAtUtc = DateTime.UtcNow;
        pending.RequestedBy = Cut(requestedBy, 130);
        Log(db, member, null, "Skickad: " + Describe(diff), requestedBy);
        await db.SaveChangesAsync(ct);
        return [];
    }

    /// <summary>The member's own latest request (pending, or decided in the last <paramref name="recentDays"/> days).</summary>
    public static async Task<MemberChangeRequest?> LatestOwnAsync(AppDbContext db, int recentDays = 14, CancellationToken ct = default)
    {
        if (db.Scope.MemberId is not int memberId) return null;
        var since = DateTime.UtcNow.AddDays(-recentDays);
        return await db.MemberChangeRequests.AsNoTracking()
            .Where(r => r.MemberId == memberId && (r.Status == ChangeRequestStatus.Pending || r.DecidedAtUtc >= since))
            .OrderBy(r => r.Status == ChangeRequestStatus.Pending ? 0 : 1).ThenByDescending(r => r.DecidedAtUtc)
            .FirstOrDefaultAsync(ct);
    }

    public static async Task<int> CountPendingAsync(AppDbContext db, CancellationToken ct = default) =>
        db.Scope.IsStaff ? await db.MemberChangeRequests.CountAsync(r => r.Status == ChangeRequestStatus.Pending, ct) : 0;

    /// <summary>Pending requests, oldest first, then (if asked) the latest decided ones. Staff only.</summary>
    public static async Task<List<ChangeRequestRow>> ListAsync(AppDbContext db, bool includeDecided, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Bara administratörer ser ändringsförfrågningar.");
        var q = db.MemberChangeRequests.AsNoTracking().Include(r => r.Member).AsQueryable();
        var pending = await q.Where(r => r.Status == ChangeRequestStatus.Pending).OrderBy(r => r.RequestedAtUtc).ToListAsync(ct);
        var decided = includeDecided
            ? await q.Where(r => r.Status != ChangeRequestStatus.Pending).OrderByDescending(r => r.DecidedAtUtc).Take(200).ToListAsync(ct)
            : new List<MemberChangeRequest>();
        return pending.Concat(decided)
            .Where(r => r.Member is not null)
            .Select(r => new ChangeRequestRow(r, r.Member!.FullName, r.Member.MemberCode, ContactDetails.Of(r.Member)))
            .ToList();
    }

    /// <summary>Writes the requested values to the member. Staff only. Returns errors, or none.</summary>
    public static async Task<IReadOnlyList<string>> ApplyAsync(AppDbContext db, int requestId, string decidedBy, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Bara administratörer kan genomföra ändringar.");
        var r = await db.MemberChangeRequests.Include(x => x.Member).SingleOrDefaultAsync(x => x.Id == requestId, ct);
        if (r?.Member is not { } member) return ["Förfrågan finns inte."];
        if (r.Status != ChangeRequestStatus.Pending) return ["Förfrågan är redan hanterad."];
        var wanted = ContactDetails.Of(r);
        if (Validate(wanted) is { Count: > 0 } errors) return errors;

        // The member's fields change here, so the change log gets one row per field (old → new) automatically.
        member.FirstName = wanted.FirstName ?? "";
        member.LastName = wanted.LastName ?? "";
        member.StreetAddress = wanted.StreetAddress;
        member.PostalAddress = wanted.PostalAddress;
        member.Email = wanted.Email;
        member.Phone = wanted.Phone;
        member.MobilePhone = wanted.MobilePhone;
        r.Status = ChangeRequestStatus.Applied;
        r.DecidedAtUtc = DateTime.UtcNow;
        r.DecidedBy = Cut(decidedBy, 256);
        Log(db, member, null, $"Genomförd (begärd av {r.RequestedBy})", decidedBy);
        await db.SaveChangesAsync(ct);
        return [];
    }

    /// <summary>Turns the request down; the member sees the reason on Mina sidor. Staff only.</summary>
    public static async Task<IReadOnlyList<string>> RejectAsync(AppDbContext db, int requestId, string? note, string decidedBy,
                                                                CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Bara administratörer kan avvisa ändringar.");
        var r = await db.MemberChangeRequests.Include(x => x.Member).SingleOrDefaultAsync(x => x.Id == requestId, ct);
        if (r?.Member is not { } member) return ["Förfrågan finns inte."];
        if (r.Status != ChangeRequestStatus.Pending) return ["Förfrågan är redan hanterad."];
        r.Status = ChangeRequestStatus.Rejected;
        r.DecidedAtUtc = DateTime.UtcNow;
        r.DecidedBy = Cut(decidedBy, 256);
        r.DecisionNote = Cut(string.IsNullOrWhiteSpace(note) ? null : note.Trim(), 500);
        Log(db, member, null, "Avvisad" + (r.DecisionNote is null ? "" : $": {r.DecisionNote}"), decidedBy);
        await db.SaveChangesAsync(ct);
        return [];
    }

    public static string Describe(IEnumerable<(string Label, string? From, string? To)> diff) =>
        string.Join("; ", diff.Select(d => $"{d.Label}: {d.From ?? "(tomt)"} → {d.To ?? "(tomt)"}"));

    private static List<string> Validate(ContactDetails d)
    {
        var errors = new List<string>();
        void Max(string label, string? v, int max) { if (v?.Length > max) errors.Add($"{label} får vara högst {max} tecken."); }
        if (d.FirstName is null && d.LastName is null) errors.Add("Ange förnamn eller efternamn.");
        Max("Förnamn", d.FirstName, 60);
        Max("Efternamn", d.LastName, 60);
        Max("Gatuadress", d.StreetAddress, 60);
        Max("Postnummer och ort", d.PostalAddress, 60);
        Max("E-post", d.Email, 100);
        Max("Telefon", d.Phone, 30);
        Max("Mobil", d.MobilePhone, 30);
        if (d.Email is not null && !System.Net.Mail.MailAddress.TryCreate(d.Email, out _))
            errors.Add("E-postadressen är inte giltig.");
        return errors;
    }

    private static void Copy(ContactDetails d, MemberChangeRequest r)
    {
        r.FirstName = d.FirstName;
        r.LastName = d.LastName;
        r.StreetAddress = d.StreetAddress;
        r.PostalAddress = d.PostalAddress;
        r.Email = d.Email;
        r.Phone = d.Phone;
        r.MobilePhone = d.MobilePhone;
    }

    private static void Log(AppDbContext db, Member m, string? oldValue, string newValue, string? actor) =>
        db.MemberChanges.Add(new MemberChange
        {
            MemberId = m.Id,
            MemberName = Cut(m.FullName, 130),
            Field = LogField,
            OldValue = Cut(oldValue, 300),
            NewValue = Cut(newValue, 300),
            Actor = Cut(db.Actor ?? actor, 256),
            AtUtc = DateTime.UtcNow,
        });

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}

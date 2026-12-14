using System.Globalization;
using System.Text;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>A co-owner to add to a share: either an existing member, or a new person.</summary>
public sealed class CoOwnerRequest
{
    /// <summary>Set to add an existing member; leave null to create a new member from the fields below.</summary>
    public int? ExistingMemberId { get; set; }

    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? PersonalNumber { get; set; }
    public string? CareOf { get; set; }
    public string? StreetAddress { get; set; }
    public string? PostalAddress { get; set; }
    public string? Email { get; set; }
    public string? MobilePhone { get; set; }
}

/// <summary>Result: the co-owner's member id, or the reasons (in Swedish) nothing was saved.</summary>
public sealed record CoOwnerResult(int? MemberId, IReadOnlyList<string> Errors)
{
    public bool Succeeded => Errors.Count == 0;
}

/// <summary>
/// Adds a delägare to a share: an ownership row with category 12 (medägare, not invoiced) for a new or
/// existing member. The huvudägare (11) keeps receiving the invoice. A login can then be linked to the
/// co-owner's member, or they log in with BankID when the personnummer is registered.
/// </summary>
public static class CoOwners
{
    public static async Task<CoOwnerResult> AddAsync(AppDbContext db, IFieldProtector protector, int shareId,
                                                     CoOwnerRequest req, ShareActor? actor = null, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) return new(null, ["Kräver administratör."]);
        var share = await db.Shares.SingleOrDefaultAsync(s => s.Id == shareId, ct);
        if (share is null) return new(null, ["Andelen finns inte."]);

        Member member;
        if (req.ExistingMemberId is int existingId)
        {
            var existing = await db.Members.SingleOrDefaultAsync(m => m.Id == existingId, ct);
            if (existing is null) return new(null, ["Medlemmen finns inte."]);
            if (await db.Ownerships.AnyAsync(o => o.ShareId == shareId && o.MemberId == existingId, ct))
                return new(null, [$"{existing.FullName} äger redan andelen."]);
            member = existing;
        }
        else
        {
            var pn = Clean(req.PersonalNumber);
            var (errors, lookup) = await ValidateNewPersonAsync(db, protector, req, ct);
            if (errors.Count > 0) return new(null, errors);

            member = new Member
            {
                MemberCode = await NewMemberCodeAsync(db, req.FirstName, req.LastName, ct),
                FirstName = req.FirstName.Trim(),
                LastName = req.LastName.Trim(),
                PersonalNumberEncrypted = pn is null ? null : protector.Encrypt(pn),
                PersonalNumberLookup = lookup,
                CareOf = Clean(req.CareOf),
                StreetAddress = Clean(req.StreetAddress),
                PostalAddress = Clean(req.PostalAddress),
                Email = Clean(req.Email),
                MobilePhone = Clean(req.MobilePhone),
                Status = MemberStatus.Active,
            };
            db.Members.Add(member);
        }

        member.Status = MemberStatus.Active;
        member.IsTemporary = false;
        db.Ownerships.Add(new Ownership
        {
            Member = member,
            ShareId = share.Id,
            SearchCode = share.SearchCode,
            Category = OwnerCategory.CoOwner,
            PurchasedOn = DateOnly.FromDateTime(DateTime.Today),
            Note = "Delägare tillagd i systemet",
        });
        await db.SaveChangesAsync(ct);
        await ShareLog.AddAsync(db, actor, share.Id, "coowner.added", $"Lade till {member.FullName} som delägare (12)", member.Id, ct: ct);
        await db.SaveChangesAsync(ct);
        return new(member.Id, []);
    }

    /// <summary>
    /// Checks a new person's details. Returns the errors (in Swedish) and the personnummer's lookup hash. A
    /// personnummer that already belongs to a member is an error: add that member instead.
    /// </summary>
    public static async Task<(List<string> Errors, string? Lookup)> ValidateNewPersonAsync(AppDbContext db, IFieldProtector protector,
                                                                                         CoOwnerRequest req, CancellationToken ct = default)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(req.FirstName) && string.IsNullOrWhiteSpace(req.LastName))
            errors.Add("Ange förnamn eller efternamn.");
        Check(errors, "Förnamn", req.FirstName, 60);
        Check(errors, "Efternamn", req.LastName, 60);
        Check(errors, "c/o", req.CareOf, 60);
        Check(errors, "Adress", req.StreetAddress, 60);
        Check(errors, "Postadress", req.PostalAddress, 60);
        Check(errors, "E-post", req.Email, 100);
        Check(errors, "Mobil", req.MobilePhone, 30);
        if (!string.IsNullOrWhiteSpace(req.Email) && !System.Net.Mail.MailAddress.TryCreate(req.Email.Trim(), out _))
            errors.Add("E-postadressen är inte giltig.");
        var pn = Clean(req.PersonalNumber);
        string? lookup = null;
        if (pn is not null)
        {
            lookup = protector.PersonalNumberLookup(pn);
            if (lookup is null) errors.Add("Personnumret ska ha 10 eller 12 siffror, t.ex. 680202-0575.");
            else if (await db.Members.IgnoreQueryFilters().AnyAsync(m => m.PersonalNumberLookup == lookup, ct))
                errors.Add("Det finns redan en medlem med det personnumret. Välj Befintlig medlem i stället.");
        }
        return (errors, lookup);
    }

    /// <summary>
    /// Takes a delägare (12) off a share. The huvudägare (11) can't be removed here: that is an överlåtelse.
    /// A member who then owns nothing becomes Tidigare medlem; their login stays but shows no share.
    /// </summary>
    public static async Task<IReadOnlyList<string>> RemoveAsync(AppDbContext db, int shareId, int memberId, ShareActor? actor = null,
                                                                CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) return ["Kräver administratör."];
        var row = await db.Ownerships.Include(o => o.Member)
            .SingleOrDefaultAsync(o => o.ShareId == shareId && o.MemberId == memberId && o.Category == OwnerCategory.CoOwner, ct);
        if (row?.Member is not { } member) return ["Personen är inte delägare på andelen."];
        db.Ownerships.Remove(row);
        var remaining = await db.Ownerships.Where(o => o.ShareId == shareId && o.Id != row.Id).ToListAsync(ct);
        var count = remaining.Select(o => o.MemberId).Distinct().Count();
        foreach (var o in remaining) o.OwnerCount = count;
        if (!await db.Ownerships.AnyAsync(o => o.MemberId == memberId && o.Id != row.Id, ct))
            member.Status = MemberStatus.Former;
        await db.SaveChangesAsync(ct);
        await ShareLog.AddAsync(db, actor, shareId, "coowner.removed", $"Tog bort {member.FullName} som delägare (12)", member.Id, ct: ct);
        await db.SaveChangesAsync(ct);
        return [];
    }

    /// <summary>
    /// An Ägar-id in the Access style: three letters of the surname and two of the first name, lower case,
    /// without accents (Erik Andersson gives "ander"), with a number added when it is taken.
    /// </summary>
    public static async Task<string> NewMemberCodeAsync(AppDbContext db, string firstName, string lastName, CancellationToken ct = default)
    {
        var stem = (Letters(lastName, 3) + Letters(firstName, 2)) is { Length: > 0 } s ? s : "medl";
        var taken = (await db.Members.IgnoreQueryFilters().Where(m => m.MemberCode.StartsWith(stem))
            .Select(m => m.MemberCode).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        if (!taken.Contains(stem)) return stem;
        for (var i = 2; ; i++)
            if (!taken.Contains(stem + i)) return stem + i;
    }

    private static string Letters(string? s, int count)
    {
        var plain = new StringBuilder();
        foreach (var c in (s ?? "").Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsAsciiLetter(c))
                plain.Append(char.ToLowerInvariant(c));
        return plain.Length <= count ? plain.ToString() : plain.ToString(0, count);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static void Check(List<string> errors, string label, string? value, int max)
    {
        if (value is not null && value.Trim().Length > max) errors.Add($"{label} får vara högst {max} tecken.");
    }
}

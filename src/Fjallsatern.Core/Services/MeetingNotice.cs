using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>A member who is to be called to the föreningsstämma, and how.</summary>
public sealed record NoticeRecipient(int MemberId, string MemberCode, string Name, string? CareOf, string? StreetAddress,
    string? PostalAddress, string? Email, DateTime? EmailSince)
{
    /// <summary>By e-mail only when the member approved it and has an address (stadgar § 17); otherwise by letter.</summary>
    public bool ByEmail => EmailSince is not null && !string.IsNullOrWhiteSpace(Email);
}

/// <summary>
/// Kallelse till föreningsstämma (stadgar § 17): a personal kallelse to every member, by letter, or by e-mail to those
/// who actively approved e-mail. Members are the active owners (huvudägare 11 and delägare 12) of at least one share;
/// renters (tillfälliga) and the association's own weeks are not members.
/// </summary>
public static class MeetingNotice
{
    private static readonly OwnerCategory[] MemberCategories = [OwnerCategory.Invoiced, OwnerCategory.CoOwner];

    public static async Task<List<NoticeRecipient>> RecipientsAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) return [];
        return (await db.Members.AsNoTracking()
                .Where(m => m.Status == MemberStatus.Active && !m.IsTemporary
                            && m.Ownerships.Any(o => o.ShareId != null && MemberCategories.Contains(o.Category)))
                .Select(m => new NoticeRecipient(m.Id, m.MemberCode, (m.FirstName + " " + m.LastName).Trim(), m.CareOf,
                    m.StreetAddress, m.PostalAddress, m.Email, m.NoticeByEmailSince))
                .ToListAsync(ct))
            .OrderBy(r => r.Name, StringComparer.Create(new System.Globalization.CultureInfo("sv-SE"), true))
            .ToList();
    }

    /// <summary>
    /// The member's own choice on Mina sidor (or an administrator registering a written consent). Turning it on
    /// needs an e-mail address. Logged in the member log like any other change.
    /// </summary>
    public static async Task<string?> SetEmailConsentAsync(AppDbContext db, int memberId, bool byEmail, CancellationToken ct = default)
    {
        var m = await db.Members.SingleOrDefaultAsync(x => x.Id == memberId, ct);
        if (m is null) return "Medlemmen finns inte.";
        if (byEmail && string.IsNullOrWhiteSpace(m.Email)) return "Det finns ingen e-postadress. Lägg till en e-postadress först.";
        if (byEmail == (m.NoticeByEmailSince is not null)) return null;
        m.NoticeByEmailSince = byEmail ? DateTime.UtcNow : null;
        await db.SaveChangesAsync(ct);
        return null;
    }
}

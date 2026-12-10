using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>Writes <see cref="ShareEvent"/> rows. They are saved with the caller's next SaveChanges.</summary>
public static class ShareLog
{
    public static async Task AddAsync(AppDbContext db, ShareActor? actor, int? shareId, string action, string description,
        int? memberId = null, int? listingId = null, int? interestId = null, CancellationToken ct = default)
    {
        string? code = null, name = null;
        if (shareId is int sid)
            code = db.Shares.Local.FirstOrDefault(s => s.Id == sid)?.SearchCode
                   ?? await db.Shares.IgnoreQueryFilters().Where(s => s.Id == sid).Select(s => s.SearchCode).SingleOrDefaultAsync(ct);
        if (memberId is int mid)
            name = db.Members.Local.FirstOrDefault(m => m.Id == mid)?.FullName
                   ?? await db.Members.IgnoreQueryFilters().Where(m => m.Id == mid)
                       .Select(m => (m.FirstName + " " + m.LastName).Trim()).SingleOrDefaultAsync(ct);
        db.ShareEvents.Add(new ShareEvent
        {
            ShareId = shareId,
            SearchCode = code,
            ListingId = listingId,
            InterestId = interestId,
            Action = Cut(action, 40)!,
            Description = Cut(description, 500)!,
            MemberId = memberId,
            MemberName = Cut(name, 130),
            Actor = Cut(actor?.Name, 256),
            ByAdministrator = actor?.IsAdministrator == true,
            AtUtc = DateTime.UtcNow,
        });
    }

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}

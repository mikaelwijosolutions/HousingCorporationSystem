using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>One party of a transfer who has not been sent the association's confirmation yet.</summary>
public sealed record ConfirmationTodo(int TransferId, bool ToSeller, int MemberId, string Name, string MemberCode,
    string? CareOf, string? StreetAddress, string? PostalAddress, string? Email, string SearchCode, DateOnly TransferredOn);

/// <summary>
/// The association's confirmation after a transfer (stadgar § 26): seller and buyer are told whether the seller has
/// been removed as bostadsrättshavare and member, and that the buyer has been entered, and that the register is updated.
/// Each <see cref="OwnershipTransfer"/> row has one seller and one buyer; each gets their own confirmation.
/// </summary>
public static class TransferConfirmations
{
    public const string ByEmail = "E-post";
    public const string ByLetter = "Brev";

    /// <summary>Confirmations not sent yet, oldest first. Only for transfers recorded since confirmations are kept.</summary>
    public static async Task<List<ConfirmationTodo>> PendingAsync(AppDbContext db, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) return [];
        var rows = await db.OwnershipTransfers.AsNoTracking()
            .Where(t => t.ConfirmationRequired && (t.FromConfirmedAtUtc == null || t.ToConfirmedAtUtc == null))
            .OrderBy(t => t.RecordedAtUtc).ToListAsync(ct);
        var ids = rows.SelectMany(t => new[] { t.FromMemberId, t.ToMemberId }).Distinct().ToList();
        var members = await db.Members.AsNoTracking().Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        var todo = new List<ConfirmationTodo>();
        foreach (var t in rows)
        {
            if (t.FromConfirmedAtUtc is null) todo.Add(Todo(t, true, members.GetValueOrDefault(t.FromMemberId), t.FromName));
            if (t.ToConfirmedAtUtc is null) todo.Add(Todo(t, false, members.GetValueOrDefault(t.ToMemberId), t.ToName));
        }
        return todo;
    }

    /// <summary>How many confirmations (one per seller and buyer) are not sent yet.</summary>
    public static async Task<int> CountPendingAsync(AppDbContext db, CancellationToken ct = default) =>
        await db.OwnershipTransfers.CountAsync(t => t.ConfirmationRequired && t.FromConfirmedAtUtc == null, ct)
        + await db.OwnershipTransfers.CountAsync(t => t.ConfirmationRequired && t.ToConfirmedAtUtc == null, ct);

    private static ConfirmationTodo Todo(OwnershipTransfer t, bool seller, Member? m, string name) => new(
        t.Id, seller, seller ? t.FromMemberId : t.ToMemberId, m?.FullName ?? name, m?.MemberCode ?? "",
        m?.CareOf, m?.StreetAddress, m?.PostalAddress, m?.Email, t.SearchCode, t.TransferredOn);

    /// <summary>Notes that the confirmation was sent to the seller or the buyer of the transfer, by e-mail or letter.</summary>
    public static async Task<bool> MarkSentAsync(AppDbContext db, int transferId, bool toSeller, string via, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) return false;
        var t = await db.OwnershipTransfers.SingleOrDefaultAsync(x => x.Id == transferId, ct);
        if (t is null) return false;
        var now = DateTime.UtcNow;
        if (toSeller) { t.FromConfirmedAtUtc = now; t.FromConfirmedVia = via; }
        else { t.ToConfirmedAtUtc = now; t.ToConfirmedVia = via; }
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>The confirmation's paragraphs, for the e-mail and the printed letter.</summary>
    public static async Task<ConfirmationLetter?> LetterAsync(AppDbContext db, int transferId, bool toSeller, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) return null;
        var t = await db.OwnershipTransfers.AsNoTracking().SingleOrDefaultAsync(x => x.Id == transferId, ct);
        if (t is null) return null;
        var share = await db.Shares.AsNoTracking().Include(s => s.Weeks).SingleOrDefaultAsync(s => s.Id == t.ShareId, ct);
        var seller = await db.Members.AsNoTracking().Where(m => m.Id == t.FromMemberId)
            .Select(m => new { m.Status, Owns = m.Ownerships.Any(o => o.ShareId != null) }).SingleOrDefaultAsync(ct);
        var recipient = await db.Members.AsNoTracking().SingleOrDefaultAsync(m => m.Id == (toSeller ? t.FromMemberId : t.ToMemberId), ct);
        var what = share is null
            ? $"andel {t.SearchCode}"
            : $"andel {t.SearchCode} (stuga {share.House}, {(share.Weeks.Count == 1 ? "vecka" : "veckor")} {string.Join(", ", share.Weeks.Select(w => w.WeekNumber).Order())})";
        var sellerStillMember = seller is not null && seller.Status == MemberStatus.Active && seller.Owns;
        var paragraphs = new List<string>
        {
            $"Föreningen har tagit emot överlåtelsen av {what} från {t.FromName} till {t.ToName}, med tillträde {t.TransferredOn:yyyy-MM-dd}.",
            sellerStillMember
                ? $"{t.FromName} har avförts som bostadsrättshavare för andelen. {t.FromName} är fortfarande medlem i föreningen eftersom hen har andra andelar."
                : $"{t.FromName} har avförts som bostadsrättshavare för andelen och som medlem i föreningen.",
            $"{t.ToName} har förts in som ny bostadsrättshavare för andelen och är medlem i föreningen.",
            "Ändringarna är noterade i föreningens medlems- och lägenhetsförteckning.",
        };
        if (t.BoardApprovedOn is DateOnly d) paragraphs.Insert(1, $"Styrelsen godkände överlåtelsen {d:yyyy-MM-dd}.");
        return new ConfirmationLetter(recipient?.FullName ?? (toSeller ? t.FromName : t.ToName), recipient?.CareOf, recipient?.StreetAddress,
            recipient?.PostalAddress, recipient?.Email, $"Bekräftelse av överlåtelse, andel {t.SearchCode}", paragraphs);
    }
}

public sealed record ConfirmationLetter(string Name, string? CareOf, string? StreetAddress, string? PostalAddress, string? Email,
    string Subject, IReadOnlyList<string> Paragraphs);

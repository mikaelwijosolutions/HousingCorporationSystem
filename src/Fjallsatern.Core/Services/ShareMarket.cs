using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>Result of a marketplace action: the reasons (in Swedish) nothing was saved, and what happened.</summary>
public sealed record MarketResult(IReadOnlyList<string> Errors, MarketEvent? Event = null)
{
    public bool Succeeded => Errors.Count == 0;
    public static MarketResult Fail(params string[] errors) => new(errors);
    public static readonly MarketResult Ok = new([]);
}

public enum MarketEventKind { InterestRegistered, InterestAccepted, InterestDeclined, InterestWithdrawn, DealCancelled, Confirmed, Completed, ListingWithdrawn, BoardApproved, BoardDeclined }

/// <summary>
/// Something the other party may want to be told about (by e-mail): who to tell and about which listing.
/// <paramref name="TransferIds"/> are the register rows written when a deal completed, which the association confirms
/// to both parties (stadgar § 26). <paramref name="Reason"/> is the board's reason when it declined.
/// </summary>
public sealed record MarketEvent(MarketEventKind Kind, int ListingId, IReadOnlyList<int> NotifyMemberIds,
    IReadOnlyList<int>? TransferIds = null, string? Reason = null);

/// <summary>A deal that waits for the board to approve the transfer and the buyer (stadgar § 5, § 24, § 27).</summary>
public sealed record BoardApprovalRow(int InterestId, int ListingId, ListingKind Kind, MarketShare Share, MarketShare? OfferedShare,
    int SellerMemberId, string SellerName, string SellerCode, int BuyerMemberId, string BuyerName, string BuyerCode,
    bool BuyerOwnsShares, bool BuyerIsFormer, bool BuyerIsTemporary, string? Price, DateTime AcceptedAtUtc,
    IReadOnlyList<UnpaidFee> UnpaidFees);

/// <summary>A share as members see it in the marketplace.</summary>
public sealed record MarketShare(int ShareId, string SearchCode, int House, IReadOnlyList<int> Weeks, decimal SharePercent, int WeekCount)
{
    public string WeeksText => string.Join(", ", Weeks);
    public string Label => $"Stuga {House}, v. {WeeksText}";
}

/// <summary>Contact details shown to the other party once an interest is accepted.</summary>
public sealed record MarketContact(string Name, string? Email, string? Phone);

public sealed record MarketInterestView(int Id, int MemberId, string MemberName, MarketShare? OfferedShare, string? PriceText,
    string? Message, string? AgreedPriceText, InterestStatus Status, DateTime CreatedAtUtc,
    bool BuyerConfirmed, bool SellerConfirmed, MarketContact? Contact, bool BoardApproved = false, string? BoardDeclineReason = null);

public sealed record MarketListingView(int Id, ListingKind Kind, MarketShare Share, string? PriceText, string? Description,
    ListingStatus Status, DateTime CreatedAtUtc, bool IsMine, MarketInterestView? MyInterest,
    IReadOnlyList<MarketInterestView> Interests, MarketContact? SellerContact, bool HasUnpaidFees = false);

/// <summary>
/// The marketplace where members put their share up for sale or swap, register interest in others' shares, and
/// close the deal. The owner accepts one interest; the share is transferred only when both parties have
/// confirmed that the deal is done (the money has changed hands), through <see cref="ShareTransfers"/>.
/// Every method takes the acting member and checks their rights itself; the work runs in a staff context
/// because the transfer touches both members' ownerships.
/// </summary>
public class ShareMarket(ScopedDbContextFactory factory, IFieldProtector protector)
{
    public const string RecordedBy = "Marknadsplatsen";

    private static readonly InterestStatus[] Active = [InterestStatus.Pending, InterestStatus.Accepted];
    private static readonly ListingStatus[] Live = [ListingStatus.Open, ListingStatus.Reserved];

    /// <summary>
    /// Who may sell or swap a share: the huvudägare (11), or the association for its own weeks (22, BRFFS).
    /// Städveckor (10) are the association's cleaning weeks and are not for sale. The buyer always becomes 11.
    /// </summary>
    public static readonly OwnerCategory[] SellerCategories = [OwnerCategory.Invoiced, OwnerCategory.Arrival];

    private Task<AppDbContext> OpenAsync(CancellationToken ct) => factory.CreateAsync(DataScope.Staff, ct);

    /// <summary>The shares the member is huvudägare of, which they may list or offer in a swap.</summary>
    public async Task<List<MarketShare>> OwnSharesAsync(int memberId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var ids = await db.Ownerships.Where(o => o.MemberId == memberId && SellerCategories.Contains(o.Category) && o.ShareId != null)
            .Select(o => o.ShareId!.Value).Distinct().ToListAsync(ct);
        return await SharesAsync(db, ids, ct);
    }

    /// <summary>Everything listed for sale or swap that is still open or reserved, as the member sees it.</summary>
    public async Task<List<MarketListingView>> ListingsAsync(int memberId, ListingKind? kind = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var q = db.ShareListings.AsNoTracking().Where(l => Live.Contains(l.Status));
        if (kind is ListingKind k) q = q.Where(l => l.Kind == k);
        var listings = await q.Include(l => l.Interests).OrderByDescending(l => l.CreatedAtUtc).ToListAsync(ct);
        return await ViewsAsync(db, memberId, listings, ct);
    }

    /// <summary>The member's own listings (all statuses, newest first) and the listings they are interested in.</summary>
    public async Task<(List<MarketListingView> Mine, List<MarketListingView> Interested)> MineAsync(int memberId, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var listings = await db.ShareListings.AsNoTracking()
            .Where(l => l.SellerMemberId == memberId || l.Interests.Any(i => i.MemberId == memberId))
            .Include(l => l.Interests)
            .OrderByDescending(l => l.CreatedAtUtc).ToListAsync(ct);
        var views = await ViewsAsync(db, memberId, listings, ct);
        return (views.Where(v => v.IsMine).ToList(), views.Where(v => !v.IsMine).ToList());
    }

    /// <summary>Live listings per share, for the admin pages.</summary>
    public static async Task<Dictionary<int, ShareListing>> LiveByShareAsync(AppDbContext db, CancellationToken ct = default) =>
        (await db.ShareListings.AsNoTracking().Where(l => Live.Contains(l.Status)).ToListAsync(ct))
        .GroupBy(l => l.ShareId).ToDictionary(g => g.Key, g => g.First());

    public Task<MarketResult> CreateListingAsync(int memberId, int shareId, ListingKind kind, string? priceText, string? description,
                                                 ShareActor? actor = null, CancellationToken ct = default) =>
        CreateListingsAsync(memberId, [(shareId, priceText)], kind, description, actor, ct);

    /// <summary>
    /// Puts one or more of the member's shares up for sale or swap in one go, each with its own price (the page can
    /// give them all the same). Nothing is saved unless every share can be listed.
    /// </summary>
    public async Task<MarketResult> CreateListingsAsync(int memberId, IReadOnlyList<(int ShareId, string? PriceText)> items, ListingKind kind,
                                                        string? description, ShareActor? actor = null, CancellationToken ct = default)
    {
        var errors = new List<string>();
        if (items.Count == 0) errors.Add("Välj minst en andel.");
        foreach (var (_, price) in items) Check(errors, "Pris", price, 60);
        Check(errors, "Beskrivning", description, 1000);
        if (errors.Count > 0) return new(errors.Distinct().ToList());
        await using var db = await OpenAsync(ct);
        var ids = items.Select(i => i.ShareId).Distinct().ToList();
        var owned = await db.Ownerships.Where(o => o.MemberId == memberId && SellerCategories.Contains(o.Category) && o.ShareId != null && ids.Contains(o.ShareId.Value))
            .Select(o => o.ShareId!.Value).Distinct().ToListAsync(ct);
        var listed = await db.ShareListings.Where(l => ids.Contains(l.ShareId) && Live.Contains(l.Status)).Select(l => l.ShareId).ToListAsync(ct);
        var codes = await db.Shares.Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.SearchCode, ct);
        foreach (var id in ids)
        {
            var code = codes.GetValueOrDefault(id, id.ToString());
            if (!owned.Contains(id)) errors.Add($"Andel {code}: bara huvudägaren (11), eller föreningen för sina egna veckor (22), kan lägga ut andelen.");
            else if (listed.Contains(id)) errors.Add($"Andel {code} är redan utlagd. Dra tillbaka den först om du vill ändra den.");
        }
        if (errors.Count > 0) return new(errors);

        var created = new List<ShareListing>();
        foreach (var (shareId, priceText) in items.DistinctBy(i => i.ShareId))
        {
            var price = Clean(priceText);
            var listing = new ShareListing
            {
                Kind = kind, ShareId = shareId, SellerMemberId = memberId,
                PriceText = price, Price = ShareTransfers.ParsePrice(price), Description = Clean(description),
                Status = ListingStatus.Open, CreatedAtUtc = DateTime.UtcNow,
            };
            db.ShareListings.Add(listing);
            created.Add(listing);
        }
        await db.SaveChangesAsync(ct);
        foreach (var l in created)
            await ShareLog.AddAsync(db, actor, l.ShareId, "listing.created",
                $"Lade ut andelen {(kind == ListingKind.Sale ? "till salu" : "för byte")}, pris: {l.PriceText ?? "ej angivet"}"
                + (created.Count > 1 ? $" (en av {created.Count} andelar som lades ut samtidigt)" : ""), memberId, l.Id, ct: ct);
        await db.SaveChangesAsync(ct);
        return MarketResult.Ok;
    }

    /// <summary>Changes price and description while the listing is open.</summary>
    public async Task<MarketResult> UpdateListingAsync(int memberId, int listingId, string? priceText, string? description, ShareActor? actor = null, CancellationToken ct = default)
    {
        var errors = new List<string>();
        Check(errors, "Pris", priceText, 60);
        Check(errors, "Beskrivning", description, 1000);
        if (errors.Count > 0) return new(errors);
        await using var db = await OpenAsync(ct);
        var l = await db.ShareListings.SingleOrDefaultAsync(x => x.Id == listingId, ct);
        if (l is null || l.SellerMemberId != memberId) return MarketResult.Fail("Annonsen finns inte.");
        if (l.Status != ListingStatus.Open) return MarketResult.Fail("Annonsen kan bara ändras medan den är utlagd och ingen affär pågår.");
        l.PriceText = Clean(priceText);
        l.Price = ShareTransfers.ParsePrice(l.PriceText);
        l.Description = Clean(description);
        await ShareLog.AddAsync(db, actor, l.ShareId, "listing.updated", $"Ändrade annonsen, pris: {l.PriceText ?? "ej angivet"}", memberId, l.Id, ct: ct);
        await db.SaveChangesAsync(ct);
        return MarketResult.Ok;
    }

    public async Task<MarketResult> WithdrawListingAsync(int memberId, int listingId, ShareActor? actor = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var l = await db.ShareListings.Include(x => x.Interests).SingleOrDefaultAsync(x => x.Id == listingId, ct);
        if (l is null || l.SellerMemberId != memberId) return MarketResult.Fail("Annonsen finns inte.");
        if (!Live.Contains(l.Status)) return MarketResult.Fail("Annonsen är redan avslutad.");
        var notify = CloseListing(l, ListingStatus.Withdrawn);
        await ShareLog.AddAsync(db, actor, l.ShareId, "listing.withdrawn", "Drog tillbaka annonsen", memberId, l.Id, ct: ct);
        await db.SaveChangesAsync(ct);
        return new([], new(MarketEventKind.ListingWithdrawn, l.Id, notify));
    }

    public async Task<MarketResult> RegisterInterestAsync(int memberId, int listingId, int? offeredShareId, string? priceText, string? message,
                                                          ShareActor? actor = null, CancellationToken ct = default)
    {
        var errors = new List<string>();
        Check(errors, "Pris", priceText, 60);
        Check(errors, "Meddelande", message, 1000);
        if (errors.Count > 0) return new(errors);
        await using var db = await OpenAsync(ct);
        var l = await db.ShareListings.Include(x => x.Interests).SingleOrDefaultAsync(x => x.Id == listingId, ct);
        if (l is null || !Live.Contains(l.Status)) return MarketResult.Fail("Annonsen finns inte längre.");
        if (l.Status != ListingStatus.Open) return MarketResult.Fail("Andelen är reserverad för en annan affär just nu.");
        if (l.SellerMemberId == memberId || await db.Ownerships.AnyAsync(o => o.ShareId == l.ShareId && o.MemberId == memberId, ct))
            return MarketResult.Fail("Du äger redan andelen.");
        if (!await db.Members.AnyAsync(m => m.Id == memberId, ct)) return MarketResult.Fail("Du är inte registrerad som medlem.");
        if (l.Interests.Any(i => i.MemberId == memberId && Active.Contains(i.Status)))
            return MarketResult.Fail("Du har redan anmält intresse för andelen.");
        if (l.Kind == ListingKind.Swap)
        {
            if (offeredShareId is not int offered) return MarketResult.Fail("Välj vilken av dina andelar du vill byta med.");
            if (!await IsMainOwnerAsync(db, memberId, offered, ct)) return MarketResult.Fail("Du kan bara byta med en andel där du är huvudägare.");
        }
        else offeredShareId = null;

        var interest = new ShareInterest
        {
            ListingId = l.Id, MemberId = memberId, OfferedShareId = offeredShareId,
            PriceText = Clean(priceText), Message = Clean(message),
            Status = InterestStatus.Pending, CreatedAtUtc = DateTime.UtcNow,
        };
        db.ShareInterests.Add(interest);
        await db.SaveChangesAsync(ct);
        await ShareLog.AddAsync(db, actor, l.ShareId, "interest.registered",
            $"Anmälde intresse, bud: {interest.PriceText ?? "ägarens pris"}"
            + (offeredShareId is int os ? $", erbjuder andel {await CodeAsync(db, os, ct)}" : ""), memberId, l.Id, interest.Id, ct);
        await db.SaveChangesAsync(ct);
        return new([], new(MarketEventKind.InterestRegistered, l.Id, [l.SellerMemberId]));
    }

    /// <summary>The member withdraws their own interest (also after it was accepted, which reopens the listing).</summary>
    public async Task<MarketResult> WithdrawInterestAsync(int memberId, int interestId, ShareActor? actor = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var i = await db.ShareInterests.Include(x => x.Listing).SingleOrDefaultAsync(x => x.Id == interestId, ct);
        if (i is null || i.MemberId != memberId) return MarketResult.Fail("Intresseanmälan finns inte.");
        if (!Active.Contains(i.Status)) return MarketResult.Fail("Intresseanmälan är redan avslutad.");
        var wasAccepted = i.Status == InterestStatus.Accepted;
        Close(i, InterestStatus.Withdrawn);
        if (wasAccepted) i.Listing!.Status = ListingStatus.Open;
        await ShareLog.AddAsync(db, actor, i.Listing!.ShareId, "interest.withdrawn",
            wasAccepted ? "Drog tillbaka sitt accepterade intresse; affären avbröts" : "Drog tillbaka sin intresseanmälan", memberId, i.ListingId, i.Id, ct);
        await db.SaveChangesAsync(ct);
        return new([], new(MarketEventKind.InterestWithdrawn, i.ListingId, [i.Listing!.SellerMemberId]));
    }

    public async Task<MarketResult> DeclineInterestAsync(int memberId, int interestId, ShareActor? actor = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var i = await db.ShareInterests.Include(x => x.Listing).SingleOrDefaultAsync(x => x.Id == interestId, ct);
        if (i is null || i.Listing!.SellerMemberId != memberId) return MarketResult.Fail("Intresseanmälan finns inte.");
        if (i.Status != InterestStatus.Pending) return MarketResult.Fail("Bara en ny intresseanmälan kan avböjas. Avbryt affären i stället.");
        Close(i, InterestStatus.Declined);
        await ShareLog.AddAsync(db, actor, i.Listing.ShareId, "interest.declined",
            $"Avböjde intresse från {await NameAsync(db, i.MemberId, ct)}", memberId, i.ListingId, i.Id, ct);
        await db.SaveChangesAsync(ct);
        return new([], new(MarketEventKind.InterestDeclined, i.ListingId, [i.MemberId]));
    }

    /// <summary>The owner accepts an interest: the listing is reserved and both see each other's contact details.</summary>
    public async Task<MarketResult> AcceptInterestAsync(int memberId, int interestId, ShareActor? actor = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var i = await db.ShareInterests.Include(x => x.Listing).SingleOrDefaultAsync(x => x.Id == interestId, ct);
        if (i is null || i.Listing!.SellerMemberId != memberId) return MarketResult.Fail("Intresseanmälan finns inte.");
        if (i.Status != InterestStatus.Pending) return MarketResult.Fail("Intresseanmälan är inte längre aktuell.");
        if (i.Listing.Status != ListingStatus.Open) return MarketResult.Fail("Du har redan accepterat en annan intresseanmälan. Avbryt den affären först.");
        if (i.OfferedShareId is int offered && !await IsMainOwnerAsync(db, i.MemberId, offered, ct))
            return MarketResult.Fail("Den som vill byta är inte längre huvudägare till andelen hen erbjuder.");
        i.Status = InterestStatus.Accepted;
        i.AcceptedAtUtc = DateTime.UtcNow;
        i.AgreedPriceText = i.PriceText ?? i.Listing.PriceText;
        i.BuyerConfirmedAtUtc = null;
        i.SellerConfirmedAtUtc = null;
        i.BoardApprovedAtUtc = null;
        i.BoardDecidedBy = null;
        i.BoardDeclineReason = null;
        i.Listing.Status = ListingStatus.Reserved;
        await ShareLog.AddAsync(db, actor, i.Listing.ShareId, "interest.accepted",
            $"Accepterade intresse från {await NameAsync(db, i.MemberId, ct)}, pris: {i.AgreedPriceText ?? "ej angivet"}", memberId, i.ListingId, i.Id, ct);
        await db.SaveChangesAsync(ct);
        return new([], new(MarketEventKind.InterestAccepted, i.ListingId, [i.MemberId]));
    }

    /// <summary>How many accepted deals wait for the board's approval (for the menu badge).</summary>
    public static Task<int> CountBoardPendingAsync(AppDbContext db, CancellationToken ct = default) =>
        db.ShareInterests.CountAsync(i => i.Status == InterestStatus.Accepted && i.BoardApprovedAtUtc == null, ct);

    /// <summary>
    /// Accepted deals that wait for the board: who sells, who buys, whether the buyer is a member already and
    /// any unpaid fees the buyer would take over. Only for the board and administrators; the caller checks that.
    /// </summary>
    public async Task<List<BoardApprovalRow>> BoardPendingAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var interests = await db.ShareInterests.AsNoTracking().Include(i => i.Listing)
            .Where(i => i.Status == InterestStatus.Accepted && i.BoardApprovedAtUtc == null)
            .OrderBy(i => i.AcceptedAtUtc).ToListAsync(ct);
        if (interests.Count == 0) return [];
        var shares = (await SharesAsync(db, interests.Select(i => i.Listing!.ShareId)
            .Concat(interests.Where(i => i.OfferedShareId != null).Select(i => i.OfferedShareId!.Value)), ct)).ToDictionary(s => s.ShareId);
        var memberIds = interests.SelectMany(i => new[] { i.MemberId, i.Listing!.SellerMemberId }).Distinct().ToList();
        var members = await db.Members.AsNoTracking().Where(m => memberIds.Contains(m.Id))
            .Select(m => new { m.Id, m.FirstName, m.LastName, m.MemberCode, m.Status, m.IsTemporary,
                Owns = m.Ownerships.Any(o => o.ShareId != null && o.Category != OwnerCategory.Excluded) })
            .ToDictionaryAsync(m => m.Id, ct);
        var rows = new List<BoardApprovalRow>();
        foreach (var i in interests)
        {
            var l = i.Listing!;
            if (!shares.TryGetValue(l.ShareId, out var share)) continue;
            var seller = members.GetValueOrDefault(l.SellerMemberId);
            var buyer = members.GetValueOrDefault(i.MemberId);
            rows.Add(new BoardApprovalRow(i.Id, l.Id, l.Kind, share,
                i.OfferedShareId is int o && shares.TryGetValue(o, out var os) ? os : null,
                l.SellerMemberId, seller is null ? "" : $"{seller.FirstName} {seller.LastName}".Trim(), seller?.MemberCode ?? "",
                i.MemberId, buyer is null ? "" : $"{buyer.FirstName} {buyer.LastName}".Trim(), buyer?.MemberCode ?? "",
                buyer?.Owns ?? false, buyer?.Status == MemberStatus.Former, buyer?.IsTemporary ?? false,
                i.AgreedPriceText, i.AcceptedAtUtc ?? i.CreatedAtUtc,
                await ShareTransfers.UnpaidFeesAsync(db, l.ShareId, ct)));
        }
        return rows;
    }

    /// <summary>
    /// The board approves the transfer and the buyer as member (stadgar § 5, § 27). The parties are told that they can
    /// pay and confirm; the share moves when both have confirmed.
    /// </summary>
    public async Task<MarketResult> BoardApproveAsync(int interestId, ShareActor actor, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var i = await db.ShareInterests.Include(x => x.Listing).SingleOrDefaultAsync(x => x.Id == interestId, ct);
        if (i is null || i.Status != InterestStatus.Accepted) return MarketResult.Fail("Affären är inte längre aktuell.");
        if (i.BoardApprovedAtUtc is not null) return MarketResult.Fail("Överlåtelsen är redan godkänd.");
        i.BoardApprovedAtUtc = DateTime.UtcNow;
        i.BoardDecidedBy = Truncate(actor.Name, 256);
        await ShareLog.AddAsync(db, actor, i.Listing!.ShareId, "board.approved",
            $"Styrelsen godkände överlåtelsen till {await NameAsync(db, i.MemberId, ct)} och hen som medlem", i.MemberId, i.ListingId, i.Id, ct);
        await db.SaveChangesAsync(ct);
        return new([], new(MarketEventKind.BoardApproved, i.ListingId, [i.MemberId, i.Listing.SellerMemberId]));
    }

    /// <summary>
    /// The board does not approve the transfer. A reason is required (the buyer may not be refused without one, and
    /// never if they are the seller's spouse, sambo, parent, child or sibling, § 24). The listing opens again.
    /// </summary>
    public async Task<MarketResult> BoardDeclineAsync(int interestId, string? reason, ShareActor actor, CancellationToken ct = default)
    {
        reason = Clean(reason);
        if (reason is null) return MarketResult.Fail("Skriv varför styrelsen inte godkänner överlåtelsen. Parterna får se motiveringen.");
        if (reason.Length > 500) return MarketResult.Fail("Motiveringen får vara högst 500 tecken.");
        await using var db = await OpenAsync(ct);
        var i = await db.ShareInterests.Include(x => x.Listing).SingleOrDefaultAsync(x => x.Id == interestId, ct);
        if (i is null || i.Status != InterestStatus.Accepted) return MarketResult.Fail("Affären är inte längre aktuell.");
        if (i.BoardApprovedAtUtc is not null) return MarketResult.Fail("Överlåtelsen är redan godkänd.");
        Close(i, InterestStatus.BoardDeclined);
        i.BoardDecidedBy = Truncate(actor.Name, 256);
        i.BoardDeclineReason = reason;
        i.Listing!.Status = ListingStatus.Open;
        await ShareLog.AddAsync(db, actor, i.Listing.ShareId, "board.declined",
            $"Styrelsen godkände inte överlåtelsen till {await NameAsync(db, i.MemberId, ct)}: {reason}", i.MemberId, i.ListingId, i.Id, ct);
        await db.SaveChangesAsync(ct);
        return new([], new(MarketEventKind.BoardDeclined, i.ListingId, [i.MemberId, i.Listing.SellerMemberId], Reason: reason));
    }

    private static string? Truncate(string? s, int max) => s is null || s.Length <= max ? s : s[..max];

    /// <summary>The owner cancels an accepted deal before it is completed; the listing opens again.</summary>
    public async Task<MarketResult> CancelDealAsync(int memberId, int interestId, ShareActor? actor = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var i = await db.ShareInterests.Include(x => x.Listing).SingleOrDefaultAsync(x => x.Id == interestId, ct);
        if (i is null || i.Listing!.SellerMemberId != memberId) return MarketResult.Fail("Affären finns inte.");
        if (i.Status != InterestStatus.Accepted) return MarketResult.Fail("Det finns ingen pågående affär att avbryta.");
        Close(i, InterestStatus.Cancelled);
        i.Listing.Status = ListingStatus.Open;
        await ShareLog.AddAsync(db, actor, i.Listing.ShareId, "deal.cancelled",
            $"Avbröt affären med {await NameAsync(db, i.MemberId, ct)}", memberId, i.ListingId, i.Id, ct);
        await db.SaveChangesAsync(ct);
        return new([], new(MarketEventKind.DealCancelled, i.ListingId, [i.MemberId]));
    }

    /// <summary>
    /// One party confirms that the deal is done (paid, or received the payment). When both have confirmed, the share
    /// (and in a swap the offered share the other way) is transferred, with today as tillträdesdag.
    /// </summary>
    public async Task<MarketResult> ConfirmAsync(int memberId, int interestId, ShareActor? actor = null, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        var i = await db.ShareInterests.Include(x => x.Listing).ThenInclude(l => l!.Interests)
            .SingleOrDefaultAsync(x => x.Id == interestId, ct);
        if (i is null || (i.MemberId != memberId && i.Listing!.SellerMemberId != memberId)) return MarketResult.Fail("Affären finns inte.");
        if (i.Status != InterestStatus.Accepted) return MarketResult.Fail("Affären är inte accepterad av ägaren.");
        if (i.BoardApprovedAtUtc is null)
            return MarketResult.Fail("Styrelsen har inte godkänt överlåtelsen än. Vänta med betalningen tills den är godkänd.");
        var listing = i.Listing!;
        var now = DateTime.UtcNow;
        if (i.MemberId == memberId) i.BuyerConfirmedAtUtc ??= now;
        else i.SellerConfirmedAtUtc ??= now;
        await ShareLog.AddAsync(db, actor, listing.ShareId, "deal.confirmed",
            i.MemberId == memberId ? "Köparen bekräftade att affären är klar (betalt)" : "Säljaren bekräftade att affären är klar (fått betalt)",
            memberId, listing.Id, i.Id, ct);

        if (i.BuyerConfirmedAtUtc is null || i.SellerConfirmedAtUtc is null)
        {
            await db.SaveChangesAsync(ct);
            var other = i.MemberId == memberId ? listing.SellerMemberId : i.MemberId;
            return new([], new(MarketEventKind.Confirmed, listing.Id, [other]));
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var board = (DateOnly.FromDateTime(i.BoardApprovedAtUtc.Value.ToLocalTime()), i.BoardDecidedBy);
        var main = await TransferWholeShareAsync(db, listing.ShareId, listing.SellerMemberId, i.MemberId, today, i.AgreedPriceText, board,
            listing.Kind == ListingKind.Swap && i.OfferedShareId is int o1 ? $"Byte mot andel {await CodeAsync(db, o1, ct)} via marknadsplatsen" : "Köpt via marknadsplatsen",
            markFormer: listing.Kind == ListingKind.Sale, ct);
        if (!main.Succeeded) return new(main.Errors);
        var transferIds = main.Transfers.ToList();
        if (listing.Kind == ListingKind.Swap && i.OfferedShareId is int offered)
        {
            var back = await TransferWholeShareAsync(db, offered, i.MemberId, listing.SellerMemberId, today, i.AgreedPriceText, board,
                $"Byte mot andel {await CodeAsync(db, listing.ShareId, ct)} via marknadsplatsen", markFormer: false, ct);
            if (!back.Succeeded) return new(back.Errors);
            transferIds.AddRange(back.Transfers);
        }

        i.Status = InterestStatus.Completed;
        i.ClosedAtUtc = now;
        listing.Status = ListingStatus.Completed;
        listing.ClosedAtUtc = now;
        var notify = new List<int> { i.MemberId, listing.SellerMemberId };
        foreach (var other in listing.Interests.Where(x => x != i && Active.Contains(x.Status)))
        {
            Close(other, InterestStatus.Cancelled);
            notify.Add(other.MemberId);
        }
        // The shares changed hands: close any other listing of them, and interests that offered them.
        var moved = new List<int> { listing.ShareId };
        if (i.OfferedShareId is int os) moved.Add(os);
        foreach (var l in await db.ShareListings.Include(x => x.Interests)
                     .Where(x => x.Id != listing.Id && moved.Contains(x.ShareId) && Live.Contains(x.Status)).ToListAsync(ct))
            notify.AddRange(CloseListing(l, ListingStatus.Withdrawn));
        foreach (var x in await db.ShareInterests
                     .Where(x => x.Id != i.Id && x.OfferedShareId != null && moved.Contains(x.OfferedShareId.Value) && Active.Contains(x.Status))
                     .Include(x => x.Listing).ToListAsync(ct))
        {
            if (x.Status == InterestStatus.Accepted) x.Listing!.Status = ListingStatus.Open;
            Close(x, InterestStatus.Cancelled);
        }
        await ShareLog.AddAsync(db, ShareActor.System, listing.ShareId, "deal.completed",
            $"Affären genomförd: andelen överläts till {await NameAsync(db, i.MemberId, ct)}, pris: {i.AgreedPriceText ?? "ej angivet"}",
            i.MemberId, listing.Id, i.Id, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new([], new(MarketEventKind.Completed, listing.Id, notify.Distinct().ToList(), transferIds));
    }

    private async Task<ShareTransferResult> TransferWholeShareAsync(AppDbContext db, int shareId, int sellerId, int buyerId, DateOnly date,
        string? price, (DateOnly On, string? By) board, string note, bool markFormer, CancellationToken ct)
    {
        if (!await IsMainOwnerAsync(db, sellerId, shareId, ct))
            return ShareTransferResult.Fail("Säljaren är inte längre huvudägare till andelen. Kontakta föreningen.");
        // The whole share changes hands: the huvudägare and the co-owners leave. Städvecka rows (10) stay.
        var leaving = await db.Ownerships
            .Where(o => o.ShareId == shareId && o.Category != OwnerCategory.Excluded && o.MemberId != buyerId)
            .Select(o => o.MemberId).Distinct().ToListAsync(ct);
        return await ShareTransfers.TransferAsync(db, protector, new ShareTransferRequest
        {
            ShareId = shareId,
            LeavingMemberIds = [.. leaving],
            BuyerMemberId = buyerId,
            TransferredOn = date,
            PriceText = price,
            Note = note.Length > 200 ? note[..200] : note,
            BuyerCategory = OwnerCategory.Invoiced,
            MarkFormerWhenNoShares = markFormer,
            BoardApprovedOn = board.On,
            BoardApprovedBy = board.By,
        }, RecordedBy, ShareActor.System, ct);
    }

    private static List<int> CloseListing(ShareListing l, ListingStatus status)
    {
        var notify = new List<int>();
        l.Status = status;
        l.ClosedAtUtc = DateTime.UtcNow;
        foreach (var i in l.Interests.Where(x => Active.Contains(x.Status)))
        {
            Close(i, InterestStatus.Cancelled);
            notify.Add(i.MemberId);
        }
        return notify;
    }

    private static void Close(ShareInterest i, InterestStatus status)
    {
        i.Status = status;
        i.ClosedAtUtc = DateTime.UtcNow;
    }

    private static async Task<string> NameAsync(AppDbContext db, int memberId, CancellationToken ct) =>
        await db.Members.Where(m => m.Id == memberId).Select(m => (m.FirstName + " " + m.LastName).Trim()).SingleOrDefaultAsync(ct) ?? $"medlem {memberId}";

    private static Task<bool> IsMainOwnerAsync(AppDbContext db, int memberId, int shareId, CancellationToken ct) =>
        db.Ownerships.AnyAsync(o => o.ShareId == shareId && o.MemberId == memberId && SellerCategories.Contains(o.Category), ct);

    private static async Task<string> CodeAsync(AppDbContext db, int shareId, CancellationToken ct) =>
        await db.Shares.Where(s => s.Id == shareId).Select(s => s.SearchCode).SingleOrDefaultAsync(ct) ?? shareId.ToString();

    private static async Task<List<MarketShare>> SharesAsync(AppDbContext db, IEnumerable<int> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return (await db.Shares.AsNoTracking().Where(s => list.Contains(s.Id)).Include(s => s.Weeks).ToListAsync(ct))
            .Select(s => new MarketShare(s.Id, s.SearchCode, s.House, s.Weeks.Select(w => w.WeekNumber).Order().ToList(), s.SharePercent, s.WeekCount))
            .OrderBy(s => s.House).ThenBy(s => s.Weeks.FirstOrDefault())
            .ToList();
    }

    private static async Task<List<MarketListingView>> ViewsAsync(AppDbContext db, int memberId, List<ShareListing> listings, CancellationToken ct)
    {
        var shareIds = listings.Select(l => l.ShareId).Concat(listings.SelectMany(l => l.Interests).Where(i => i.OfferedShareId != null)
            .Select(i => i.OfferedShareId!.Value));
        var shares = (await SharesAsync(db, shareIds, ct)).ToDictionary(s => s.ShareId);
        var memberIds = listings.Select(l => l.SellerMemberId).Concat(listings.SelectMany(l => l.Interests).Select(i => i.MemberId)).Distinct().ToList();
        var members = await db.Members.AsNoTracking().Where(m => memberIds.Contains(m.Id))
            .Select(m => new { m.Id, m.FirstName, m.LastName, m.Email, m.MobilePhone, m.Phone })
            .ToDictionaryAsync(m => m.Id, ct);
        string Name(int id) => members.TryGetValue(id, out var m) ? $"{m.FirstName} {m.LastName}".Trim() : "";
        MarketContact Contact(int id) => members.TryGetValue(id, out var m)
            ? new MarketContact($"{m.FirstName} {m.LastName}".Trim(), m.Email, m.MobilePhone ?? m.Phone) : new MarketContact("", null, null);

        MarketInterestView View(ShareInterest i, bool showContact) => new(i.Id, i.MemberId, Name(i.MemberId),
            i.OfferedShareId is int o && shares.TryGetValue(o, out var os) ? os : null, i.PriceText, i.Message, i.AgreedPriceText, i.Status,
            i.CreatedAtUtc, i.BuyerConfirmedAtUtc != null, i.SellerConfirmedAtUtc != null,
            showContact && i.Status is InterestStatus.Accepted or InterestStatus.Completed ? Contact(i.MemberId) : null,
            i.BoardApprovedAtUtc != null, i.BoardDeclineReason);

        // Only the parties of an ongoing deal are told that the share has unpaid fees (stadgar § 25).
        var dealShares = listings.Where(l => l.Status == ListingStatus.Reserved).Select(l => l.ShareId).ToList();
        var unpaid = (await db.Invoices.AsNoTracking().Where(x => x.PaidOn == null && x.Ownership!.ShareId != null && dealShares.Contains(x.Ownership.ShareId!.Value))
            .Select(x => x.Ownership!.ShareId!.Value).Distinct().ToListAsync(ct)).ToHashSet();

        var result = new List<MarketListingView>();
        foreach (var l in listings)
        {
            if (!shares.TryGetValue(l.ShareId, out var share)) continue;
            var mine = l.SellerMemberId == memberId;
            var my = l.Interests.Where(i => i.MemberId == memberId).OrderByDescending(i => i.Id).FirstOrDefault();
            var dealWithMe = my?.Status is InterestStatus.Accepted or InterestStatus.Completed;
            result.Add(new MarketListingView(l.Id, l.Kind, share, l.PriceText, l.Description, l.Status, l.CreatedAtUtc, mine,
                my is null ? null : View(my, false),
                // Only the owner sees who else is interested.
                mine ? l.Interests.OrderBy(i => i.Status == InterestStatus.Accepted ? 0 : i.Status == InterestStatus.Pending ? 1 : 2)
                           .ThenBy(i => i.CreatedAtUtc).Select(i => View(i, true)).ToList() : [],
                dealWithMe ? Contact(l.SellerMemberId) : null,
                (mine || my?.Status == InterestStatus.Accepted) && unpaid.Contains(l.ShareId)));
        }
        return result;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static void Check(List<string> errors, string label, string? value, int max)
    {
        if (value is not null && value.Trim().Length > max) errors.Add($"{label} får vara högst {max} tecken.");
    }
}

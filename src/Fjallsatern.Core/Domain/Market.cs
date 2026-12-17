namespace Fjallsatern.Core.Domain;

public enum ListingKind
{
    /// <summary>Till salu.</summary>
    Sale = 0,
    /// <summary>Byte mot en annan andel, eventuellt med mellanskillnad.</summary>
    Swap = 1,
}

public enum ListingStatus
{
    /// <summary>Utlagd: members can register interest.</summary>
    Open = 0,
    /// <summary>The owner has accepted an interest; waiting for both to confirm that the deal is done.</summary>
    Reserved = 1,
    Completed = 2,
    Withdrawn = 3,
}

public enum InterestStatus
{
    Pending = 0,
    /// <summary>Accepted by the owner; both parties now confirm when the payment is done.</summary>
    Accepted = 1,
    Declined = 2,
    /// <summary>Withdrawn by the member who registered it.</summary>
    Withdrawn = 3,
    Completed = 4,
    /// <summary>Closed because the listing was withdrawn, sold to someone else or the deal was cancelled.</summary>
    Cancelled = 5,
    /// <summary>The board did not approve the transfer (stadgar § 27); the listing opened again.</summary>
    BoardDeclined = 6,
}

/// <summary>A share that its huvudägare has put up for sale or for swap.</summary>
public class ShareListing
{
    public int Id { get; set; }
    public ListingKind Kind { get; set; }
    public int ShareId { get; set; }
    public Share? Share { get; set; }
    public int SellerMemberId { get; set; }
    public Member? Seller { get; set; }

    /// <summary>Asking price (or for a swap the mellanskillnad) as typed, e.g. "150 000 kr" or "Jag betalar 10 000".</summary>
    public string? PriceText { get; set; }
    public decimal? Price { get; set; }
    public string? Description { get; set; }

    public ListingStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ClosedAtUtc { get; set; }

    public List<ShareInterest> Interests { get; set; } = [];
}

/// <summary>A member's interest in a listing: a bid to buy, or for a swap the share they offer in exchange.</summary>
public class ShareInterest
{
    public int Id { get; set; }
    public int ListingId { get; set; }
    public ShareListing? Listing { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }

    /// <summary>For a swap: the share the interested member gives in exchange (they must be its huvudägare).</summary>
    public int? OfferedShareId { get; set; }
    public Share? OfferedShare { get; set; }

    /// <summary>The member's offer, as typed. Empty means the listing's price.</summary>
    public string? PriceText { get; set; }
    public string? Message { get; set; }

    /// <summary>The price both agreed on, fixed when the owner accepts.</summary>
    public string? AgreedPriceText { get; set; }

    public InterestStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? AcceptedAtUtc { get; set; }
    /// <summary>
    /// When the board approved the transfer and the buyer as member (stadgar § 5 and § 27). The parties can only
    /// confirm that the deal is done after this.
    /// </summary>
    public DateTime? BoardApprovedAtUtc { get; set; }
    /// <summary>Who in the board (or which administrator) approved or declined.</summary>
    public string? BoardDecidedBy { get; set; }
    /// <summary>Why the board declined, shown to the parties.</summary>
    public string? BoardDeclineReason { get; set; }
    /// <summary>The interested member (buyer) confirms that they have paid / the deal is done.</summary>
    public DateTime? BuyerConfirmedAtUtc { get; set; }
    /// <summary>The owner (seller) confirms that they have been paid / the deal is done.</summary>
    public DateTime? SellerConfirmedAtUtc { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
}

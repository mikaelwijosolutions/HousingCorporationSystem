namespace Fjallsatern.Core.Domain;

/// <summary>
/// Ägarkategori codes from Access. The field's description in Access reads
/// "10 = städvecka, 11 = huvudägare, 12 = medägare, 22 = BRFFS".
/// </summary>
public enum OwnerCategory
{
    Unknown = 0,
    /// <summary>10: städvecka (cleaning week); left out of member lists.</summary>
    Excluded = 10,
    /// <summary>11: huvudägare, the owner who is invoiced the annual fee.</summary>
    Invoiced = 11,
    /// <summary>12: medägare (co-owner), not invoiced.</summary>
    CoOwner = 12,
    /// <summary>22: BRFFS, the association's own weeks.</summary>
    Arrival = 22,
}

/// <summary>A member's ownership of a share (Access: Ägare).</summary>
public class Ownership
{
    public int Id { get; set; }
    public int MemberId { get; set; }
    public Member? Member { get; set; }

    /// <summary>Null when the Access row pointed at a share code that does not exist.</summary>
    public int? ShareId { get; set; }
    public Share? Share { get; set; }

    /// <summary>The original Sök code, kept for traceability.</summary>
    public string SearchCode { get; set; } = "";

    public OwnerCategory Category { get; set; }
    /// <summary>
    /// Not used for anything: the number of owners is always counted from the owner rows. Access's typed
    /// "Antal ägare" was often out of date and is no longer imported or compared; transfers still note the count.
    /// </summary>
    public int? OwnerCount { get; set; }
    public DateOnly? PurchasedOn { get; set; }
    public string? Seller { get; set; }
    /// <summary>Price as typed in Access; often a word such as "gåva" or "överlåtelse".</summary>
    public string? PriceText { get; set; }
    /// <summary>Amount parsed from <see cref="PriceText"/> when it holds a number, e.g. "15 000:-".</summary>
    public decimal? Price { get; set; }
    public bool IsPledged { get; set; }
    public string? PledgeHolder { get; set; }
    public string? Note { get; set; }
    public bool UnderInvestigation { get; set; }

    /// <summary>Set by the import when the row needs a human look (missing member/share, blank category).</summary>
    public bool NeedsReview { get; set; }

    public List<Invoice> Invoices { get; set; } = [];
}

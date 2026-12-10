namespace Fjallsatern.Core.Domain;

/// <summary>
/// History of a sold or transferred share: one row per owner who left the share. Access only kept the
/// seller's Ägar-id in Säljare on the buyer's row; this keeps who, when, price and who recorded it.
/// Names are copied so the history reads the same if a member is later changed or removed.
/// </summary>
public class OwnershipTransfer
{
    public int Id { get; set; }

    public int? ShareId { get; set; }
    public string SearchCode { get; set; } = "";

    public int FromMemberId { get; set; }
    public string FromName { get; set; } = "";
    public OwnerCategory FromCategory { get; set; }

    public int ToMemberId { get; set; }
    public string ToName { get; set; } = "";
    public OwnerCategory ToCategory { get; set; }

    /// <summary>Tillträdesdag: the date the buyer takes over the share.</summary>
    public DateOnly TransferredOn { get; set; }
    public string? PriceText { get; set; }
    public decimal? Price { get; set; }
    public string? Note { get; set; }

    public DateTime RecordedAtUtc { get; set; }
    public string? RecordedBy { get; set; }
}

namespace Fjallsatern.Core.Domain;

public enum RentalOfferStatus
{
    /// <summary>Utlagd: shown on the public page "Hyr en vecka".</summary>
    Open = 0,
    /// <summary>An administrator has approved a rental of the week.</summary>
    Rented = 1,
    /// <summary>The owner took it back before it was rented.</summary>
    Withdrawn = 2,
}

/// <summary>
/// Uthyrningsuppdrag: an owner who is not using a week lets the association rent it out that year.
/// The association's own weeks (category 22, BRFFS) are put out the same way, by an administrator; only offered weeks are public.
/// </summary>
public class RentalOffer
{
    public int Id { get; set; }

    public int ShareWeekId { get; set; }
    public ShareWeek? ShareWeek { get; set; }

    /// <summary>Denormalised from the share-week, so the member filter is a single ownership check.</summary>
    public int ShareId { get; set; }

    /// <summary>Week-numbering year of the stay (see ArrivalService.DatesOf).</summary>
    public int Year { get; set; }

    /// <summary>The owner who put the week out; null when an administrator did it for them.</summary>
    public int? OfferedByMemberId { get; set; }
    public string? OfferedBy { get; set; }
    public string? Note { get; set; }

    public RentalOfferStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
}

public enum RentalRequestStatus
{
    /// <summary>Waiting for an administrator.</summary>
    Pending = 0,
    Approved = 1,
    Declined = 2,
}

/// <summary>
/// Intresseanmälan from the public page: someone (an outsider, or an owner without a login) wants to rent
/// one or more weeks. Linked to the member with the same personnummer, or to a new temporary member.
/// The person's details are kept as they were sent, so an existing member's register data is never
/// overwritten by an anonymous form.
/// </summary>
public class RentalRequest
{
    public int Id { get; set; }

    public int MemberId { get; set; }
    public Member? Member { get; set; }

    /// <summary>True when the request created the member (no one in the register had the personnummer).</summary>
    public bool CreatedMember { get; set; }

    /// <summary>
    /// Whether a login was created or already existed for the member. False when the sent e-mail differs from
    /// the e-mail of an existing member: then no login is made from the anonymous form, see <see cref="Remark"/>.
    /// </summary>
    public bool LoginReady { get; set; }

    /// <summary>Something an administrator should look at, e.g. that the e-mail differs from the register.</summary>
    public string? Remark { get; set; }

    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? StreetAddress { get; set; }
    public string? PostalAddress { get; set; }
    public string Email { get; set; } = "";
    public string MobilePhone { get; set; } = "";
    public string? Phone { get; set; }
    public int? Guests { get; set; }
    public string? Message { get; set; }

    /// <summary>When the person ticked that they accept the personal data policy (GDPR), and which text it was.</summary>
    public DateTime GdprAcceptedAtUtc { get; set; }
    public string GdprVersion { get; set; } = "";

    public RentalRequestStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    public DateTime? DecidedAtUtc { get; set; }
    public string? DecidedBy { get; set; }
    /// <summary>The explanation sent to the person with the decision.</summary>
    public string? DecisionNote { get; set; }
    /// <summary>The rent to pay for the approved weeks (kr).</summary>
    public decimal? Fee { get; set; }
    /// <summary>When an administrator marked the fee as paid.</summary>
    public DateOnly? PaidOn { get; set; }

    public List<RentalRequestWeek> Weeks { get; set; } = [];

    public string FullName => $"{FirstName} {LastName}".Trim();
}

public enum RentalWeekStatus
{
    Pending = 0,
    /// <summary>Booked: the week shows on the renter's Mina sidor, where they send the arrival notice.</summary>
    Approved = 1,
    Declined = 2,
}

/// <summary>One house-week in a request. An approved one is the booking: at most one per house-week and year.</summary>
public class RentalRequestWeek
{
    public int Id { get; set; }

    public int RequestId { get; set; }
    public RentalRequest? Request { get; set; }

    /// <summary>Denormalised from the request, so the member filter needs no join.</summary>
    public int MemberId { get; set; }

    public int ShareWeekId { get; set; }
    public ShareWeek? ShareWeek { get; set; }
    public int ShareId { get; set; }
    public int Year { get; set; }

    /// <summary>The offer the week came from (null only on requests made before every week needed an offer).</summary>
    public int? OfferId { get; set; }

    public RentalWeekStatus Status { get; set; }
}

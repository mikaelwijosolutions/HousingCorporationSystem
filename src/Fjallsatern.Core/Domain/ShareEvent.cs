namespace Fjallsatern.Core.Domain;

/// <summary>
/// Audit log of everything done with a share: listings, interests, accepted deals, confirmations, transfers and
/// co-owners, with who did it and, when an administrator acted for a member, for whom. Administrators only.
/// </summary>
public class ShareEvent
{
    public long Id { get; set; }
    public int? ShareId { get; set; }
    public string? SearchCode { get; set; }
    public int? ListingId { get; set; }
    public int? InterestId { get; set; }

    /// <summary>Short code, e.g. "listing.created", "interest.accepted", "transfer".</summary>
    public string Action { get; set; } = "";
    /// <summary>What happened, in Swedish.</summary>
    public string Description { get; set; } = "";

    /// <summary>The member the action was done as (the owner, the interested member, the seller...).</summary>
    public int? MemberId { get; set; }
    public string? MemberName { get; set; }

    /// <summary>The login that did it (e-mail or BankID name), or "Marknadsplatsen" for automatic steps.</summary>
    public string? Actor { get; set; }
    /// <summary>True when an administrator did it on behalf of the member.</summary>
    public bool ByAdministrator { get; set; }

    public DateTime AtUtc { get; set; }
}

/// <summary>Who is doing a marketplace or ownership action.</summary>
public sealed record ShareActor(string? Name, bool IsAdministrator)
{
    public static readonly ShareActor System = new("Marknadsplatsen", false);
}

namespace Fjallsatern.Core.Domain;

public enum CoOwnerChangeKind { Add = 0, Remove = 1 }

/// <summary>
/// A huvudägare's (11) request on Mina sidor to add a delägare (12) to their share, or to remove one. Ownership
/// matters for KU55 and the bostadsrättsregister, so Systemadmin or Administratör approves it first (Mikael,
/// 2026-12-14). On approval an added delägare with an e-mail address is invited to log in.
/// </summary>
public class CoOwnerChangeRequest
{
    public int Id { get; set; }
    public CoOwnerChangeKind Kind { get; set; }

    public int ShareId { get; set; }
    public Share? Share { get; set; }

    /// <summary>The huvudägare who sent it; they see their own requests on Mina sidor.</summary>
    public int RequestedByMemberId { get; set; }
    public Member? RequestedByMember { get; set; }

    /// <summary>Remove: the delägare to take off the share. Add: the member the approval added (or reused).</summary>
    public int? CoOwnerMemberId { get; set; }

    // Add: the new delägare's details as the huvudägare typed them.
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? PersonalNumberEncrypted { get; set; }
    public string? PersonalNumberLookup { get; set; }
    public string? StreetAddress { get; set; }
    public string? PostalAddress { get; set; }
    public string? Email { get; set; }
    public string? MobilePhone { get; set; }

    public ChangeRequestStatus Status { get; set; }
    public DateTime RequestedAtUtc { get; set; }
    public string? RequestedBy { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public string? DecidedBy { get; set; }
    /// <summary>Why it was turned down, shown to the huvudägare.</summary>
    public string? DecisionNote { get; set; }

    public string FullName => $"{FirstName} {LastName}".Trim();
}

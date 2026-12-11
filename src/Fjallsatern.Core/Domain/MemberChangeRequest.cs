namespace Fjallsatern.Core.Domain;

public enum ChangeRequestStatus { Pending = 0, Applied = 1, Rejected = 2 }

/// <summary>
/// A member's own change of their contact details on Mina sidor, waiting for Systemadmin or Administratör to
/// apply it. Holds the whole set of requested values; what is current is read from the member when shown.
/// One pending request per member: sending again replaces it.
/// </summary>
public class MemberChangeRequest
{
    public int Id { get; set; }

    public int MemberId { get; set; }
    public Member? Member { get; set; }

    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? StreetAddress { get; set; }
    public string? PostalAddress { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? MobilePhone { get; set; }

    public ChangeRequestStatus Status { get; set; }

    public DateTime RequestedAtUtc { get; set; }
    /// <summary>The member's name, or the login that sent it.</summary>
    public string? RequestedBy { get; set; }

    public DateTime? DecidedAtUtc { get; set; }
    public string? DecidedBy { get; set; }
    /// <summary>Why it was turned down, shown to the member.</summary>
    public string? DecisionNote { get; set; }
}

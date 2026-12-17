namespace Fjallsatern.Core.Domain;

public enum MemberStatus { Active = 0, Former = 1 }

/// <summary>A person registered in the association (Access: Medlem and FD_medlem).</summary>
public class Member
{
    public int Id { get; set; }

    /// <summary>The 5-letter owner code from Access (Ägarid). Unique.</summary>
    public string MemberCode { get; set; } = "";

    /// <summary>Personnummer, encrypted with <see cref="Security.IFieldProtector"/>.</summary>
    public string? PersonalNumberEncrypted { get; set; }

    /// <summary>Keyed hash of the normalised personnummer, used to match a BankID login.</summary>
    public string? PersonalNumberLookup { get; set; }

    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? CareOf { get; set; }
    public string? StreetAddress { get; set; }
    public string? PostalAddress { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? WorkPhone { get; set; }
    public string? MobilePhone { get; set; }

    /// <summary>Bank account (Kontonummer), encrypted.</summary>
    public string? BankAccountEncrypted { get; set; }

    public bool IsBoardMember { get; set; }
    /// <summary>
    /// When the member approved e-mail as the way to receive kallelse to föreningsstämma (stadgar § 17: only members who
    /// actively approved it may be called by e-mail; everyone else gets a letter). Null = by post.
    /// </summary>
    public DateTime? NoticeByEmailSince { get; set; }

    /// <summary>The customer's unique id (a GUID) in Spiris, once the member is linked to a customer there.</summary>
    public string? SpirisCustomerId { get; set; }

    /// <summary>The customer number in Spiris, kept for display; <see cref="SpirisCustomerId"/> is the link.</summary>
    public string? SpirisCustomerNumber { get; set; }
    public MemberStatus Status { get; set; }

    /// <summary>
    /// Tillfällig medlem: created by a rental request from someone not in the register. Owns nothing; can log in
    /// to follow the request and send the arrival notice for weeks they rent.
    /// </summary>
    public bool IsTemporary { get; set; }

    public List<Ownership> Ownerships { get; set; } = [];

    public string FullName => $"{FirstName} {LastName}".Trim();
}

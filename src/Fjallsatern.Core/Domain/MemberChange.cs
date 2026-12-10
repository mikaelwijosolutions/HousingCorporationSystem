namespace Fjallsatern.Core.Domain;

/// <summary>
/// Change log for members: one row per changed field, with who changed it and when. Written automatically by
/// <see cref="Data.AppDbContext"/> whenever a member is saved. Personnummer and bank account are logged only as
/// changed, never with their values. Administrators only.
/// </summary>
public class MemberChange
{
    public long Id { get; set; }

    /// <summary>No foreign key, so the log survives if the member is removed.</summary>
    public int MemberId { get; set; }
    public string? MemberName { get; set; }

    /// <summary>The field in Swedish, e.g. "E-post", or "Medlem" when the member was created or removed.</summary>
    public string Field { get; set; } = "";
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }

    /// <summary>The login that made the change, or null for the system (import, BankID matching).</summary>
    public string? Actor { get; set; }

    public DateTime AtUtc { get; set; }
}

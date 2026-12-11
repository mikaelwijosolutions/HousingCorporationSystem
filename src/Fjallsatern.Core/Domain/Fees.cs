namespace Fjallsatern.Core.Domain;

/// <summary>The year's fee parameters (Access: Paras). One row per year so history is kept.</summary>
public class FeeYear
{
    public int Year { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal PricePerWeek { get; set; }
    /// <summary>
    /// Fv from Access: förmögenhetsvärde PER CABIN for the old wealth report (share % of cabin x Fv). Kept for history only;
    /// wealth tax was abolished in 2007 and the yearly statement of share values from the 2009 assessment.
    /// </summary>
    public decimal WealthBase { get; set; }
    public decimal ReminderFee1 { get; set; }
    public decimal ReminderFee2 { get; set; }
    public decimal ReminderFee3 { get; set; }
}

/// <summary>Annual fee invoice for one ownership and year. Replaces the Betalt/Avgift 1-3 flags.</summary>
public class Invoice
{
    public int Id { get; set; }
    public int OwnershipId { get; set; }
    public Ownership? Ownership { get; set; }

    /// <summary>Denormalised owner, so per-member filtering is a single column check.</summary>
    public int MemberId { get; set; }
    public Member? Member { get; set; }

    public int Year { get; set; }
    public int Weeks { get; set; }
    public decimal Amount { get; set; }
    public DateOnly DueDate { get; set; }
    public DateOnly? PaidOn { get; set; }
    /// <summary>0 = none sent, 1-3 = reminder sent.</summary>
    public int ReminderLevel { get; set; }

    public bool IsPaid => PaidOn is not null;
}

/// <summary>Other contacts (Access: Övriga).</summary>
public class Contact
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? CareOf { get; set; }
    public string? StreetAddress { get; set; }
    public string? PostalAddress { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public bool IsBoardMember { get; set; }
}

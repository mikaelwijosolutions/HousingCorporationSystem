namespace Fjallsatern.Core.Domain;

public enum ArrivalStatus
{
    /// <summary>No answer yet. Never stored: a missing <see cref="ArrivalNotice"/> row means this.</summary>
    NotAnswered = 0,
    Coming = 1,
    NotComing = 2,
}

/// <summary>
/// An owner's answer to "are you using your week this year?" for one house-week of a share.
/// New in the web app: Access had no such field. Weeks follow ISO 8601 week numbering.
/// </summary>
public class ArrivalNotice
{
    public int Id { get; set; }

    public int ShareWeekId { get; set; }
    public ShareWeek? ShareWeek { get; set; }

    /// <summary>Denormalised from the share-week, so the member filter is a single ownership check.</summary>
    public int ShareId { get; set; }

    /// <summary>ISO week-numbering year.</summary>
    public int Year { get; set; }

    public ArrivalStatus Status { get; set; }

    /// <summary>Free text, e.g. "Kommer lördag kväll, 4 personer" or "Uthyrd till ...". The message on the arrival form.</summary>
    public string? Note { get; set; }

    // Ankomstanmälan details (the form that used to be on fjallsatern.se). All optional: a plain
    // "Vi kommer" from Mina sidor or staff leaves them empty.

    /// <summary>Who is arriving: the owner, or e.g. a tenant or relative using the week.</summary>
    public string? GuestName { get; set; }
    public string? ContactEmail { get; set; }
    public string? ContactPhone { get; set; }
    /// <summary>Number of people staying in the house.</summary>
    public int? Guests { get; set; }
    /// <summary>Car registration number(s), for the parking.</summary>
    public string? CarRegistration { get; set; }
    public bool? Pets { get; set; }
    /// <summary>Linen sets ordered (sheets, pillowcase, towels), returned to reception.</summary>
    public int LinenSets { get; set; }
    /// <summary>Firewood cartons ordered, collected at the service house at check-in.</summary>
    public int FirewoodCartons { get; set; }

    /// <summary>Final cleaning by the association at check-out, ordered with the arrival notice (or later during the stay).</summary>
    public bool CleaningOrdered { get; set; }
    /// <summary>When the cleaning was last ordered or cancelled.</summary>
    public DateTime? CleaningChangedAtUtc { get; set; }
    /// <summary>When the "order cleaning before …" reminder was e-mailed. Sent at most once per stay.</summary>
    public DateTime? CleaningReminderSentAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>Display name of whoever answered: the member, or staff who took the call.</summary>
    public string? UpdatedBy { get; set; }

    /// <summary>Set when a member answered themselves; null when staff registered it.</summary>
    public int? UpdatedByMemberId { get; set; }

    /// <summary>
    /// When an administrator ticked it off in the arrival inbox. Cleared every time a member sends or changes
    /// their answer, so it shows up again; set straight away when staff registered it themselves.
    /// </summary>
    public DateTime? SeenAtUtc { get; set; }
    public string? SeenBy { get; set; }
}

/// <summary>
/// "Utcheckning": the guest confirms on leaving that the key is back, the fireplace is clean,
/// everything is paid and the final cleaning is done or booked. One per house-week and ISO year.
/// </summary>
public class CheckOutReport
{
    public int Id { get; set; }

    public int ShareWeekId { get; set; }
    public ShareWeek? ShareWeek { get; set; }

    /// <summary>Denormalised from the share-week, so the member filter is a single ownership check.</summary>
    public int ShareId { get; set; }

    /// <summary>ISO week-numbering year.</summary>
    public int Year { get; set; }

    public bool KeyReturned { get; set; }
    public bool FireplaceCleaned { get; set; }
    /// <summary>Firewood, cleaning, purchases at reception and other rentals are paid.</summary>
    public bool EverythingPaid { get; set; }
    /// <summary>Final cleaning done, or booked with the association.</summary>
    public bool FinalCleaningDone { get; set; }

    /// <summary>Anything missing or in need of repair in the house.</summary>
    public string? Message { get; set; }

    public string? GuestName { get; set; }
    public string? ContactEmail { get; set; }
    public string? ContactPhone { get; set; }

    public DateTime SubmittedAtUtc { get; set; }
    public string? SubmittedBy { get; set; }
    /// <summary>Set when a member submitted it; null when staff registered it.</summary>
    public int? SubmittedByMemberId { get; set; }
}

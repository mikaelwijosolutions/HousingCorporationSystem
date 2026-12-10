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

    /// <summary>Free text, e.g. "Kommer lördag kväll, 4 personer" or "Uthyrd till ...".</summary>
    public string? Note { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>Display name of whoever answered: the member, or staff who took the call.</summary>
    public string? UpdatedBy { get; set; }

    /// <summary>Set when a member answered themselves; null when staff registered it.</summary>
    public int? UpdatedByMemberId { get; set; }
}

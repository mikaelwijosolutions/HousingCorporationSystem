namespace Fjallsatern.Core.Domain;

/// <summary>A timeshare: one house and 1-4 weeks (Access: Andel).</summary>
public class Share
{
    /// <summary>Andelsid from Access, kept as the key.</summary>
    public int Id { get; set; }
    public int House { get; set; }

    /// <summary>The 10-digit house+weeks code (Sök) that Access uses to link owners to shares.</summary>
    public string SearchCode { get; set; } = "";

    /// <summary>
    /// Andelsprocent: the share's part of its cabin, which is the bostadsrätt (stadgarna § 2, § 22). It is the weeks'
    /// value points / the cabin's points (895), so each cabin sums to 100 %. Not a part of the association.
    /// </summary>
    public decimal SharePercent { get; set; }
    public int WeekCount { get; set; }

    public List<ShareWeek> Weeks { get; set; } = [];
    public List<Ownership> Ownerships { get; set; } = [];
}

/// <summary>One house-week of a share (Access: Veckolista).</summary>
public class ShareWeek
{
    public int Id { get; set; }
    public int ShareId { get; set; }
    public Share? Share { get; set; }
    public int House { get; set; }
    public int WeekNumber { get; set; }
    public Week? Week { get; set; }
}

/// <summary>Week of the year with its value points (Access: Vecka).</summary>
public class Week
{
    public int Number { get; set; }
    public decimal ValuePoints { get; set; }
}

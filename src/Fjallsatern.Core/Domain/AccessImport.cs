namespace Fjallsatern.Core.Domain;

/// <summary>
/// What the Access database held for one record the last time it was compared and decided on. Only a keyed hash
/// of the values is stored, never the values. A later Access file whose record has the same hash has not changed
/// there, so nothing is proposed for it even if the record has since been changed in this app.
/// </summary>
public class AccessImportBaseline
{
    public int Id { get; set; }
    /// <summary>"member", "share", "ownership", "week", "feeyear" or "contact".</summary>
    public string Kind { get; set; } = "";
    /// <summary>The record's key in Access, e.g. the Ägarid, the Andelsid or "Sök|Ägarid".</summary>
    public string Key { get; set; } = "";
    public string Hash { get; set; } = "";
    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>Log of every change from Access that a Systemadmin approved or rejected.</summary>
public class AccessImportDecision
{
    public long Id { get; set; }
    public string Kind { get; set; } = "";
    public string Key { get; set; } = "";
    /// <summary>What it was, in Swedish, e.g. "Ny medlem: Anna Andersson (annaa)".</summary>
    public string Title { get; set; } = "";
    /// <summary>The changed fields. Personnummer and bank account are only named, never shown.</summary>
    public string? Details { get; set; }
    public bool Applied { get; set; }
    public string? FileName { get; set; }
    public string? Actor { get; set; }
    public DateTime AtUtc { get; set; }
}

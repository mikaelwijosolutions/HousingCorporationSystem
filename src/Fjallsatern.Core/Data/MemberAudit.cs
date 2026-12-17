using Fjallsatern.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Data;

/// <summary>
/// Writes <see cref="MemberChange"/> rows for every change to a <see cref="Member"/>, whatever page or service
/// made it. Called by <see cref="AppDbContext"/> on each save.
/// </summary>
internal sealed class MemberAudit
{
    /// <summary>Swedish names of the logged fields, in the order the member form shows them.</summary>
    private static readonly Dictionary<string, string> Labels = new()
    {
        [nameof(Member.MemberCode)] = "Ägar-id",
        [nameof(Member.FirstName)] = "Förnamn",
        [nameof(Member.LastName)] = "Efternamn",
        [nameof(Member.CareOf)] = "c/o",
        [nameof(Member.StreetAddress)] = "Adress",
        [nameof(Member.PostalAddress)] = "Postadress",
        [nameof(Member.Email)] = "E-post",
        [nameof(Member.Phone)] = "Telefon",
        [nameof(Member.WorkPhone)] = "Telefon arbete",
        [nameof(Member.MobilePhone)] = "Mobil",
        [nameof(Member.PersonalNumberEncrypted)] = "Personnummer",
        [nameof(Member.BankAccountEncrypted)] = "Konto",
        [nameof(Member.IsBoardMember)] = "Sitter i styrelsen",
        [nameof(Member.NoticeByEmailSince)] = "Kallelse via e-post godkänd",
        [nameof(Member.Status)] = "Status",
        [nameof(Member.IsTemporary)] = "Tillfällig medlem",
        [nameof(Member.SpirisCustomerId)] = "Kund-ID i Spiris",
        [nameof(Member.SpirisCustomerNumber)] = "Kundnummer i Spiris",
    };

    /// <summary>Encrypted fields: only that they changed is logged, never the value.</summary>
    private static readonly HashSet<string> Sensitive =
        [nameof(Member.PersonalNumberEncrypted), nameof(Member.BankAccountEncrypted)];

    /// <summary>Follows the personnummer, which is logged already.</summary>
    private static readonly HashSet<string> Skipped = [nameof(Member.PersonalNumberLookup), nameof(Member.Id)];

    private readonly List<Member> _created = [];

    /// <summary>Adds rows for changed and removed members now, and remembers new ones until they have an id.</summary>
    public static MemberAudit Collect(AppDbContext db)
    {
        var audit = new MemberAudit();
        if (db.ChangeTracker.AutoDetectChangesEnabled) db.ChangeTracker.DetectChanges();
        var entries = db.ChangeTracker.Entries<Member>().ToList();
        if (entries.Count == 0) return audit;
        var now = DateTime.UtcNow;
        foreach (var e in entries)
        {
            switch (e.State)
            {
                case EntityState.Added:
                    audit._created.Add(e.Entity);
                    break;
                case EntityState.Deleted:
                    db.MemberChanges.Add(Row(db, e.Entity, "Medlem", $"{e.Entity.FullName} ({e.Entity.MemberCode})", "Borttagen", now));
                    break;
                case EntityState.Modified:
                    foreach (var p in e.Properties.Where(p => p.IsModified && !Skipped.Contains(p.Metadata.Name)))
                    {
                        if (Equals(p.OriginalValue, p.CurrentValue)) continue;
                        var name = p.Metadata.Name;
                        var label = Labels.GetValueOrDefault(name, name);
                        db.MemberChanges.Add(Sensitive.Contains(name)
                            ? Row(db, e.Entity, label, null,
                                  p.OriginalValue is null ? "Tillagt" : p.CurrentValue is null ? "Borttaget" : "Ändrat", now)
                            : Row(db, e.Entity, label, Format(p.OriginalValue), Format(p.CurrentValue), now));
                    }
                    break;
            }
        }
        return audit;
    }

    /// <summary>After the save: adds "created" rows for the new members. True if there is something to save.</summary>
    public bool AddCreated(AppDbContext db)
    {
        var now = DateTime.UtcNow;
        var added = false;
        foreach (var m in _created.Where(m => m.Id != 0 && db.Entry(m).State != EntityState.Added))
        {
            db.MemberChanges.Add(Row(db, m, "Medlem", null, $"Ny medlem: {m.FullName} ({m.MemberCode})", now));
            added = true;
        }
        return added;
    }

    private static MemberChange Row(AppDbContext db, Member m, string field, string? oldValue, string? newValue, DateTime now) => new()
    {
        MemberId = m.Id,
        MemberName = Cut(m.FullName, 130),
        Field = Cut(field, 60)!,
        OldValue = Cut(oldValue, 300),
        NewValue = Cut(newValue, 300),
        Actor = Cut(db.Actor, 256),
        AtUtc = now,
    };

    private static string? Format(object? value) => value switch
    {
        null => null,
        bool b => b ? "Ja" : "Nej",
        DateTime d => "Ja, från " + d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        MemberStatus s => s == MemberStatus.Former ? "Tidigare medlem" : "Aktiv",
        string { Length: 0 } => null,
        _ => value.ToString(),
    };

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}

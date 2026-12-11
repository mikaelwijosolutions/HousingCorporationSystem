using System.Globalization;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services.AccessSync;

/// <summary>What kind of record a change is about, in the order changes are applied.</summary>
public enum AccessChangeKind { Week = 0, Share = 1, Member = 2, Ownership = 3, FeeYear = 4, Contact = 5 }

public enum AccessChangeType { Added, Changed, Removed }

/// <summary>One field that differs. Personnummer and bank account never carry their values here.</summary>
public sealed record AccessFieldDiff(string Label, string? AppValue, string? AccessValue, bool Sensitive, bool ChangedInApp);

/// <summary>A difference between the Access file and the app, waiting for a Systemadmin to approve or reject it.</summary>
public sealed class AccessChange
{
    public AccessChangeKind Kind { get; init; }
    public AccessChangeType Type { get; init; }
    /// <summary>The record's key in Access (Ägarid, Andelsid, "andel|Ägarid", week, year or contact id).</summary>
    public string Key { get; init; } = "";
    public string Id => KindCode(Kind) + ":" + Key;
    /// <summary>Swedish heading, e.g. "Ändrad medlem: Anna Andersson (annaa)".</summary>
    public string Title { get; init; } = "";
    public List<AccessFieldDiff> Fields { get; init; } = [];

    /// <summary>True when the record has also been changed in this app, so applying would overwrite that.</summary>
    public bool Conflict { get; set; }
    public string? ConflictReason { get; set; }

    /// <summary>A change that must be applied first (e.g. the new member of a new ownership row).</summary>
    public string? DependsOn { get; set; }
    public bool CanApply { get; set; } = true;
    public string? CannotApplyReason { get; set; }

    /// <summary>Hash of the Access record, saved as the new baseline once decided. Null when the record was removed.</summary>
    internal string? AccessHash { get; init; }
    internal object? Access { get; init; }
    /// <summary>The app's record id (member id, ownership id, share id...), when it exists.</summary>
    internal int? AppId { get; init; }
    /// <summary>The app's field values when compared (sensitive ones hashed), to notice edits made in between.</summary>
    internal string? AppFingerprint { get; init; }

    internal static string KindCode(AccessChangeKind k) => k switch
    {
        AccessChangeKind.Member => "member",
        AccessChangeKind.Share => "share",
        AccessChangeKind.Ownership => "ownership",
        AccessChangeKind.Week => "week",
        AccessChangeKind.FeeYear => "feeyear",
        _ => "contact",
    };

    /// <summary>The fields as one line for the decision log, without personnummer or account values.</summary>
    public string Details => string.Join("; ", Fields.Select(f => f.Sensitive
        ? $"{f.Label}: {(Type == AccessChangeType.Added ? "angivet" : "ändrat")}"
        : Type switch
        {
            AccessChangeType.Added => $"{f.Label}: {f.AccessValue ?? "–"}",
            AccessChangeType.Removed => $"{f.Label}: {f.AppValue ?? "–"}",
            _ => $"{f.Label}: {f.AppValue ?? "–"} → {f.AccessValue ?? "–"}",
        }));
}

/// <summary>The result of comparing an Access file with the app.</summary>
public sealed class AccessComparison
{
    public List<AccessChange> Changes { get; } = [];
    public List<string> Warnings { get; } = [];
    /// <summary>Records that are the same in Access and the app, or unchanged in Access since the last review.</summary>
    public int Unchanged { get; set; }
    /// <summary>False the first time: then every difference is shown, also those made in the app.</summary>
    public bool HadBaseline { get; set; }
}

/// <summary>
/// Compares an updated Access database (the old system, still in use) with the app and applies the differences
/// a Systemadmin approves, one at a time.
///
/// Keys: members by Ägarid (and by personnummer when the Ägarid was changed in Access), shares by Andelsid,
/// ownership rows by share + Ägarid, weeks by number, fee years by year, other contacts by their id.
///
/// A baseline (a keyed hash per Access record, no values) remembers what Access held when a record was last
/// decided on. A record that has not changed in Access since then is not shown again, so edits made in the app
/// are never proposed to be overwritten unless Access changed the same record too; that is then marked as a conflict.
/// </summary>
public static class AccessSync
{
    /// <summary>Hash stored for a record that was removed from Access and decided on, so it is not proposed again.</summary>
    private const string Removed = "-";

    public static async Task<AccessComparison> CompareAsync(AppDbContext db, IFieldProtector protector, AccessData access,
        CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Kräver Systemadmin.");
        var result = new AccessComparison();
        result.Warnings.AddRange(access.Warnings);

        var baselines = (await db.AccessImportBaselines.ToListAsync(ct))
            .ToDictionary(b => (b.Kind, b.Key));
        result.HadBaseline = baselines.Count > 0;
        var toBaseline = new List<(AccessChangeKind Kind, string Key, string Hash)>();

        AccessImportBaseline? Base(AccessChangeKind k, string key) => baselines.GetValueOrDefault((AccessChange.KindCode(k), key));

        // Decides what to do with a record that exists in Access: nothing, save the baseline, or propose a change.
        bool Unchanged(AccessChangeKind kind, string key, string hash, bool differs)
        {
            var b = Base(kind, key);
            if (b is not null && b.Hash == hash) { result.Unchanged++; return true; } // Access has not changed it since last time
            if (!differs) { result.Unchanged++; toBaseline.Add((kind, key, hash)); return true; }
            return false;
        }

        // Removed from Access: propose only if Access had it last time, or on the first run when the app didn't add it.
        bool ProposeRemoval(AccessChangeKind kind, string key, bool addedInApp)
        {
            var b = Base(kind, key);
            if (b is not null) return b.Hash != Removed;
            return !addedInApp;
        }

        // ---------- Weeks ----------
        var appWeeks = await db.Weeks.AsNoTracking().ToDictionaryAsync(w => w.Number, ct);
        foreach (var w in access.Weeks)
        {
            var key = w.Number.ToString(CultureInfo.InvariantCulture);
            var fields = new[] { ("Andelsvärde", Num(w.ValuePoints)) };
            var hash = Hash(protector, "week", key, fields.Select(f => f.Item2));
            if (!appWeeks.TryGetValue(w.Number, out var app))
            {
                if (Unchanged(AccessChangeKind.Week, key, hash, true)) continue;
                result.Changes.Add(new AccessChange
                {
                    Kind = AccessChangeKind.Week, Type = AccessChangeType.Added, Key = key, Title = $"Ny vecka: {w.Number}",
                    Fields = Added(fields), AccessHash = hash, Access = w,
                });
                continue;
            }
            var diffs = Diff([("Andelsvärde", Num(app.ValuePoints))], fields);
            if (Unchanged(AccessChangeKind.Week, key, hash, diffs.Count > 0)) continue;
            result.Changes.Add(new AccessChange
            {
                Kind = AccessChangeKind.Week, Type = AccessChangeType.Changed, Key = key, Title = $"Ändrad vecka: {w.Number}",
                Fields = diffs, AccessHash = hash, Access = w, AppId = w.Number, AppFingerprint = Num(app.ValuePoints),
            });
        }
        // Weeks are never removed: shares and arrival answers point at them.

        // ---------- Shares ----------
        var appShares = await db.Shares.AsNoTracking().Include(s => s.Weeks).ToDictionaryAsync(s => s.Id, ct);
        var weekSet = appWeeks.Keys.Concat(access.Weeks.Select(w => w.Number)).ToHashSet();
        var accessShareIds = new HashSet<int>();
        foreach (var s in access.Shares)
        {
            accessShareIds.Add(s.Id);
            var key = s.Id.ToString(CultureInfo.InvariantCulture);
            var fields = ShareFields(s.House, s.SearchCode, s.SharePercent, s.WeekCount, s.Weeks);
            var hash = Hash(protector, "share", key, fields.Select(f => f.Item2));
            if (!appShares.TryGetValue(s.Id, out var app))
            {
                if (Unchanged(AccessChangeKind.Share, key, hash, true)) continue;
                var change = new AccessChange
                {
                    Kind = AccessChangeKind.Share, Type = AccessChangeType.Added, Key = key,
                    Title = $"Ny andel: {s.SearchCode} (hus {s.House})", Fields = Added(fields), AccessHash = hash, Access = s,
                };
                if (appShares.Values.Any(x => x.SearchCode == s.SearchCode))
                    Block(change, $"Sök-koden {s.SearchCode} används redan av en annan andel i appen.");
                result.Changes.Add(change);
                continue;
            }
            var appFields = ShareFields(app.House, app.SearchCode, app.SharePercent, app.WeekCount,
                app.Weeks.Select(w => (w.House, w.WeekNumber)).Distinct().OrderBy(w => w.House).ThenBy(w => w.WeekNumber).ToList());
            var diffs = Diff(appFields, fields);
            if (Unchanged(AccessChangeKind.Share, key, hash, diffs.Count > 0)) continue;
            var c = new AccessChange
            {
                Kind = AccessChangeKind.Share, Type = AccessChangeType.Changed, Key = key,
                Title = $"Ändrad andel: {app.SearchCode} (hus {app.House})", Fields = diffs, AccessHash = hash, Access = s,
                AppId = app.Id, AppFingerprint = Fingerprint(appFields),
            };
            if (s.SearchCode != app.SearchCode && appShares.Values.Any(x => x.Id != app.Id && x.SearchCode == s.SearchCode))
                Block(c, $"Sök-koden {s.SearchCode} används redan av en annan andel i appen.");
            var missingWeeks = s.Weeks.Select(w => w.Week).Where(w => !weekSet.Contains(w)).Distinct().ToList();
            if (missingWeeks.Count > 0) Block(c, $"Vecka {string.Join(", ", missingWeeks)} finns inte.");
            result.Changes.Add(c);
        }
        foreach (var app in appShares.Values.Where(s => !accessShareIds.Contains(s.Id)))
        {
            var key = app.Id.ToString(CultureInfo.InvariantCulture);
            if (!ProposeRemoval(AccessChangeKind.Share, key, addedInApp: false)) continue;
            var c = new AccessChange
            {
                Kind = AccessChangeKind.Share, Type = AccessChangeType.Removed, Key = key,
                Title = $"Andel finns inte längre i Access: {app.SearchCode} (hus {app.House})",
                Fields = [new("Andel", $"{app.SearchCode}, hus {app.House}", null, false, false)], AppId = app.Id,
            };
            Block(c, "Andelar tas inte bort automatiskt, eftersom ägare, fakturor och ankomstsvar hänger på dem. "
                     + "Avvisa för att behålla andelen, eller ta bort den för hand.");
            result.Changes.Add(c);
        }

        // ---------- Members ----------
        var appMembers = await db.Members.AsNoTracking().ToListAsync(ct);
        var byCode = appMembers.GroupBy(m => m.MemberCode, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var memberLog = await db.MemberChanges.Where(x => x.Actor != null)
            .Select(x => new { x.MemberId, x.Field, x.NewValue, x.AtUtc }).ToListAsync(ct);
        var accessCodes = access.Members.Select(m => m.Code).ToHashSet(StringComparer.Ordinal);
        var createdInApp = memberLog.Where(x => x.Field == "Medlem" && x.NewValue != null && x.NewValue.StartsWith("Ny medlem"))
            .Select(x => x.MemberId).ToHashSet();
        // Members created in the app by a transfer or as co-owner are logged on the share, not as "Ny medlem" by a person.
        var matched = new HashSet<int>();
        // Ägarid changed in Access: same personnummer, old code gone from Access.
        var renameCandidates = appMembers.Where(m => !accessCodes.Contains(m.MemberCode) && m.PersonalNumberLookup != null)
            .GroupBy(m => m.PersonalNumberLookup!).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
        var renamedTo = new Dictionary<int, string>(); // app member id -> Ägarid in Access

        foreach (var a in access.Members)
        {
            var accessFields = MemberFields(a, protector);
            var hash = Hash(protector, "member", a.Code, accessFields.Select(f => f.Compare));
            if (!byCode.TryGetValue(a.Code, out var app))
            {
                var lookup = protector.PersonalNumberLookup(a.PersonalNumber);
                if (lookup != null && renameCandidates.TryGetValue(lookup, out var renamed) && !matched.Contains(renamed.Id))
                {
                    app = renamed;
                    renamedTo[app.Id] = a.Code;
                }
            }
            if (app is null)
            {
                if (Unchanged(AccessChangeKind.Member, a.Code, hash, true)) continue;
                result.Changes.Add(new AccessChange
                {
                    Kind = AccessChangeKind.Member, Type = AccessChangeType.Added, Key = a.Code,
                    Title = $"Ny medlem: {Name(a.FirstName, a.LastName)} ({a.Code})" + (a.IsFormer ? ", tidigare medlem" : ""),
                    Fields = accessFields.Where(f => f.Display != null && f.Label != "Status" && f.Label != "Ägar-id")
                        .Select(f => new AccessFieldDiff(f.Label, null, f.Display, f.Sensitive, false)).ToList(),
                    AccessHash = hash, Access = a,
                });
                continue;
            }
            matched.Add(app.Id);
            var appFields = MemberFields(app, protector);
            var diffs = Diff(appFields, accessFields);
            if (Unchanged(AccessChangeKind.Member, a.Code, hash, diffs.Count > 0))
            {
                if (renamedTo.ContainsKey(app.Id) && Base(AccessChangeKind.Member, a.Code)?.Hash == hash)
                    renamedTo.Remove(app.Id); // the new code was already decided on (rejected): keep the app's
                continue;
            }
            var since = Base(AccessChangeKind.Member, a.Code)?.UpdatedAtUtc ?? DateTime.MinValue;
            var editedFields = memberLog.Where(x => x.MemberId == app.Id && x.AtUtc > since).Select(x => x.Field).ToHashSet();
            diffs = diffs.Select(d => d with { ChangedInApp = editedFields.Contains(d.Label) }).ToList();
            var c = new AccessChange
            {
                Kind = AccessChangeKind.Member, Type = AccessChangeType.Changed, Key = a.Code,
                Title = $"Ändrad medlem: {app.FullName} ({app.MemberCode})", Fields = diffs, AccessHash = hash, Access = a,
                AppId = app.Id, AppFingerprint = Fingerprint(appFields),
            };
            MarkConflict(c, "Ändrat i appen också. Godkänn för att skriva över med Access-värdet, eller avvisa för att behålla appens.");
            result.Changes.Add(c);
        }
        foreach (var app in appMembers.Where(m => !matched.Contains(m.Id) && !accessCodes.Contains(m.MemberCode)))
        {
            // Only active members are proposed: Access removing a member means they left the association.
            if (app.Status != MemberStatus.Active) continue;
            if (!ProposeRemoval(AccessChangeKind.Member, app.MemberCode, createdInApp.Contains(app.Id))) continue;
            result.Changes.Add(new AccessChange
            {
                Kind = AccessChangeKind.Member, Type = AccessChangeType.Removed, Key = app.MemberCode,
                Title = $"Medlem finns inte längre i Access: {app.FullName} ({app.MemberCode})",
                Fields = [new("Status", "Aktiv", "Tidigare medlem", false, false)], AppId = app.Id,
                AppFingerprint = app.Status.ToString(),
            });
        }

        // ---------- Ownerships ----------
        var appOwnerships = await db.Ownerships.AsNoTracking().Include(o => o.Member).ToListAsync(ct);
        var shareIdByCode = access.Shares.GroupBy(s => s.SearchCode).ToDictionary(g => g.Key, g => g.First().Id);
        foreach (var s in appShares.Values) shareIdByCode.TryAdd(s.SearchCode, s.Id);
        var changedShares = await SharesChangedInAppAsync(db, ct);
        bool ShareChangedSince(int? shareId, DateTime since) =>
            shareId is int id && changedShares.TryGetValue(id, out var at) && at > since;

        string AppCode(Ownership o) => renamedTo.GetValueOrDefault(o.MemberId) ?? o.Member!.MemberCode;
        string OwnKey(int? shareId, string search, string code) =>
            (shareId is int id ? id.ToString(CultureInfo.InvariantCulture) : "sök " + search) + "|" + code;

        var appByKey = new Dictionary<string, Ownership>(StringComparer.Ordinal);
        foreach (var o in appOwnerships.OrderBy(o => o.Id)) appByKey.TryAdd(OwnKey(o.ShareId, o.SearchCode, AppCode(o)), o);
        var memberAdds = result.Changes.Where(c => c.Kind == AccessChangeKind.Member && c.Type == AccessChangeType.Added)
            .ToDictionary(c => c.Key, c => c.Id, StringComparer.Ordinal);
        var memberRenames = result.Changes.Where(c => c.Kind == AccessChangeKind.Member && c.Type == AccessChangeType.Changed
                && c.AppId is int id && renamedTo.ContainsKey(id))
            .ToDictionary(c => c.Key, c => c.Id, StringComparer.Ordinal);
        var shareAdds = result.Changes.Where(c => c.Kind == AccessChangeKind.Share && c.Type == AccessChangeType.Added)
            .ToDictionary(c => int.Parse(c.Key, CultureInfo.InvariantCulture), c => c.Id);
        var seenOwnerships = new HashSet<string>(StringComparer.Ordinal);

        foreach (var a in access.Ownerships)
        {
            int? shareId = shareIdByCode.TryGetValue(a.SearchCode, out var sid) ? sid : null;
            var key = OwnKey(shareId, a.SearchCode, a.MemberCode);
            seenOwnerships.Add(key);
            var accessFields = OwnershipFields(Category(a.Category), a.OwnerCount, a.PurchasedOn, a.Seller, a.PriceText,
                a.IsPledged, a.PledgeHolder, a.Note, a.UnderInvestigation);
            var hash = Hash(protector, "ownership", key, accessFields.Select(f => f.Item2));
            var since = Base(AccessChangeKind.Ownership, key)?.UpdatedAtUtc ?? DateTime.MinValue;
            if (!appByKey.TryGetValue(key, out var app))
            {
                if (Unchanged(AccessChangeKind.Ownership, key, hash, true)) continue;
                var c = new AccessChange
                {
                    Kind = AccessChangeKind.Ownership, Type = AccessChangeType.Added, Key = key,
                    Title = $"Ny ägare på andel {a.SearchCode}: {MemberName(a.MemberCode)}",
                    Fields = Added(accessFields), AccessHash = hash, Access = a,
                };
                if (shareId is null) Block(c, $"Andelen {a.SearchCode} finns inte, varken i appen eller i Access.");
                else if (shareAdds.TryGetValue(shareId.Value, out var dep)) c.DependsOn = dep;
                if (memberAdds.TryGetValue(a.MemberCode, out var mdep)) c.DependsOn ??= mdep;
                else if (memberRenames.TryGetValue(a.MemberCode, out var rdep)) c.DependsOn ??= rdep;
                else if (!byCode.ContainsKey(a.MemberCode) && !renamedTo.ContainsValue(a.MemberCode))
                    Block(c, $"Ägarid {a.MemberCode} finns varken i Medlem eller FD_medlem i Access eller i appen.");
                if (ShareChangedSince(shareId, since))
                {
                    c.Conflict = true;
                    c.ConflictReason = "Andelen har fått ny ägare eller delägare i appen. Kontrollera andelen innan du godkänner, "
                                       + "annars kan den få en ägare för mycket.";
                }
                result.Changes.Add(c);
                continue;
            }
            var appFields = OwnershipFields(app.Category, app.OwnerCount, app.PurchasedOn, app.Seller, app.PriceText,
                app.IsPledged, app.PledgeHolder, app.Note, app.UnderInvestigation);
            var diffs = Diff(appFields, accessFields);
            if (Unchanged(AccessChangeKind.Ownership, key, hash, diffs.Count > 0)) continue;
            var changed = new AccessChange
            {
                Kind = AccessChangeKind.Ownership, Type = AccessChangeType.Changed, Key = key,
                Title = $"Ändrad ägarrad på andel {a.SearchCode}: {app.Member!.FullName} ({app.Member.MemberCode})",
                Fields = diffs, AccessHash = hash, Access = a, AppId = app.Id, AppFingerprint = Fingerprint(appFields),
            };
            if (ShareChangedSince(app.ShareId, since))
            {
                changed.Conflict = true;
                changed.ConflictReason = "Andelen har ändrats i appen (överlåtelse eller delägare). Avvisa för att behålla appens uppgifter.";
            }
            result.Changes.Add(changed);
        }
        foreach (var (key, app) in appByKey.Where(x => !seenOwnerships.Contains(x.Key)))
        {
            var since = Base(AccessChangeKind.Ownership, key)?.UpdatedAtUtc ?? DateTime.MinValue;
            var addedInApp = ShareChangedSince(app.ShareId, since) && Base(AccessChangeKind.Ownership, key) is null;
            if (!ProposeRemoval(AccessChangeKind.Ownership, key, addedInApp)) continue;
            var c = new AccessChange
            {
                Kind = AccessChangeKind.Ownership, Type = AccessChangeType.Removed, Key = key,
                Title = $"Ägare finns inte längre på andel {app.SearchCode} i Access: {app.Member!.FullName} ({app.Member.MemberCode})",
                Fields = [new("Kategori", CategoryText(app.Category), null, false, false)], AppId = app.Id,
                AppFingerprint = Fingerprint(OwnershipFields(app.Category, app.OwnerCount, app.PurchasedOn, app.Seller,
                    app.PriceText, app.IsPledged, app.PledgeHolder, app.Note, app.UnderInvestigation)),
            };
            if (ShareChangedSince(app.ShareId, since))
            {
                c.Conflict = true;
                c.ConflictReason = "Andelen har ändrats i appen sedan förra jämförelsen.";
            }
            result.Changes.Add(c);
        }

        // ---------- Fee years (Paras) ----------
        var appYears = await db.FeeYears.AsNoTracking().ToDictionaryAsync(f => f.Year, ct);
        foreach (var f in access.FeeYears)
        {
            var key = f.Year.ToString(CultureInfo.InvariantCulture);
            var fields = FeeFields(f.DueDate ?? new DateOnly(f.Year, 1, 31), f.PricePerWeek, f.WealthBase, f.ReminderFee1, f.ReminderFee2, f.ReminderFee3);
            var hash = Hash(protector, "feeyear", key, fields.Select(x => x.Item2));
            if (!appYears.TryGetValue(f.Year, out var app))
            {
                if (Unchanged(AccessChangeKind.FeeYear, key, hash, true)) continue;
                result.Changes.Add(new AccessChange
                {
                    Kind = AccessChangeKind.FeeYear, Type = AccessChangeType.Added, Key = key, Title = $"Nytt avgiftsår: {f.Year}",
                    Fields = Added(fields), AccessHash = hash, Access = f,
                });
                continue;
            }
            var appFields = FeeFields(app.DueDate, app.PricePerWeek, app.WealthBase, app.ReminderFee1, app.ReminderFee2, app.ReminderFee3);
            var diffs = Diff(appFields, fields);
            if (Unchanged(AccessChangeKind.FeeYear, key, hash, diffs.Count > 0)) continue;
            result.Changes.Add(new AccessChange
            {
                Kind = AccessChangeKind.FeeYear, Type = AccessChangeType.Changed, Key = key, Title = $"Ändrat avgiftsår: {f.Year}",
                Fields = diffs, AccessHash = hash, Access = f, AppId = f.Year, AppFingerprint = Fingerprint(appFields),
            });
        }
        // Access keeps only the current year in Paras, so years missing there are never removed.

        // ---------- Other contacts (Övriga) ----------
        var appContacts = await db.Contacts.AsNoTracking().ToListAsync(ct);
        var contactsByCode = appContacts.GroupBy(c => c.Code, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var a in access.Contacts)
        {
            var fields = ContactFields(a.FirstName, a.LastName, a.CareOf, a.StreetAddress, a.PostalAddress, a.Email, a.Phone, a.IsBoardMember);
            var hash = Hash(protector, "contact", a.Code, fields.Select(x => x.Item2));
            if (!contactsByCode.TryGetValue(a.Code, out var app))
            {
                if (Unchanged(AccessChangeKind.Contact, a.Code, hash, true)) continue;
                result.Changes.Add(new AccessChange
                {
                    Kind = AccessChangeKind.Contact, Type = AccessChangeType.Added, Key = a.Code,
                    Title = $"Ny övrig kontakt: {Name(a.FirstName, a.LastName)}", Fields = Added(fields), AccessHash = hash, Access = a,
                });
                continue;
            }
            var appFields = ContactFields(app.FirstName, app.LastName, app.CareOf, app.StreetAddress, app.PostalAddress, app.Email, app.Phone, app.IsBoardMember);
            var diffs = Diff(appFields, fields);
            if (Unchanged(AccessChangeKind.Contact, a.Code, hash, diffs.Count > 0)) continue;
            result.Changes.Add(new AccessChange
            {
                Kind = AccessChangeKind.Contact, Type = AccessChangeType.Changed, Key = a.Code,
                Title = $"Ändrad övrig kontakt: {Name(app.FirstName, app.LastName)}", Fields = diffs, AccessHash = hash, Access = a,
                AppId = app.Id, AppFingerprint = Fingerprint(appFields),
            });
        }
        var accessContactCodes = access.Contacts.Select(c => c.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var app in appContacts.Where(c => !accessContactCodes.Contains(c.Code)))
        {
            if (!ProposeRemoval(AccessChangeKind.Contact, app.Code, addedInApp: false)) continue;
            result.Changes.Add(new AccessChange
            {
                Kind = AccessChangeKind.Contact, Type = AccessChangeType.Removed, Key = app.Code,
                Title = $"Övrig kontakt finns inte längre i Access: {Name(app.FirstName, app.LastName)}",
                Fields = [new("Namn", Name(app.FirstName, app.LastName), null, false, false)], AppId = app.Id,
            });
        }

        // Records that agree with the app are remembered, so later edits in the app are not proposed to be undone.
        await SaveBaselinesAsync(db, baselines, toBaseline, ct);

        result.Changes.Sort((x, y) => x.Kind != y.Kind ? x.Kind.CompareTo(y.Kind) : x.Type != y.Type ? x.Type.CompareTo(y.Type)
            : string.CompareOrdinal(x.Title, y.Title));
        return result;

        string MemberName(string code)
        {
            var a = access.Members.FirstOrDefault(m => m.Code == code);
            if (a is not null) return $"{Name(a.FirstName, a.LastName)} ({code})";
            return byCode.TryGetValue(code, out var m) ? $"{m.FullName} ({code})" : code;
        }
    }

    /// <summary>
    /// Applies one approved change. Returns the reasons (in Swedish) it could not be applied; nothing is saved then.
    /// Member changes are also written to the member change log, ownership changes to the share log.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ApplyAsync(AppDbContext db, IFieldProtector protector, AccessChange change,
        string? fileName, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) return ["Kräver Systemadmin."];
        if (!change.CanApply) return [change.CannotApplyReason ?? "Ändringen kan inte genomföras automatiskt."];
        db.ChangeTracker.Clear(); // read the app's current values, not ones loaded earlier
        var actor = new ShareActor(db.Actor ?? "Access-import", true);
        string? error = change.Kind switch
        {
            AccessChangeKind.Week => await ApplyWeekAsync(db, change, ct),
            AccessChangeKind.Share => await ApplyShareAsync(db, change, ct),
            AccessChangeKind.Member => await ApplyMemberAsync(db, protector, change, ct),
            AccessChangeKind.Ownership => await ApplyOwnershipAsync(db, change, actor, ct),
            AccessChangeKind.FeeYear => await ApplyFeeYearAsync(db, change, ct),
            AccessChangeKind.Contact => await ApplyContactAsync(db, change, ct),
            _ => "Okänd ändring.",
        };
        if (error is not null)
        {
            db.ChangeTracker.Clear();
            return [error];
        }
        await db.SaveChangesAsync(ct);
        await DecideAsync(db, change, applied: true, fileName, ct);
        return [];
    }

    /// <summary>Rejects a change: the app keeps its value, and the change is not shown again until Access changes the record.</summary>
    public static Task RejectAsync(AppDbContext db, AccessChange change, string? fileName, CancellationToken ct = default) =>
        DecideAsync(db, change, applied: false, fileName, ct);

    private static async Task DecideAsync(AppDbContext db, AccessChange change, bool applied, string? fileName, CancellationToken ct)
    {
        var kind = AccessChange.KindCode(change.Kind);
        var hash = change.Type == AccessChangeType.Removed ? Removed : change.AccessHash!;
        var b = await db.AccessImportBaselines.SingleOrDefaultAsync(x => x.Kind == kind && x.Key == change.Key, ct);
        if (b is null) db.AccessImportBaselines.Add(b = new AccessImportBaseline { Kind = kind, Key = change.Key });
        b.Hash = hash;
        // After the change itself is saved, so the change log rows it wrote count as "before" next time.
        b.UpdatedAtUtc = DateTime.UtcNow;
        db.AccessImportDecisions.Add(new AccessImportDecision
        {
            Kind = kind,
            Key = Cut(change.Key, 100)!,
            Title = Cut(change.Title, 300)!,
            Details = Cut(change.Details, 2000),
            Applied = applied,
            FileName = Cut(fileName, 260),
            Actor = Cut(db.Actor, 256),
            AtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
    }

    // ---------------- Apply per kind ----------------

    private static async Task<string?> ApplyWeekAsync(AppDbContext db, AccessChange c, CancellationToken ct)
    {
        var a = (AccessWeek)c.Access!;
        var w = await db.Weeks.SingleOrDefaultAsync(x => x.Number == a.Number, ct);
        if (c.Type == AccessChangeType.Added)
        {
            if (w is not null) return Stale;
            db.Weeks.Add(new Week { Number = a.Number, ValuePoints = a.ValuePoints });
            return null;
        }
        if (w is null || Num(w.ValuePoints) != c.AppFingerprint) return Stale;
        w.ValuePoints = a.ValuePoints;
        return null;
    }

    private static async Task<string?> ApplyShareAsync(AppDbContext db, AccessChange c, CancellationToken ct)
    {
        var a = (AccessShare)c.Access!;
        var weeks = await db.Weeks.Select(w => w.Number).ToListAsync(ct);
        var missing = a.Weeks.Select(w => w.Week).Where(w => !weeks.Contains(w)).Distinct().ToList();
        if (missing.Count > 0) return $"Vecka {string.Join(", ", missing)} finns inte. Godkänn först de nya veckorna.";
        if (await db.Shares.AnyAsync(s => s.SearchCode == a.SearchCode && s.Id != a.Id, ct))
            return $"Sök-koden {a.SearchCode} används redan av en annan andel.";
        if (c.Type == AccessChangeType.Added)
        {
            if (await db.Shares.AnyAsync(s => s.Id == a.Id, ct)) return Stale;
            db.Shares.Add(new Share
            {
                Id = a.Id, House = a.House, SearchCode = a.SearchCode, SharePercent = a.SharePercent, WeekCount = a.WeekCount,
                Weeks = a.Weeks.Select(w => new ShareWeek { House = w.House, WeekNumber = w.Week }).ToList(),
            });
            return null;
        }
        var s = await db.Shares.Include(x => x.Weeks).SingleOrDefaultAsync(x => x.Id == a.Id, ct);
        if (s is null) return Stale;
        var current = ShareFields(s.House, s.SearchCode, s.SharePercent, s.WeekCount,
            s.Weeks.Select(w => (w.House, w.WeekNumber)).Distinct().OrderBy(w => w.House).ThenBy(w => w.WeekNumber).ToList());
        if (Fingerprint(current) != c.AppFingerprint) return Stale;
        s.House = a.House;
        s.SearchCode = a.SearchCode;
        s.SharePercent = a.SharePercent;
        s.WeekCount = a.WeekCount;
        var wanted = a.Weeks.ToHashSet();
        // Arrival answers and check-out reports for a removed house-week go with it.
        foreach (var w in s.Weeks.Where(w => !wanted.Contains((w.House, w.WeekNumber))).ToList()) db.ShareWeeks.Remove(w);
        var have = s.Weeks.Select(w => (w.House, w.WeekNumber)).ToHashSet();
        foreach (var w in a.Weeks.Where(w => !have.Contains(w)))
            s.Weeks.Add(new ShareWeek { ShareId = s.Id, House = w.House, WeekNumber = w.Week });
        // Ownership rows keep the Sök code they were linked with.
        foreach (var o in await db.Ownerships.Where(o => o.ShareId == s.Id).ToListAsync(ct)) o.SearchCode = a.SearchCode;
        return null;
    }

    private static async Task<string?> ApplyMemberAsync(AppDbContext db, IFieldProtector protector, AccessChange c, CancellationToken ct)
    {
        if (c.Type == AccessChangeType.Removed)
        {
            var gone = await db.Members.SingleOrDefaultAsync(m => m.Id == c.AppId, ct);
            if (gone is null || gone.Status.ToString() != c.AppFingerprint) return Stale;
            gone.Status = MemberStatus.Former;
            return null;
        }
        var a = (AccessMember)c.Access!;
        Member m;
        if (c.Type == AccessChangeType.Added)
        {
            if (await db.Members.IgnoreQueryFilters().AnyAsync(x => x.MemberCode == a.Code, ct))
                return $"Ägarid {a.Code} finns redan i appen. Jämför igen.";
            m = new Member { MemberCode = a.Code };
            db.Members.Add(m);
        }
        else
        {
            var found = await db.Members.SingleOrDefaultAsync(x => x.Id == c.AppId, ct);
            if (found is null || Fingerprint(MemberFields(found, protector)) != c.AppFingerprint) return Stale;
            m = found;
            if (m.MemberCode != a.Code)
            {
                if (await db.Members.IgnoreQueryFilters().AnyAsync(x => x.MemberCode == a.Code && x.Id != m.Id, ct))
                    return $"Ägarid {a.Code} används redan av en annan medlem.";
                m.MemberCode = a.Code;
            }
        }
        m.FirstName = Cut(a.FirstName, 60) ?? "";
        m.LastName = Cut(a.LastName, 60) ?? "";
        m.CareOf = Cut(a.CareOf, 60);
        m.StreetAddress = Cut(a.StreetAddress, 60);
        m.PostalAddress = Cut(a.PostalAddress, 60);
        m.Email = Cut(a.Email, 100);
        m.Phone = Cut(a.Phone, 30);
        m.WorkPhone = Cut(a.WorkPhone, 30);
        m.MobilePhone = Cut(a.MobilePhone, 30);
        m.IsBoardMember = a.IsBoardMember;
        m.Status = a.IsFormer ? MemberStatus.Former : MemberStatus.Active;
        if (SensitiveCompare(protector.DecryptForDisplay(m.PersonalNumberEncrypted), true) != SensitiveCompare(a.PersonalNumber, true))
        {
            m.PersonalNumberEncrypted = protector.Encrypt(a.PersonalNumber);
            m.PersonalNumberLookup = protector.PersonalNumberLookup(a.PersonalNumber);
        }
        if (SensitiveCompare(protector.DecryptForDisplay(m.BankAccountEncrypted), false) != SensitiveCompare(a.BankAccount, false))
            m.BankAccountEncrypted = protector.Encrypt(a.BankAccount);
        return null;
    }

    private static async Task<string?> ApplyOwnershipAsync(AppDbContext db, AccessChange c, ShareActor actor, CancellationToken ct)
    {
        if (c.Type == AccessChangeType.Removed)
        {
            var o = await db.Ownerships.Include(x => x.Member).SingleOrDefaultAsync(x => x.Id == c.AppId, ct);
            if (o is null || Fingerprint(OwnershipFields(o.Category, o.OwnerCount, o.PurchasedOn, o.Seller, o.PriceText,
                    o.IsPledged, o.PledgeHolder, o.Note, o.UnderInvestigation)) != c.AppFingerprint) return Stale;
            if (await db.Invoices.AnyAsync(i => i.OwnershipId == o.Id, ct))
                return "Ägarraden har fakturor i appen och tas inte bort. Gör en överlåtelse på andelens sida i stället, eller avvisa.";
            db.Ownerships.Remove(o);
            await ShareLog.AddAsync(db, actor, o.ShareId, "access.import",
                $"Access-import: tog bort {o.Member!.FullName} ({o.Member.MemberCode}) som ägare ({CategoryText(o.Category)})", o.MemberId, ct: ct);
            return null;
        }
        var a = (AccessOwnership)c.Access!;
        if (c.Type == AccessChangeType.Added)
        {
            var member = await db.Members.SingleOrDefaultAsync(m => m.MemberCode == a.MemberCode, ct);
            if (member is null) return $"Medlemmen {a.MemberCode} finns inte i appen. Godkänn först den nya medlemmen.";
            var share = await db.Shares.SingleOrDefaultAsync(s => s.SearchCode == a.SearchCode, ct);
            if (share is null) return $"Andelen {a.SearchCode} finns inte i appen. Godkänn först den nya andelen.";
            if (await db.Ownerships.AnyAsync(o => o.ShareId == share.Id && o.MemberId == member.Id, ct))
                return $"{member.FullName} är redan ägare på andelen. Jämför igen.";
            var o = new Ownership { Member = member, Share = share, SearchCode = a.SearchCode };
            Fill(o, a);
            db.Ownerships.Add(o);
            await ShareLog.AddAsync(db, actor, share.Id, "access.import",
                $"Access-import: lade till {member.FullName} ({member.MemberCode}) som ägare ({CategoryText(o.Category)})", member.Id, ct: ct);
            return null;
        }
        var row = await db.Ownerships.Include(x => x.Member).SingleOrDefaultAsync(x => x.Id == c.AppId, ct);
        if (row is null || Fingerprint(OwnershipFields(row.Category, row.OwnerCount, row.PurchasedOn, row.Seller, row.PriceText,
                row.IsPledged, row.PledgeHolder, row.Note, row.UnderInvestigation)) != c.AppFingerprint) return Stale;
        Fill(row, a);
        await ShareLog.AddAsync(db, actor, row.ShareId, "access.import",
            $"Access-import: ändrade ägarraden för {row.Member!.FullName}: {c.Details}", row.MemberId, ct: ct);
        return null;

        static void Fill(Ownership o, AccessOwnership a)
        {
            o.Category = Category(a.Category);
            o.OwnerCount = a.OwnerCount;
            o.PurchasedOn = a.PurchasedOn;
            o.Seller = Cut(a.Seller, 60);
            o.PriceText = Cut(a.PriceText, 60);
            o.Price = AccessData.ParsePrice(a.PriceText);
            o.IsPledged = a.IsPledged;
            o.PledgeHolder = Cut(a.PledgeHolder, 60);
            o.Note = Cut(a.Note, 200);
            o.UnderInvestigation = a.UnderInvestigation;
            o.NeedsReview = o.Category == OwnerCategory.Unknown;
        }
    }

    private static async Task<string?> ApplyFeeYearAsync(AppDbContext db, AccessChange c, CancellationToken ct)
    {
        var a = (AccessFeeYear)c.Access!;
        var f = await db.FeeYears.SingleOrDefaultAsync(x => x.Year == a.Year, ct);
        if (c.Type == AccessChangeType.Added)
        {
            if (f is not null) return Stale;
            db.FeeYears.Add(f = new FeeYear { Year = a.Year });
        }
        else if (f is null || Fingerprint(FeeFields(f.DueDate, f.PricePerWeek, f.WealthBase, f.ReminderFee1, f.ReminderFee2, f.ReminderFee3)) != c.AppFingerprint)
            return Stale;
        f.DueDate = a.DueDate ?? new DateOnly(a.Year, 1, 31);
        f.PricePerWeek = a.PricePerWeek;
        f.WealthBase = a.WealthBase;
        f.ReminderFee1 = a.ReminderFee1;
        f.ReminderFee2 = a.ReminderFee2;
        f.ReminderFee3 = a.ReminderFee3;
        return null;
    }

    private static async Task<string?> ApplyContactAsync(AppDbContext db, AccessChange c, CancellationToken ct)
    {
        if (c.Type == AccessChangeType.Removed)
        {
            var gone = await db.Contacts.SingleOrDefaultAsync(x => x.Id == c.AppId, ct);
            if (gone is null) return Stale;
            db.Contacts.Remove(gone);
            return null;
        }
        var a = (AccessContact)c.Access!;
        Contact k;
        if (c.Type == AccessChangeType.Added)
        {
            if (await db.Contacts.AnyAsync(x => x.Code == a.Code, ct)) return Stale;
            db.Contacts.Add(k = new Contact { Code = Cut(a.Code, 10)! });
        }
        else
        {
            var found = await db.Contacts.SingleOrDefaultAsync(x => x.Id == c.AppId, ct);
            if (found is null || Fingerprint(ContactFields(found.FirstName, found.LastName, found.CareOf, found.StreetAddress,
                    found.PostalAddress, found.Email, found.Phone, found.IsBoardMember)) != c.AppFingerprint) return Stale;
            k = found;
        }
        k.FirstName = a.FirstName;
        k.LastName = a.LastName;
        k.CareOf = a.CareOf;
        k.StreetAddress = a.StreetAddress;
        k.PostalAddress = a.PostalAddress;
        k.Email = a.Email;
        k.Phone = a.Phone;
        k.IsBoardMember = a.IsBoardMember;
        return null;
    }

    private const string Stale = "Uppgifterna i appen har ändrats sedan jämförelsen. Jämför filen igen.";

    // ---------------- Fields ----------------

    /// <summary>A field as compared: what is shown (null for none) and what is compared (hashed for sensitive fields).</summary>
    private sealed record Field(string Label, string? Display, string? Compare, bool Sensitive);

    private static List<Field> MemberFields(AccessMember a, IFieldProtector p) => MemberFields(a.Code, a.FirstName, a.LastName,
        a.CareOf, a.StreetAddress, a.PostalAddress, a.Email, a.Phone, a.WorkPhone, a.MobilePhone, a.IsBoardMember, a.IsFormer,
        a.PersonalNumber, a.BankAccount, p);

    private static List<Field> MemberFields(Member m, IFieldProtector p) => MemberFields(m.MemberCode, m.FirstName, m.LastName,
        m.CareOf, m.StreetAddress, m.PostalAddress, m.Email, m.Phone, m.WorkPhone, m.MobilePhone, m.IsBoardMember,
        m.Status == MemberStatus.Former, p.DecryptForDisplay(m.PersonalNumberEncrypted), p.DecryptForDisplay(m.BankAccountEncrypted), p);

    // Labels match the member change log (MemberAudit), so a field edited in the app is recognised.
    private static List<Field> MemberFields(string code, string first, string last, string? careOf, string? street, string? postal,
        string? email, string? phone, string? work, string? mobile, bool board, bool former, string? pnr, string? account, IFieldProtector p)
    {
        Field F(string label, string? v) { v = AccessData.Str(v); return new(label, v, v, false); }
        Field S(string label, string? v, bool isPnr)
        {
            var compare = SensitiveCompare(v, isPnr);
            return new(label, compare is null ? null : "(dolt)", compare is null ? null : p.KeyedHash(compare), true);
        }
        return
        [
            F("Ägar-id", code), F("Förnamn", first), F("Efternamn", last), F("c/o", careOf), F("Adress", street),
            F("Postadress", postal), F("E-post", email), F("Telefon", phone), F("Telefon arbete", work), F("Mobil", mobile),
            S("Personnummer", pnr, true), S("Konto", account, false),
            F("Sitter i styrelsen", board ? "Ja" : "Nej"), F("Status", former ? "Tidigare medlem" : "Aktiv"),
        ];
    }

    /// <summary>Personnummer compared without dash or century; bank account without spaces and dashes.</summary>
    private static string? SensitiveCompare(string? value, bool isPnr)
    {
        value = AccessData.Str(value);
        if (value is null || value == FieldProtectorExtensions.Unreadable) return value;
        if (isPnr) return PersonalNumber.Normalise(value) ?? value;
        return new string(value.Where(ch => !char.IsWhiteSpace(ch) && ch != '-').ToArray());
    }

    private static (string, string?)[] ShareFields(int house, string code, decimal percent, int weekCount, IReadOnlyList<(int House, int Week)> weeks) =>
    [
        ("Hus", house.ToString(CultureInfo.InvariantCulture)),
        ("Sök", code),
        ("Andelsprocent", Num(percent)),
        ("Antal veckor", weekCount.ToString(CultureInfo.InvariantCulture)),
        ("Veckor", weeks.Count == 0 ? null : string.Join(", ", weeks.Select(w => w.House == house ? $"v{w.Week}" : $"hus {w.House} v{w.Week}"))),
    ];

    private static (string, string?)[] OwnershipFields(OwnerCategory cat, int? count, DateOnly? bought, string? seller, string? price,
        bool pledged, string? holder, string? note, bool investigate) =>
    [
        ("Kategori", CategoryText(cat)),
        ("Antal ägare", count?.ToString(CultureInfo.InvariantCulture)),
        ("Andel köpt", bought?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        ("Säljare", AccessData.Str(seller)),
        ("Pris", AccessData.Str(price)),
        ("Pantsatt", pledged ? "Ja" : "Nej"),
        ("Panthållare", AccessData.Str(holder)),
        ("Anmärkning", AccessData.Str(note)),
        ("Utredes", investigate ? "Ja" : "Nej"),
    ];

    private static (string, string?)[] FeeFields(DateOnly? due, decimal price, decimal wealth, decimal f1, decimal f2, decimal f3) =>
    [
        ("Förfallodag", due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        ("Veckopris", Num(price)),
        ("Fv (föreningens värde)", Num(wealth)),
        ("Påminnelseavgift 1", Num(f1)),
        ("Påminnelseavgift 2", Num(f2)),
        ("Påminnelseavgift 3", Num(f3)),
    ];

    private static (string, string?)[] ContactFields(string first, string last, string? careOf, string? street, string? postal,
        string? email, string? phone, bool board) =>
    [
        ("Förnamn", AccessData.Str(first)), ("Efternamn", AccessData.Str(last)), ("c/o", AccessData.Str(careOf)),
        ("Adress", AccessData.Str(street)), ("Postadress", AccessData.Str(postal)), ("E-post", AccessData.Str(email)),
        ("Telefon", AccessData.Str(phone)), ("Sitter i styrelsen", board ? "Ja" : "Nej"),
    ];

    private static List<AccessFieldDiff> Diff(IEnumerable<Field> app, IEnumerable<Field> access) =>
        app.Zip(access).Where(x => x.First.Compare != x.Second.Compare)
            .Select(x => new AccessFieldDiff(x.First.Label, x.First.Display, x.Second.Display, x.First.Sensitive, false)).ToList();

    private static List<AccessFieldDiff> Diff((string Label, string? Value)[] app, (string Label, string? Value)[] access) =>
        Diff(app.Select(f => new Field(f.Label, f.Value, f.Value, false)), access.Select(f => new Field(f.Label, f.Value, f.Value, false)));

    private static List<AccessFieldDiff> Added((string Label, string? Value)[] fields) =>
        fields.Where(f => f.Value != null).Select(f => new AccessFieldDiff(f.Label, null, f.Value, false, false)).ToList();

    private static string Fingerprint(IEnumerable<Field> fields) => string.Join("\u001f", fields.Select(f => f.Compare ?? "\u0000"));
    private static string Fingerprint((string Label, string? Value)[] fields) => string.Join("\u001f", fields.Select(f => f.Value ?? "\u0000"));

    private static string Hash(IFieldProtector p, string kind, string key, IEnumerable<string?> values) =>
        p.KeyedHash(kind + "\u001e" + key + "\u001e" + string.Join("\u001f", values.Select(v => v ?? "\u0000")));

    private static void Block(AccessChange c, string reason)
    {
        c.CanApply = false;
        c.CannotApplyReason = reason;
    }

    private static void MarkConflict(AccessChange c, string reason)
    {
        if (!c.Fields.Any(f => f.ChangedInApp)) return;
        c.Conflict = true;
        c.ConflictReason = reason;
    }

    /// <summary>Shares whose owners were changed in the app (transfer or co-owner), with the latest time.</summary>
    private static async Task<Dictionary<int, DateTime>> SharesChangedInAppAsync(AppDbContext db, CancellationToken ct)
    {
        var events = await db.ShareEvents.Where(e => e.ShareId != null
                && (e.Action == "transfer" || e.Action.StartsWith("coowner")))
            .Select(e => new { ShareId = e.ShareId!.Value, e.AtUtc }).ToListAsync(ct);
        var transfers = await db.OwnershipTransfers.Where(t => t.ShareId != null)
            .Select(t => new { ShareId = t.ShareId!.Value, AtUtc = t.RecordedAtUtc }).ToListAsync(ct);
        return events.Concat(transfers).GroupBy(x => x.ShareId).ToDictionary(g => g.Key, g => g.Max(x => x.AtUtc));
    }

    private static async Task SaveBaselinesAsync(AppDbContext db, Dictionary<(string, string), AccessImportBaseline> existing,
        List<(AccessChangeKind Kind, string Key, string Hash)> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        var now = DateTime.UtcNow;
        foreach (var (kind, key, hash) in rows)
        {
            if (key.Length > 100) continue;
            var code = AccessChange.KindCode(kind);
            if (existing.TryGetValue((code, key), out var b)) { b.Hash = hash; b.UpdatedAtUtc = now; }
            else db.AccessImportBaselines.Add(new AccessImportBaseline { Kind = code, Key = key, Hash = hash, UpdatedAtUtc = now });
        }
        await db.SaveChangesAsync(ct);
    }

    private static OwnerCategory Category(int? code) =>
        code is int c && Enum.IsDefined(typeof(OwnerCategory), c) ? (OwnerCategory)c : OwnerCategory.Unknown;

    private static string CategoryText(OwnerCategory c) => c switch
    {
        OwnerCategory.Excluded => "10 städvecka",
        OwnerCategory.Invoiced => "11 huvudägare",
        OwnerCategory.CoOwner => "12 medägare",
        OwnerCategory.Arrival => "22 BRFFS",
        _ => "okänd",
    };

    private static string Num(decimal d) => d.ToString("0.####", CultureInfo.InvariantCulture);
    private static string Name(string first, string last) => $"{first} {last}".Trim();
    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}

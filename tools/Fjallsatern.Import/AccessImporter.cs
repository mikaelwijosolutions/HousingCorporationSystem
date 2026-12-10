using System.Globalization;
using System.Text.RegularExpressions;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Import;

/// <summary>
/// Imports the Access tables, exported as one CSV per table (Medlem.csv, Ägare.csv, ...),
/// into an empty database. Rows that need a human look are imported and listed in the report.
/// </summary>
public partial class AccessImporter(IFieldProtector protector)
{
    public sealed record Report(Dictionary<string, int> Counts, List<string> Warnings);

    public async Task<Report> ImportAsync(AppDbContext db, string csvDir, CancellationToken ct = default)
    {
        if (!db.Scope.IsStaff) throw new UnauthorizedAccessException("Import needs a staff-scoped context.");
        if (await db.Members.AnyAsync(ct) || await db.Shares.AnyAsync(ct))
            throw new InvalidOperationException("The database already has data. Import only into an empty database.");

        var warnings = new List<string>();
        var counts = new Dictionary<string, int>();
        List<Dictionary<string, string>> Load(string table)
        {
            var path = Path.Combine(csvDir, table + ".csv");
            if (!File.Exists(path)) { warnings.Add($"{table}.csv not found, skipped."); return []; }
            return Csv.Read(path);
        }

        // Weeks
        var weeks = Load("Vecka").Select(r => new Week { Number = Int(r["Vecka"]) ?? 0, ValuePoints = Dec(r["Andelsvärde"]) ?? 0 })
            .Where(w => w.Number > 0).ToList();
        db.Weeks.AddRange(weeks);
        var weekNumbers = weeks.Select(w => w.Number).ToHashSet();

        // Shares
        var shares = new Dictionary<int, Share>();
        foreach (var r in Load("Andel"))
        {
            var id = Int(r["Andelsid"]);
            if (id is null) { warnings.Add($"Andel row without Andelsid skipped (Sök {r["Sök"]})."); continue; }
            var weekCols = new[] { "Vecka", "Vecka 2", "Vecka 3", "Vecka 4" }.Select(c => Int(r.GetValueOrDefault(c))).Count(v => v is > 0);
            shares[id.Value] = new Share
            {
                Id = id.Value,
                House = Int(r["Hus"]) ?? 0,
                SearchCode = r["Sök"].Trim(),
                SharePercent = Dec(r["Andelsprocent"]) ?? 0,
                WeekCount = Int(r["Antal veckor"]) ?? weekCols,
            };
        }
        db.Shares.AddRange(shares.Values);
        var sharesByCode = shares.Values.ToDictionary(s => s.SearchCode);

        // Share weeks
        var shareWeeks = 0;
        foreach (var r in Load("Veckolista"))
        {
            var shareId = Int(r["Andelsid"]);
            var week = Int(r["Vecka"]);
            if (shareId is null || !shares.ContainsKey(shareId.Value) || week is null || !weekNumbers.Contains(week.Value))
            {
                warnings.Add($"Veckolista Id {r["Id"]}: share {r["Andelsid"]} or week {r["Vecka"]} does not exist, skipped.");
                continue;
            }
            db.ShareWeeks.Add(new ShareWeek { ShareId = shareId.Value, House = Int(r["Hus"]) ?? shares[shareId.Value].House, WeekNumber = week.Value });
            shareWeeks++;
        }

        // Members: current first, then former ones not already current
        var members = new Dictionary<string, Member>(StringComparer.OrdinalIgnoreCase);
        void AddMembers(string table, MemberStatus status)
        {
            foreach (var r in Load(table))
            {
                var code = r["Ägarid"].Trim();
                if (code.Length == 0) { warnings.Add($"{table}: row without Ägarid skipped."); continue; }
                if (members.ContainsKey(code))
                {
                    if (status == MemberStatus.Active) warnings.Add($"{table}: duplicate Ägarid {code}, second row skipped.");
                    continue;
                }
                var pnr = Str(r.GetValueOrDefault("Person nr"));
                if (pnr is not null && PersonalNumber.Normalise(pnr) is null)
                    warnings.Add($"{table} {code}: personnummer has an unexpected format; BankID login will not match.");
                members[code] = new Member
                {
                    MemberCode = code,
                    PersonalNumberEncrypted = protector.Encrypt(pnr),
                    PersonalNumberLookup = protector.PersonalNumberLookup(pnr),
                    FirstName = Str(r.GetValueOrDefault("Förnamn")) ?? "",
                    LastName = Str(r.GetValueOrDefault("Efternamn")) ?? "",
                    CareOf = Str(r.GetValueOrDefault("c/o")),
                    StreetAddress = Str(r.GetValueOrDefault("Gatuadress")),
                    PostalAddress = Str(r.GetValueOrDefault("Postadress")),
                    Email = Str(r.GetValueOrDefault("E-post")),
                    Phone = Str(r.GetValueOrDefault("Telefon nr")),
                    WorkPhone = Str(r.GetValueOrDefault("Telefon arb nr")),
                    MobilePhone = Str(r.GetValueOrDefault("Mobiltel nr")),
                    BankAccountEncrypted = protector.Encrypt(Str(r.GetValueOrDefault("Kontonummer"))),
                    IsBoardMember = Bool(r.GetValueOrDefault("Styrelsen")),
                    Status = status,
                };
            }
        }
        AddMembers("Medlem", MemberStatus.Active);
        AddMembers("FD_medlem", MemberStatus.Former);

        var dupLookups = members.Values.Where(m => m.Status == MemberStatus.Active && m.PersonalNumberLookup != null)
            .GroupBy(m => m.PersonalNumberLookup).Where(g => g.Count() > 1);
        foreach (var g in dupLookups)
            warnings.Add($"Same personnummer on members {string.Join(", ", g.Select(m => m.MemberCode))}; BankID login is refused for them until fixed.");

        // Ownerships
        var ownerships = 0;
        foreach (var r in Load("Ägare"))
        {
            var search = r["Sök"].Trim();
            var code = r["Ägarid"].Trim();
            var review = false;
            if (code.Length == 0)
            {
                code = "?" + search; // one placeholder per row, so unrelated rows are never merged
                warnings.Add($"Ägare row for share {search} has no Ägarid.");
            }
            if (!members.TryGetValue(code, out var member))
            {
                member = new Member { MemberCode = code, LastName = "(saknas i Medlem)", Status = MemberStatus.Former };
                members[code] = member;
                warnings.Add($"Ägare {code}/{search}: no member with that Ägarid; placeholder member created.");
                review = true;
            }
            sharesByCode.TryGetValue(search, out var share);
            if (share is null) { warnings.Add($"Ägare {code}/{search}: no share with that Sök code."); review = true; }

            var catText = r["Ägarkategori"].Trim();
            var category = int.TryParse(catText, out var cat) && Enum.IsDefined(typeof(OwnerCategory), cat) ? (OwnerCategory)cat : OwnerCategory.Unknown;
            if (category == OwnerCategory.Unknown) { warnings.Add($"Ägare {code}/{search}: category '{catText}' unknown."); review = true; }

            var priceText = Str(r["Pris"]);
            db.Ownerships.Add(new Ownership
            {
                Member = member,
                Share = share,
                SearchCode = search,
                Category = category,
                OwnerCount = Int(r["Antal ägare"]),
                PurchasedOn = Date(r["Andel köpt"]),
                Seller = Str(r["Säljare"]),
                PriceText = priceText,
                Price = ParsePrice(priceText),
                IsPledged = Bool(r["Pantsatt"]),
                PledgeHolder = Str(r["Panthållare"]),
                Note = Str(r["Anmärkning"]),
                UnderInvestigation = Bool(r["Utredes"]),
                NeedsReview = review,
            });
            ownerships++;
            if (Bool(r["Betalt"]) || Bool(r["Avgift 1"]) || Bool(r["Avgift 2"]) || Bool(r["Avgift 3"]))
                warnings.Add($"Ägare {code}/{search}: has paid/reminder flags set; create this year's invoice and mark it by hand.");
        }
        db.Members.AddRange(members.Values);

        // Fee parameters
        foreach (var r in Load("Paras"))
        {
            var year = Int(r["År"]);
            if (year is null) continue;
            db.FeeYears.Add(new FeeYear
            {
                Year = year.Value,
                DueDate = Date(r["Ffdag"]) ?? new DateOnly(year.Value, 1, 31),
                PricePerWeek = Dec(r["Veckopris"]) ?? 0,
                WealthBase = Dec(r["Fv"]) ?? 0,
                ReminderFee1 = Dec(r["Favg"]) ?? 0,
                ReminderFee2 = Dec(r["Favg2"]) ?? 0,
                ReminderFee3 = Dec(r["Favg3"]) ?? 0,
            });
            counts["FeeYears"] = counts.GetValueOrDefault("FeeYears") + 1;
        }

        // Other contacts
        foreach (var r in Load("Övriga"))
        {
            db.Contacts.Add(new Contact
            {
                Code = r["Id"].Trim(),
                FirstName = Str(r["Förnamn"]) ?? "",
                LastName = Str(r["Efternamn"]) ?? "",
                CareOf = Str(r["c/o"]),
                StreetAddress = Str(r["Gatuadress"]),
                PostalAddress = Str(r["Postadress"]),
                Email = Str(r["E-post"]),
                Phone = Str(r["Telefon nr"]),
                IsBoardMember = Bool(r["Styrelsen"]),
            });
            counts["Contacts"] = counts.GetValueOrDefault("Contacts") + 1;
        }

        await db.SaveChangesAsync(ct);
        counts["Weeks"] = weeks.Count;
        counts["Shares"] = shares.Count;
        counts["ShareWeeks"] = shareWeeks;
        counts["Members (active)"] = members.Values.Count(m => m.Status == MemberStatus.Active);
        counts["Members (former)"] = members.Values.Count(m => m.Status == MemberStatus.Former);
        counts["Ownerships"] = ownerships;
        return new Report(counts, warnings);
    }

    private static string? Str(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static bool Bool(string? s) => s?.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "ja" or "-1" or "sant";

    private static int? Int(string? s)
    {
        var d = Dec(s);
        return d is null ? null : (int)Math.Round(d.Value);
    }

    private static decimal? Dec(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().Replace(" ", "").Replace("\u00a0", "");
        if (decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) return d;
        if (decimal.TryParse(s, NumberStyles.Number, CultureInfo.GetCultureInfo("sv-SE"), out d)) return d;
        return null;
    }

    private static readonly string[] DateFormats =
        ["MM/dd/yy HH:mm:ss", "MM/dd/yyyy HH:mm:ss", "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "M/d/yyyy", "M/d/yyyy h:mm:ss tt"];

    private static DateOnly? Date(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        return DateTime.TryParseExact(s.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? DateOnly.FromDateTime(dt) : null;
    }

    [GeneratedRegex(@"^\s*(\d[\d\s\u00a0.]*)(?:[:,]-?)?\s*(kr)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PriceRegex();

    /// <summary>"15 000:-" -> 15000; "gåva" -> null.</summary>
    public static decimal? ParsePrice(string? text)
    {
        if (text is null) return null;
        var m = PriceRegex().Match(text);
        if (!m.Success) return null;
        var digits = new string(m.Groups[1].Value.Where(char.IsAsciiDigit).ToArray());
        return decimal.TryParse(digits, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}

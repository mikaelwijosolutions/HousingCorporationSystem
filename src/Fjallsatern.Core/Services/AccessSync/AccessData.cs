using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using JetDatabaseReader;

namespace Fjallsatern.Core.Services.AccessSync;

/// <summary>A member as the Access database has it (Medlem, or FD_medlem for former members).</summary>
public sealed record AccessMember(string Code, string? PersonalNumber, string FirstName, string LastName, string? CareOf,
    string? StreetAddress, string? PostalAddress, string? Email, string? Phone, string? WorkPhone, string? MobilePhone,
    string? BankAccount, bool IsBoardMember, bool IsFormer);

/// <summary>A share (Andel) with its house-weeks (Veckolista), sorted.</summary>
public sealed record AccessShare(int Id, int House, string SearchCode, decimal SharePercent, int WeekCount,
    IReadOnlyList<(int House, int Week)> Weeks);

/// <summary>An ownership row (Ägare). Access has no id for it, so Sök + Ägarid is the key.</summary>
public sealed record AccessOwnership(string SearchCode, string MemberCode, int? Category, string CategoryText, int? OwnerCount,
    DateOnly? PurchasedOn, string? Seller, string? PriceText, bool IsPledged, string? PledgeHolder, string? Note,
    bool UnderInvestigation)
{
    public string Key => SearchCode + "|" + MemberCode;
}

public sealed record AccessWeek(int Number, decimal ValuePoints);

public sealed record AccessFeeYear(int Year, DateOnly? DueDate, decimal PricePerWeek, decimal WealthBase,
    decimal ReminderFee1, decimal ReminderFee2, decimal ReminderFee3);

public sealed record AccessContact(string Code, string FirstName, string LastName, string? CareOf, string? StreetAddress,
    string? PostalAddress, string? Email, string? Phone, bool IsBoardMember);

/// <summary>
/// The tables of an Access file that this app was built from, read into plain records with the same rules as the
/// first import (tools/Fjallsatern.Import): trimmed text, blanks as null, Medlem before FD_medlem, and an
/// Ägare row without Ägarid gets the code "?" + Sök.
/// </summary>
public sealed partial class AccessData
{
    public static readonly string[] Tables = ["Medlem", "FD_medlem", "Ägare", "Andel", "Veckolista", "Vecka", "Paras", "Övriga"];

    public List<AccessMember> Members { get; } = [];
    public List<AccessShare> Shares { get; } = [];
    public List<AccessOwnership> Ownerships { get; } = [];
    public List<AccessWeek> Weeks { get; } = [];
    public List<AccessFeeYear> FeeYears { get; } = [];
    public List<AccessContact> Contacts { get; } = [];
    /// <summary>Rows that could not be read, in Swedish.</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>Reads an .accdb/.mdb file without any Access driver (works on the Windows web host as well as Linux).</summary>
    public static AccessData ReadFile(string path)
    {
        using var reader = AccessReader.Open(path);
        var present = reader.ListTables().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = Tables.Where(t => !present.Contains(t)).ToList();
        if (missing.Contains("Medlem") || missing.Contains("Ägare") || missing.Contains("Andel"))
            throw new InvalidDataException("Filen saknar tabellerna Medlem, Ägare eller Andel. Är det rätt Access-databas?");
        var tables = new Dictionary<string, List<Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in Tables.Where(present.Contains)) tables[t] = ToRows(reader.ReadTable(t));
        var data = FromRows(tables);
        foreach (var t in missing) data.Warnings.Add($"Tabellen {t} finns inte i filen och jämförs inte.");
        return data;
    }

    /// <summary>Turns a typed table into text rows, formatted like the CSV export (Export-Access.ps1).</summary>
    private static List<Dictionary<string, string>> ToRows(DataTable table)
    {
        var rows = new List<Dictionary<string, string>>(table.Rows.Count);
        foreach (DataRow r in table.Rows)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DataColumn c in table.Columns)
                d[c.ColumnName] = r[c] switch
                {
                    DBNull or null => "",
                    DateTime dt => dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    bool b => b ? "1" : "0",
                    IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                    var v => v.ToString() ?? "",
                };
            rows.Add(d);
        }
        return rows;
    }

    /// <summary>Builds the records from text rows, one list per Access table (missing tables count as empty).</summary>
    public static AccessData FromRows(IReadOnlyDictionary<string, List<Dictionary<string, string>>> tables)
    {
        var data = new AccessData();
        List<Dictionary<string, string>> T(string name) => tables.TryGetValue(name, out var rows) ? rows : [];

        var weekNumbers = new HashSet<int>();
        foreach (var r in T("Vecka"))
        {
            var n = Int(Get(r, "Vecka"));
            if (n is not > 0) continue;
            if (!weekNumbers.Add(n.Value)) continue;
            data.Weeks.Add(new AccessWeek(n.Value, Dec(Get(r, "Andelsvärde")) ?? 0));
        }

        var weeksByShare = new Dictionary<int, List<(int, int)>>();
        foreach (var r in T("Veckolista"))
        {
            var shareId = Int(Get(r, "Andelsid"));
            var week = Int(Get(r, "Vecka"));
            if (shareId is null || week is null) continue;
            var house = Int(Get(r, "Hus"));
            if (!weeksByShare.TryGetValue(shareId.Value, out var list)) weeksByShare[shareId.Value] = list = [];
            list.Add((house ?? -1, week.Value));
        }

        var shareIds = new HashSet<int>();
        foreach (var r in T("Andel"))
        {
            var id = Int(Get(r, "Andelsid"));
            if (id is null) { data.Warnings.Add($"En rad i Andel saknar Andelsid (Sök {Get(r, "Sök")}) och jämförs inte."); continue; }
            if (!shareIds.Add(id.Value)) { data.Warnings.Add($"Andelsid {id} finns två gånger i Andel; bara den första jämförs."); continue; }
            var house = Int(Get(r, "Hus")) ?? 0;
            var weekCols = new[] { "Vecka", "Vecka 2", "Vecka 3", "Vecka 4" }.Count(c => Int(Get(r, c)) is > 0);
            var weeks = weeksByShare.GetValueOrDefault(id.Value, [])
                .Select(w => (House: w.Item1 < 0 ? house : w.Item1, Week: w.Item2))
                .Where(w => weekNumbers.Count == 0 || weekNumbers.Contains(w.Week))
                .Distinct().OrderBy(w => w.House).ThenBy(w => w.Week).ToList();
            data.Shares.Add(new AccessShare(id.Value, house, Get(r, "Sök").Trim(), Dec(Get(r, "Andelsprocent")) ?? 0,
                Int(Get(r, "Antal veckor")) ?? weekCols, weeks));
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        void AddMembers(string table, bool former)
        {
            foreach (var r in T(table))
            {
                var code = Get(r, "Ägarid").Trim();
                if (code.Length == 0) continue;
                if (!codes.Add(code)) continue; // Medlem wins over FD_medlem, as in the first import
                data.Members.Add(new AccessMember(code, Str(Get(r, "Person nr")), Str(Get(r, "Förnamn")) ?? "",
                    Str(Get(r, "Efternamn")) ?? "", Str(Get(r, "c/o")), Str(Get(r, "Gatuadress")), Str(Get(r, "Postadress")),
                    Str(Get(r, "E-post")), Str(Get(r, "Telefon nr")), Str(Get(r, "Telefon arb nr")), Str(Get(r, "Mobiltel nr")),
                    Str(Get(r, "Kontonummer")), Bool(Get(r, "Styrelsen")), former));
            }
        }
        AddMembers("Medlem", false);
        AddMembers("FD_medlem", true);

        var ownershipKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in T("Ägare"))
        {
            var search = Get(r, "Sök").Trim();
            var code = Get(r, "Ägarid").Trim();
            if (code.Length == 0) code = "?" + search;
            var catText = Get(r, "Ägarkategori").Trim();
            var o = new AccessOwnership(search, code, int.TryParse(catText, out var cat) ? cat : null, catText,
                Int(Get(r, "Antal ägare")), Date(Get(r, "Andel köpt")), Str(Get(r, "Säljare")), Str(Get(r, "Pris")),
                Bool(Get(r, "Pantsatt")), Str(Get(r, "Panthållare")), Str(Get(r, "Anmärkning")), Bool(Get(r, "Utredes")));
            if (!ownershipKeys.Add(o.Key))
            {
                data.Warnings.Add($"Ägarid {code} finns två gånger på andel {search} i Ägare; bara den första jämförs.");
                continue;
            }
            data.Ownerships.Add(o);
        }

        foreach (var r in T("Paras"))
        {
            var year = Int(Get(r, "År"));
            if (year is null) continue;
            data.FeeYears.Add(new AccessFeeYear(year.Value, Date(Get(r, "Ffdag")), Dec(Get(r, "Veckopris")) ?? 0,
                Dec(Get(r, "Fv")) ?? 0, Dec(Get(r, "Favg")) ?? 0, Dec(Get(r, "Favg2")) ?? 0, Dec(Get(r, "Favg3")) ?? 0));
        }

        var contactCodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in T("Övriga"))
        {
            var code = Get(r, "Id").Trim();
            if (code.Length == 0 || !contactCodes.Add(code)) continue;
            data.Contacts.Add(new AccessContact(code, Str(Get(r, "Förnamn")) ?? "", Str(Get(r, "Efternamn")) ?? "",
                Str(Get(r, "c/o")), Str(Get(r, "Gatuadress")), Str(Get(r, "Postadress")), Str(Get(r, "E-post")),
                Str(Get(r, "Telefon nr")), Bool(Get(r, "Styrelsen"))));
        }
        return data;
    }

    private static string Get(Dictionary<string, string> r, string column) => r.GetValueOrDefault(column) ?? "";

    internal static string? Str(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static bool Bool(string? s) => s?.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "ja" or "-1" or "sant";

    private static int? Int(string? s)
    {
        var d = Dec(s);
        return d is null ? null : (int)Math.Round(d.Value);
    }

    private static decimal? Dec(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().Replace(" ", "").Replace(" ", "");
        if (decimal.TryParse(s, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var d)) return d;
        if (decimal.TryParse(s, NumberStyles.Number, CultureInfo.GetCultureInfo("sv-SE"), out d)) return d;
        return null;
    }

    private static readonly string[] DateFormats =
        ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "MM/dd/yy HH:mm:ss", "MM/dd/yyyy HH:mm:ss", "M/d/yyyy", "M/d/yyyy h:mm:ss tt"];

    private static DateOnly? Date(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        return DateTime.TryParseExact(s.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? DateOnly.FromDateTime(dt) : null;
    }

    [GeneratedRegex(@"^\s*(\d[\d\s .]*)(?:[:,]-?)?\s*(kr)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PriceRegex();

    /// <summary>"15 000:-" -> 15000; "gåva" -> null. Same rule as the first import.</summary>
    public static decimal? ParsePrice(string? text)
    {
        if (text is null) return null;
        var m = PriceRegex().Match(text);
        if (!m.Success) return null;
        var digits = new string(m.Groups[1].Value.Where(char.IsAsciiDigit).ToArray());
        return decimal.TryParse(digits, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}

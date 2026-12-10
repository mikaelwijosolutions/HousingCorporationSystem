using ClosedXML.Excel;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>The member list filter, shared by the Medlemmar page and the Excel export.</summary>
public sealed record MemberFilter(string? Search = null, bool ShowFormer = false, bool OnlyReview = false, bool OnlyBoard = false)
{
    public bool Matches(string name, string code, string? postalAddress, bool former, bool needsReview,
                        string? personalNumber = null, bool board = false) =>
        (ShowFormer || !former)
        && (!OnlyBoard || board)
        && (!OnlyReview || needsReview)
        && (string.IsNullOrWhiteSpace(Search)
            || name.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase)
            || code.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase)
            || (postalAddress?.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase) ?? false)
            || PersonalNumberMatches(personalNumber));

    /// <summary>Searching "6802020575" or "680202-0575" finds the same member.</summary>
    private bool PersonalNumberMatches(string? personalNumber)
    {
        var digits = new string((Search ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length < 4 || personalNumber is null) return false;
        return new string(personalNumber.Where(char.IsAsciiDigit).ToArray()).Contains(digits);
    }
}

/// <summary>Exports the member register to an Excel workbook with a filterable table, one row per share (andel).</summary>
public static class MemberRegister
{
    /// <summary>
    /// One row per ownership: the member's details repeated, then that share's house, weeks and purchase.
    /// A member without any ownership gets one row with the share columns empty.
    /// </summary>
    public sealed record Row(string Code, string LastName, string FirstName, string? CareOf, string? StreetAddress,
                             string? PostalAddress, string? Email, string? Phone, string? WorkPhone, string? MobilePhone,
                             bool Board, bool Former, string? SearchCode, int? House, string Weeks, int? Category,
                             DateOnly? PurchasedOn, decimal? Price, string? PriceText, bool Pledged, bool NeedsReview);

    public static readonly string[] Headers =
    [
        "Ägar-id", "Efternamn", "Förnamn", "c/o", "Adress", "Postadress", "E-post", "Telefon", "Arbete", "Mobil",
        "Styrelsen", "Status", "Sökkod", "Hus", "Veckor", "Kategori", "Köpt", "Pris", "Pantsatt", "Granska",
    ];

    /// <summary>The rows for the members the filter matches, sorted by name, then house and week.
    /// Personnummer and bank account are never exported.</summary>
    /// <param name="protector">When given, a search on personnummer finds the member, as in the list.</param>
    public static async Task<List<Row>> LoadAsync(AppDbContext db, MemberFilter filter, IFieldProtector? protector = null,
                                                  CancellationToken ct = default)
    {
        var members = await db.Members.AsNoTracking()
            .Include(m => m.Ownerships).ThenInclude(o => o.Share).ThenInclude(s => s!.Weeks)
            .OrderBy(m => m.LastName).ThenBy(m => m.FirstName)
            .AsSplitQuery()
            .ToListAsync(ct);
        var rows = new List<Row>();
        foreach (var m in members)
        {
            var needsReview = m.Ownerships.Any(o => o.NeedsReview);
            if (!filter.Matches((m.LastName + " " + m.FirstName).Trim(), m.MemberCode, m.PostalAddress,
                                m.Status == MemberStatus.Former, needsReview,
                                protector?.DecryptForDisplay(m.PersonalNumberEncrypted), m.IsBoardMember)) continue;

            Row Make(Ownership? o) => new(m.MemberCode, m.LastName, m.FirstName, m.CareOf, m.StreetAddress, m.PostalAddress,
                m.Email, m.Phone, m.WorkPhone, m.MobilePhone, m.IsBoardMember, m.Status == MemberStatus.Former,
                o?.SearchCode, o?.Share?.House,
                o?.Share is null ? "" : string.Join(", ", o.Share.Weeks.Select(w => w.WeekNumber).Distinct().Order()),
                o is null ? null : (int)o.Category, o?.PurchasedOn, o?.Price, o?.PriceText,
                o?.IsPledged ?? false, o?.NeedsReview ?? false);

            if (m.Ownerships.Count == 0) { rows.Add(Make(null)); continue; }
            rows.AddRange(m.Ownerships
                .OrderBy(o => o.Share?.House ?? int.MaxValue)
                .ThenBy(o => o.Share?.Weeks.Select(w => w.WeekNumber).DefaultIfEmpty(int.MaxValue).Min() ?? int.MaxValue)
                .ThenBy(o => o.SearchCode)
                .Select(Make));
        }
        return rows;
    }

    /// <summary>
    /// An .xlsx with one sheet: the rows as an Excel table, so every column has filter and sort buttons.
    /// Text columns are stored as text, so phone numbers and codes keep their leading zeros.
    /// </summary>
    public static byte[] ToExcel(IReadOnlyList<Row> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Medlemmar");
        for (var c = 0; c < Headers.Length; c++) ws.Cell(1, c + 1).SetValue(Headers[c]);
        var r = 2;
        foreach (var x in rows)
        {
            string?[] text = [x.Code, x.LastName, x.FirstName, x.CareOf, x.StreetAddress, x.PostalAddress, x.Email,
                              x.Phone, x.WorkPhone, x.MobilePhone, x.Board ? "Ja" : "Nej", x.Former ? "Tidigare" : "Aktiv",
                              x.SearchCode];
            for (var c = 0; c < text.Length; c++) ws.Cell(r, c + 1).SetValue(text[c] ?? "");
            if (x.House is int house) ws.Cell(r, 14).SetValue(house);
            ws.Cell(r, 15).SetValue(x.Weeks);
            if (x.Category is int cat) ws.Cell(r, 16).SetValue(cat);
            if (x.PurchasedOn is DateOnly d)
            {
                ws.Cell(r, 17).SetValue(d.ToDateTime(TimeOnly.MinValue));
                ws.Cell(r, 17).Style.DateFormat.Format = "yyyy-mm-dd";
            }
            if (x.Price is decimal price) ws.Cell(r, 18).SetValue(price);
            else ws.Cell(r, 18).SetValue(x.PriceText ?? "");
            ws.Cell(r, 19).SetValue(x.Pledged ? "Ja" : "Nej");
            ws.Cell(r, 20).SetValue(x.NeedsReview ? "Ja" : "Nej");
            r++;
        }
        // A table needs at least one data row; an empty export still gets the header and a filter.
        var range = ws.Range(1, 1, Math.Max(r - 1, 2), Headers.Length);
        var table = range.CreateTable("Medlemmar");
        table.Theme = XLTableTheme.TableStyleMedium2;
        table.ShowAutoFilter = true;
        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents(1, Math.Min(r, 500), 8, 50);

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static string FileName(DateTime now) => $"Medlemsregister {now:yyyy-MM-dd}.xlsx";
}

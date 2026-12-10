using ClosedXML.Excel;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Core.Services;

/// <summary>The member list filter, shared by the Medlemmar page and the Excel export.</summary>
public sealed record MemberFilter(string? Search = null, bool ShowFormer = false, bool OnlyReview = false)
{
    public bool Matches(string name, string code, string? postalAddress, bool former, bool needsReview) =>
        (ShowFormer || !former)
        && (!OnlyReview || needsReview)
        && (string.IsNullOrWhiteSpace(Search)
            || name.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase)
            || code.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase)
            || (postalAddress?.Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase) ?? false));
}

/// <summary>Exports the member register to an Excel workbook with a filterable table.</summary>
public static class MemberRegister
{
    public sealed record Row(string Code, string LastName, string FirstName, string? CareOf, string? StreetAddress,
                             string? PostalAddress, string? Email, string? Phone, string? WorkPhone, string? MobilePhone,
                             bool Board, bool Former, int Shares, string Houses, string Weeks, string SearchCodes, bool NeedsReview);

    public static readonly string[] Headers =
    [
        "Ägar-id", "Efternamn", "Förnamn", "c/o", "Adress", "Postadress", "E-post", "Telefon", "Arbete", "Mobil",
        "Styrelsen", "Status", "Andelar", "Hus", "Veckor", "Sökkoder", "Granska",
    ];

    /// <summary>The members the filter matches, sorted by name. Personnummer and bank account are never exported.</summary>
    public static async Task<List<Row>> LoadAsync(AppDbContext db, MemberFilter filter, CancellationToken ct = default)
    {
        var members = await db.Members.AsNoTracking()
            .Include(m => m.Ownerships).ThenInclude(o => o.Share).ThenInclude(s => s!.Weeks)
            .OrderBy(m => m.LastName).ThenBy(m => m.FirstName)
            .AsSplitQuery()
            .ToListAsync(ct);
        return members
            .Select(m =>
            {
                var shares = m.Ownerships.Where(o => o.Share is not null).Select(o => o.Share!).ToList();
                return new Row(m.MemberCode, m.LastName, m.FirstName, m.CareOf, m.StreetAddress, m.PostalAddress, m.Email,
                               m.Phone, m.WorkPhone, m.MobilePhone, m.IsBoardMember, m.Status == MemberStatus.Former,
                               m.Ownerships.Count,
                               string.Join(", ", shares.Select(s => s.House).Distinct().Order()),
                               string.Join(", ", shares.SelectMany(s => s.Weeks).Select(w => w.WeekNumber).Distinct().Order()),
                               string.Join(", ", m.Ownerships.Select(o => o.SearchCode).Order()),
                               m.Ownerships.Any(o => o.NeedsReview));
            })
            .Where(r => filter.Matches((r.LastName + " " + r.FirstName).Trim(), r.Code, r.PostalAddress, r.Former, r.NeedsReview))
            .ToList();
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
                              x.Phone, x.WorkPhone, x.MobilePhone, x.Board ? "Ja" : "Nej", x.Former ? "Tidigare" : "Aktiv"];
            for (var c = 0; c < text.Length; c++) ws.Cell(r, c + 1).SetValue(text[c] ?? "");
            ws.Cell(r, 13).SetValue(x.Shares);
            ws.Cell(r, 14).SetValue(x.Houses);
            ws.Cell(r, 15).SetValue(x.Weeks);
            ws.Cell(r, 16).SetValue(x.SearchCodes);
            ws.Cell(r, 17).SetValue(x.NeedsReview ? "Ja" : "Nej");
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

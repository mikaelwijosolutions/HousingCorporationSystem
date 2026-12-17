using System.Text;
using System.Text.Encodings.Web;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Web.Services;

/// <summary>
/// E-mails arrival answers and check-out reports to the addresses in Systeminställningar, when set and when
/// e-mail is configured. Failures are logged and never stop the member's action.
/// </summary>
public class ArrivalNotifier(ScopedDbContextFactory factory, SystemSettings settings, SmtpEmailSender mail,
                             NavigationManager nav, ILogger<ArrivalNotifier> logger)
{
    /// <summary>After a member sent an arrival form or answered "Kommer"/"Kommer inte".</summary>
    public async Task ArrivalAsync(int shareWeekId, int year)
    {
        try
        {
            var s = await settings.GetAsync();
            if (s.ArrivalRecipients.Count == 0 || !mail.IsConfigured) return;
            await using var db = await factory.CreateAsync(DataScope.Staff);
            var n = await db.ArrivalNotices.AsNoTracking().Include(x => x.ShareWeek)
                .SingleOrDefaultAsync(x => x.ShareWeekId == shareWeekId && x.Year == year);
            if (n?.ShareWeek is not { } w) return;

            var enc = HtmlEncoder.Default;
            var status = ArrivalText.Status(n.Status);
            var html = new StringBuilder();
            html.Append($"<p><b>Stuga {w.House}, vecka {w.WeekNumber} {year}</b> ({enc.Encode(ArrivalText.WeekDates(year, w.WeekNumber))}): <b>{enc.Encode(status)}</b></p>");
            html.Append("<table cellpadding=\"3\">");
            void Row(string label, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value)) html.Append($"<tr><td>{enc.Encode(label)}</td><td>{enc.Encode(value)}</td></tr>");
            }
            Row("Anmäld av", n.UpdatedBy);
            if (n.Status == ArrivalStatus.Coming)
            {
                Row("Namn", n.GuestName);
                Row("Antal personer", n.Guests?.ToString());
                Row("Telefon", n.ContactPhone);
                Row("E-post", n.ContactEmail);
                Row("Registreringsnummer", n.CarRegistration);
                Row("Husdjur", n.Pets switch { true => "Ja", false => "Nej", _ => null });
                if (n.LinenSets > 0) Row("Linneset", $"{n.LinenSets} st à {s.LinenSetPrice} kr");
                if (n.FirewoodCartons > 0) Row("Ved", $"{n.FirewoodCartons} kartong(er) à {s.FirewoodCartonPrice} kr");
                Row("Städning vid utcheckning", n.CleaningOrdered ? (s.CleaningPrice > 0 ? $"Ja, {s.CleaningPrice} kr" : "Ja") : "Nej");
                var cost = n.LinenSets * s.LinenSetPrice + n.FirewoodCartons * s.FirewoodCartonPrice + (n.CleaningOrdered ? s.CleaningPrice : 0);
                if (cost > 0) Row("Att betala", $"{cost:N0} kr");
            }
            Row("Meddelande", n.Note);
            html.Append("</table>");
            var link = nav.ToAbsoluteUri("admin/ankomstanmalningar").ToString();
            html.Append(EmailLayout.Button(link, "Öppna inkorgen för ankomstanmälningar"));

            var subject = n.Status == ArrivalStatus.Coming
                ? $"Ankomstanmälan stuga {w.House}, vecka {w.WeekNumber}"
                : $"{status}: stuga {w.House}, vecka {w.WeekNumber}";
            await SendAllAsync(s.ArrivalRecipients, $"{s.AssociationName}: {subject}", html.ToString());
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not e-mail the arrival notice for share-week {ShareWeek} {Year}", shareWeekId, year); }
    }

    /// <summary>After a member sent a check-out report.</summary>
    public async Task CheckOutAsync(int shareWeekId, int year)
    {
        try
        {
            var s = await settings.GetAsync();
            if (s.CheckOutRecipients.Count == 0 || !mail.IsConfigured) return;
            await using var db = await factory.CreateAsync(DataScope.Staff);
            var c = await db.CheckOutReports.AsNoTracking().Include(x => x.ShareWeek)
                .SingleOrDefaultAsync(x => x.ShareWeekId == shareWeekId && x.Year == year);
            if (c?.ShareWeek is not { } w) return;

            var enc = HtmlEncoder.Default;
            string YesNo(bool b) => b ? "Ja" : "<b>Nej</b>";
            var html = $"""
                <p><b>Utcheckning stuga {w.House}, vecka {w.WeekNumber} {year}</b></p>
                <table cellpadding="3">
                <tr><td>Av</td><td>{enc.Encode(c.SubmittedBy ?? "")}{(c.GuestName is null ? "" : $" ({enc.Encode(c.GuestName)})")}</td></tr>
                <tr><td>Telefon</td><td>{enc.Encode(c.ContactPhone ?? "")}</td></tr>
                <tr><td>Nyckeln återlämnad</td><td>{YesNo(c.KeyReturned)}</td></tr>
                <tr><td>Öppna spisen rengjord</td><td>{YesNo(c.FireplaceCleaned)}</td></tr>
                <tr><td>Allt betalt</td><td>{YesNo(c.EverythingPaid)}</td></tr>
                <tr><td>Slutstädning gjord/bokad</td><td>{YesNo(c.FinalCleaningDone)}</td></tr>
                <tr><td>Meddelande</td><td>{enc.Encode(c.Message ?? "")}</td></tr>
                </table>
                """;
            await SendAllAsync(s.CheckOutRecipients, $"{s.AssociationName}: Utcheckning stuga {w.House}, vecka {w.WeekNumber}", html);
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not e-mail the check-out for share-week {ShareWeek} {Year}", shareWeekId, year); }
    }

    private async Task SendAllAsync(IEnumerable<string> recipients, string subject, string html)
    {
        foreach (var to in recipients)
        {
            try { await mail.SendAsync(to, subject, html); }
            catch (Exception ex) { logger.LogWarning(ex, "Could not send '{Subject}' to {To}", subject, to); }
        }
    }
}

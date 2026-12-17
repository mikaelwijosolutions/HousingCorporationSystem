using System.Text.Encodings.Web;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Web.Services;

/// <summary>
/// Tells the other party in a marketplace deal by e-mail, when they have an address and e-mail is set up.
/// Failures are logged and never stop the action; the page shows the same status anyway.
/// </summary>
public class MarketNotifier(ScopedDbContextFactory factory, SystemSettings settings, SmtpEmailSender mail, NavigationManager nav,
    TransferConfirmationSender confirmations, AdminInboxSignal signal, ILogger<MarketNotifier> logger)
{
    public async Task NotifyAsync(MarketEvent? ev)
    {
        if (ev is null) return;
        // The board's list and menu badge change when a deal is accepted, decided or ends.
        signal.Notify();
        // The association confirms a completed transfer to both parties (stadgar § 26).
        if (ev.Kind == MarketEventKind.Completed && ev.TransferIds is { Count: > 0 } done) await confirmations.SendAsync(done);
        if (ev.Kind == MarketEventKind.InterestAccepted) await NotifyBoardAsync(ev);
        if (ev.NotifyMemberIds.Count == 0 || !mail.IsConfigured) return;
        try
        {
            await using var db = await factory.CreateAsync(DataScope.Staff);
            var listing = await db.ShareListings.AsNoTracking().Include(l => l.Share).ThenInclude(s => s!.Weeks)
                .SingleOrDefaultAsync(l => l.Id == ev.ListingId);
            if (listing?.Share is null) return;
            var what = $"andelen i stuga {listing.Share.House}, vecka {string.Join(", ", listing.Share.Weeks.Select(w => w.WeekNumber).Order())}";
            var text = ev.Kind switch
            {
                MarketEventKind.InterestRegistered => $"Någon har anmält intresse för {what} som du har lagt ut.",
                MarketEventKind.InterestAccepted => $"Ägaren har accepterat din intresseanmälan för {what}. Enligt stadgarna ska styrelsen godkänna överlåtelsen först. Vänta med betalningen tills du har fått besked om att styrelsen har godkänt den.",
                MarketEventKind.BoardApproved => $"Styrelsen har godkänt överlåtelsen av {what}. Nu kan köparen betala. Bekräfta i appen när affären är klar, så genomförs överlåtelsen.",
                MarketEventKind.BoardDeclined => $"Styrelsen har inte godkänt överlåtelsen av {what}. Motivering: {ev.Reason}. Andelen är utlagd igen.",
                MarketEventKind.InterestDeclined => $"Ägaren har tackat nej till din intresseanmälan för {what}.",
                MarketEventKind.InterestWithdrawn => $"En intresseanmälan för {what} har dragits tillbaka.",
                MarketEventKind.DealCancelled => $"Ägaren har avbrutit affären om {what}.",
                MarketEventKind.Confirmed => $"Den andra parten har bekräftat att affären om {what} är klar. Bekräfta du också, så genomförs överlåtelsen.",
                MarketEventKind.Completed => $"Affären om {what} är genomförd och andelen har bytt ägare.",
                MarketEventKind.ListingWithdrawn => $"{Capitalise(what)} är inte längre till salu.",
                _ => null,
            };
            if (text is null) return;
            var ids = ev.NotifyMemberIds.ToList();
            var emails = await db.Members.AsNoTracking().Where(m => ids.Contains(m.Id) && m.Email != null).Select(m => m.Email!).ToListAsync();
            var link = nav.ToAbsoluteUri("mina-affarer").ToString();
            var enc = HtmlEncoder.Default;
            var cfg = await settings.GetAsync();
            foreach (var to in emails)
            {
                try
                {
                    await mail.SendAsync(to, $"{cfg.AssociationName}: köp och byte av andelar",
                        $"<p>Hej!</p><p>{enc.Encode(text)}</p>{EmailLayout.Button(link, "Öppna Mina affärer")}{EmailLayout.Signature(cfg)}");
                }
                catch (Exception ex) { logger.LogWarning(ex, "Could not send marketplace e-mail to {To}", to); }
            }
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not send marketplace notifications for listing {Listing}", ev.ListingId); }
    }

    /// <summary>Tells the board members who have an e-mail address that a transfer waits for their approval.</summary>
    private async Task NotifyBoardAsync(MarketEvent ev)
    {
        if (!mail.IsConfigured) return;
        try
        {
            await using var db = await factory.CreateAsync(DataScope.Staff);
            var emails = await db.Members.AsNoTracking()
                .Where(m => m.IsBoardMember && m.Status == MemberStatus.Active && !m.IsTemporary && m.Email != null && m.Email != "")
                .Select(m => m.Email!).Distinct().ToListAsync();
            if (emails.Count == 0) return;
            var cfg = await settings.GetAsync();
            var link = nav.ToAbsoluteUri("styrelsen").ToString();
            foreach (var to in emails)
            {
                try
                {
                    await mail.SendAsync(to, $"{cfg.ShortName}: överlåtelse att godkänna",
                        "<p>Hej!</p><p>En överlåtelse på marknadsplatsen väntar på styrelsens godkännande (stadgarna § 5 och § 27). "
                        + "Köparen och säljaren kan inte slutföra affären förrän styrelsen har godkänt den.</p>"
                        + $"{EmailLayout.Button(link, "Öppna Styrelsen")}{EmailLayout.Signature(cfg)}");
                }
                catch (Exception ex) { logger.LogWarning(ex, "Could not send board e-mail to {To}", to); }
            }
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not notify the board about listing {Listing}", ev.ListingId); }
    }

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

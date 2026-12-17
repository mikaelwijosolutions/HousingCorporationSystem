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
public class MarketNotifier(ScopedDbContextFactory factory, SystemSettings settings, SmtpEmailSender mail, NavigationManager nav, ILogger<MarketNotifier> logger)
{
    public async Task NotifyAsync(MarketEvent? ev)
    {
        if (ev is null || ev.NotifyMemberIds.Count == 0 || !mail.IsConfigured) return;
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
                MarketEventKind.InterestAccepted => $"Ägaren har accepterat din intresseanmälan för {what}. Kontakta varandra och bekräfta i appen när affären är klar.",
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

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

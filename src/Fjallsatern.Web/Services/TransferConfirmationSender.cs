using System.Text.Encodings.Web;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Web.Services;

/// <summary>
/// Sends the association's confirmation of a transfer (stadgar § 26) by e-mail to the seller and the buyer who have an
/// address, and notes it on the transfer. Whoever has no e-mail (or when e-mail is not set up) stays on the board's
/// list "Bekräftelser att skicka" to get a printed letter. Failures never stop the transfer itself.
/// </summary>
public class TransferConfirmationSender(ScopedDbContextFactory factory, SystemSettings settings, SmtpEmailSender mail,
    AdminInboxSignal signal, ILogger<TransferConfirmationSender> logger)
{
    /// <summary>Returns how many confirmations went out by e-mail; the rest wait for a letter.</summary>
    public async Task<int> SendAsync(IEnumerable<int> transferIds)
    {
        var ids = transferIds.Distinct().ToList();
        var sent = 0;
        if (ids.Count == 0) return 0;
        try
        {
            if (!mail.IsConfigured) return 0;
            await using var db = await factory.CreateAsync(DataScope.Staff);
            var cfg = await settings.GetAsync();
            var enc = HtmlEncoder.Default;
            var done = await db.OwnershipTransfers.AsNoTracking().Where(t => ids.Contains(t.Id))
                .Select(t => new { t.Id, From = t.FromConfirmedAtUtc != null, To = t.ToConfirmedAtUtc != null })
                .ToDictionaryAsync(t => t.Id);
            foreach (var id in ids)
            {
                foreach (var toSeller in new[] { true, false })
                {
                    // Never send twice: skip whoever already got theirs (by e-mail or letter).
                    if (!done.TryGetValue(id, out var d) || (toSeller ? d.From : d.To)) continue;
                    var letter = await TransferConfirmations.LetterAsync(db, id, toSeller);
                    if (letter is null || string.IsNullOrWhiteSpace(letter.Email)) continue;
                    try
                    {
                        var body = $"<p>Hej {enc.Encode(letter.Name)}!</p>"
                                   + string.Concat(letter.Paragraphs.Select(p => $"<p>{enc.Encode(p)}</p>"))
                                   + EmailLayout.Signature(cfg);
                        await mail.SendAsync(letter.Email, $"{cfg.ShortName}: {letter.Subject}", body);
                        await TransferConfirmations.MarkSentAsync(db, id, toSeller, TransferConfirmations.ByEmail);
                        sent++;
                    }
                    catch (Exception ex) { logger.LogWarning(ex, "Could not send transfer confirmation {Transfer} to {To}", id, letter.Email); }
                }
            }
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not send transfer confirmations"); }
        finally { signal.Notify(); }
        return sent;
    }
}

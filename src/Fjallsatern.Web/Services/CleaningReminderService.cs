using System.Text.Encodings.Web;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Web.Services;

/// <summary>
/// Every few minutes: e-mails guests who registered arrival for this week but haven't ordered cleaning,
/// once per stay, between the reminder time and the deadline (see <see cref="CleaningRules"/>). A reminder that
/// was due while the app was asleep goes out when it starts again, as long as the deadline hasn't passed.
/// </summary>
public class CleaningReminderService(IServiceScopeFactory scopes, SystemSettings settings, SmtpEmailSender mail,
                                     IConfiguration config, ILogger<CleaningReminderService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the app start (and migrate) first.
        try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); } catch (OperationCanceledException) { return; }
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogWarning(ex, "Cleaning reminders failed; trying again in {Interval}", Interval); }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>Sends the reminders that are due now. Returns how many were sent.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct = default)
    {
        var s = await settings.GetAsync(ct);
        if (!s.CleaningReminderEnabled || !mail.IsConfigured) return 0;
        var now = ArrivalText.NowLocal();
        var sent = 0;

        using var scope = scopes.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<ScopedDbContextFactory>();
        await using var db = await factory.CreateAsync(DataScope.Staff, ct);
        foreach (var (year, week) in CleaningRules.CandidateWeeks(DateOnly.FromDateTime(now)))
        {
            var due = await db.ArrivalNotices
                .Include(n => n.ShareWeek)
                .Where(n => n.Year == year && n.ShareWeek!.WeekNumber == week && n.Status == ArrivalStatus.Coming
                            && !n.CleaningOrdered && n.CleaningReminderSentAtUtc == null)
                .ToListAsync(ct);
            foreach (var n in due.Where(n => CleaningRules.ReminderDue(s, n, week, now)))
            {
                var to = await RecipientAsync(db, n, ct);
                if (to is null)
                {
                    logger.LogInformation("No e-mail for the cleaning reminder, house {House} week {Week} {Year}", n.ShareWeek!.House, week, year);
                    n.CleaningReminderSentAtUtc = DateTime.UtcNow; // nobody to remind; don't look again
                    continue;
                }
                try
                {
                    await mail.SendAsync(to, $"Påminnelse: beställ städning senast {CleaningRules.Deadline(s, year, week):yyyy-MM-dd}",
                        Body(s, n, year, week));
                    n.CleaningReminderSentAtUtc = DateTime.UtcNow;
                    sent++;
                }
                catch (Exception ex) { logger.LogWarning(ex, "Could not send the cleaning reminder for notice {Id}", n.Id); }
            }
        }
        if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(ct);
        if (sent > 0) logger.LogInformation("Sent {Count} cleaning reminder(s)", sent);
        return sent;
    }

    /// <summary>The e-mail given on the arrival form, else the e-mail of the member who sent it.</summary>
    private static async Task<string?> RecipientAsync(AppDbContext db, ArrivalNotice n, CancellationToken ct)
    {
        if (Valid(n.ContactEmail) is { } e) return e;
        if (n.UpdatedByMemberId is int id)
            return Valid(await db.Members.Where(m => m.Id == id).Select(m => m.Email).SingleOrDefaultAsync(ct));
        return null;
    }

    private static string? Valid(string? e) =>
        !string.IsNullOrWhiteSpace(e) && System.Net.Mail.MailAddress.TryCreate(e.Trim(), out var a) && a.Address == e.Trim() ? e.Trim() : null;

    private string Body(SettingsValues s, ArrivalNotice n, int year, int week)
    {
        var enc = HtmlEncoder.Default;
        var house = n.ShareWeek!.House;
        var link = $"{PublicLinks.BaseUrl(s, config)}ankomstanmalan?vecka={n.ShareWeekId}&ar={year}";
        var (_, end) = ArrivalService.DatesOf(year, week);
        return $"""
            <p>Hej{(string.IsNullOrWhiteSpace(n.GuestName) ? "" : " " + enc.Encode(n.GuestName))}!</p>
            <p>Vi hoppas att ni trivs i stuga {house} den här veckan. Ni har inte beställt städning till utcheckningen
            {end:yyyy-MM-dd}.</p>
            <p>Vill ni att föreningen städar huset när ni åker? Beställ då senast <b>{enc.Encode(CleaningRules.Format(CleaningRules.Deadline(s, year, week)))}</b>
            genom att kryssa i städning på ankomstanmälan.{(s.CleaningPrice > 0 ? $" Städningen kostar {s.CleaningPrice:N0} kr." : "")}</p>
            {EmailLayout.Button(link, "Beställ städning")}
            <p>Städar ni själva behöver ni inte göra något. Kom ihåg utcheckningen när ni åker.</p>
            {EmailLayout.Signature(s)}
            """;
    }
}

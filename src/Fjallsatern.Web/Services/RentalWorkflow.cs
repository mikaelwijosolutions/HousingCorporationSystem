using System.Text;
using System.Text.Encodings.Web;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Fjallsatern.Core.Security;
using Fjallsatern.Core.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Web.Services;

/// <summary>
/// The web side of renting weeks (<see cref="RentalService"/>): the login made for the person who sends a
/// request, and the e-mails. E-mail failures are logged and never undo what was saved.
/// </summary>
public class RentalWorkflow(IServiceScopeFactory scopes, ScopedDbContextFactory factory, IFieldProtector protector,
                            SystemSettings settings, SmtpEmailSender mail, AdminInboxSignal inbox, ILogger<RentalWorkflow> logger)
{
    /// <summary>What the person sees after sending the form.</summary>
    public sealed record SubmitOutcome(int? RequestId, IReadOnlyList<string> Errors, bool LoginCreated, string? PasswordLink)
    {
        public bool Succeeded => Errors.Count == 0;
    }

    /// <summary>Weeks that can be requested on the public page.</summary>
    public async Task<List<AvailableWeek>> AvailableAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateAsync(DataScope.Staff, ct);
        return await RentalService.GetAvailableAsync(db, ArrivalText.Today(), ct);
    }

    /// <summary>
    /// Saves a request from the public page, makes a login when that is safe (see <see cref="RentalService.SubmitAsync"/>),
    /// and e-mails the person and the administrators.
    /// </summary>
    public async Task<SubmitOutcome> SubmitAsync(RentalApplication application, string baseUri)
    {
        int requestId, memberId;
        bool loginReady;
        await using (var db = await factory.CreateAsync(DataScope.Staff))
        {
            db.Actor = "Intresseanmälan (webb)";
            var result = await RentalService.SubmitAsync(db, protector, application, ArrivalText.Today());
            if (!result.Succeeded) return new(null, result.Errors, false, null);
            (requestId, memberId, loginReady) = (result.RequestId!.Value, result.MemberId!.Value, result.LoginReady);
        }
        logger.LogInformation("Rental request {Request} received for member {Member}", requestId, memberId);
        inbox.Notify();

        string? link = null;
        var created = false;
        if (loginReady)
        {
            try { (created, link) = await EnsureLoginAsync(requestId, memberId, application.Email!.Trim(), baseUri); }
            catch (Exception ex) { logger.LogError(ex, "Could not create a login for rental request {Request}", requestId); }
        }

        await SendReceivedAsync(requestId, link, baseUri);
        await NotifyAdminsAsync(requestId, baseUri);
        // Without e-mail the person gets the password link on the page instead.
        return new(requestId, [], created, mail.IsConfigured ? null : link);
    }

    /// <summary>
    /// Gives the member a login with the e-mail if they have none: no password yet, a link to choose one. An e-mail
    /// that another login already uses is left alone, and the request gets a remark for the administrators.
    /// </summary>
    private async Task<(bool Created, string? Link)> EnsureLoginAsync(int requestId, int memberId, string email, string baseUri)
    {
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.Users.AnyAsync(u => u.MemberId == memberId)) return (false, null);

        var other = await um.FindByEmailAsync(email) ?? await um.FindByNameAsync(email);
        if (other is not null)
        {
            await using var sdb = await factory.CreateAsync(DataScope.Staff);
            var r = await sdb.RentalRequests.SingleAsync(x => x.Id == requestId);
            r.LoginReady = false;
            r.Remark = Join(r.Remark, "E-postadressen används redan av en annan inloggning, så ingen ny inloggning skapades. "
                                      + "Koppla rätt inloggning till medlemmen under Användare, eller bjud in med en annan adress.");
            await sdb.SaveChangesAsync();
            return (false, null);
        }

        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, MemberId = memberId };
        var result = await um.CreateAsync(user);
        if (result.Succeeded) result = await um.AddToRoleAsync(user, Roles.Member);
        if (!result.Succeeded)
        {
            logger.LogWarning("Could not create a login for rental request {Request}: {Errors}", requestId,
                              string.Join("; ", result.Errors.Select(e => e.Description)));
            return (false, null);
        }
        logger.LogInformation("Audit: created login {User} for member {Member} from rental request {Request}", email, memberId, requestId);
        db.MemberChanges.Add(new MemberChange
        {
            MemberId = memberId, Field = "Inloggning", NewValue = $"Skapad från intresseanmälan ({email})",
            Actor = "Intresseanmälan (webb)", AtUtc = DateTime.UtcNow,
            MemberName = await db.Members.IgnoreQueryFilters().Where(m => m.Id == memberId)
                .Select(m => (m.FirstName + " " + m.LastName).Trim()).SingleOrDefaultAsync(),
        });
        await db.SaveChangesAsync();

        var token = await um.GeneratePasswordResetTokenAsync(user);
        var code = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));
        return (true, $"{baseUri.TrimEnd('/')}/Account/ResetPassword?code={code}&email={Uri.EscapeDataString(email)}");
    }

    /// <summary>Approves weeks of a request and e-mails the decision, the rent and how to pay it.</summary>
    public async Task<IReadOnlyList<string>> ApproveAsync(int requestId, IReadOnlyCollection<int> weekIds, decimal? fee, string? note,
                                                          string decidedBy, string baseUri)
    {
        await using (var db = await factory.CreateAsync(DataScope.Staff))
        {
            db.Actor = decidedBy;
            var errors = await RentalService.ApproveAsync(db, requestId, weekIds, fee, note, decidedBy);
            if (errors.Count > 0) return errors;
        }
        logger.LogInformation("Audit: {User} approved rental request {Request}", decidedBy, requestId);
        inbox.Notify();
        await SendDecisionAsync(requestId, baseUri);
        await NotifyOwnersAsync(requestId);
        return [];
    }

    /// <summary>Declines a request and e-mails the explanation.</summary>
    public async Task<IReadOnlyList<string>> DeclineAsync(int requestId, string? note, string decidedBy, string baseUri)
    {
        await using (var db = await factory.CreateAsync(DataScope.Staff))
        {
            var errors = await RentalService.DeclineAsync(db, requestId, note, decidedBy);
            if (errors.Count > 0) return errors;
        }
        logger.LogInformation("Audit: {User} declined rental request {Request}", decidedBy, requestId);
        inbox.Notify();
        await SendDecisionAsync(requestId, baseUri);
        return [];
    }

    // ---- E-mail ----

    private async Task SendReceivedAsync(int requestId, string? passwordLink, string baseUri)
    {
        if (!mail.IsConfigured) return;
        try
        {
            var (r, weeks) = await LoadAsync(requestId);
            var s = await settings.GetAsync();
            var enc = HtmlEncoder.Default;
            var html = new StringBuilder();
            html.Append($"<p>Hej {enc.Encode(r.FirstName)}!</p>");
            html.Append($"<p>Tack för din intresseanmälan till {enc.Encode(s.AssociationName)}. Vi har tagit emot den som ärende nr <b>{r.Id}</b> och återkommer med besked via e-post.</p>");
            html.Append(WeekList(weeks));
            if (passwordLink is not null)
                html.Append($"<p>Vi har skapat en inloggning åt dig så att du kan följa ärendet. <a href=\"{enc.Encode(passwordLink)}\">Välj ditt lösenord här</a> "
                            + "(länken gäller i ett dygn, därefter kan du använda ”Glömt lösenord”). Du loggar in med din e-postadress, eller med BankID.</p>");
            else if (r.LoginReady)
                html.Append($"<p>Du kan följa ärendet under Mina sidor när du <a href=\"{enc.Encode(baseUri.TrimEnd('/') + "/Account/Login")}\">loggar in</a>.</p>");
            html.Append("<p>Godkänns uthyrningen hittar du veckan under Mina sidor, där du också gör ankomstanmälan innan du åker upp.</p>");
            html.Append(Signature(s));
            await mail.SendAsync(r.Email, $"{s.ShortName}: vi har tagit emot din intresseanmälan (ärende {r.Id})", html.ToString());
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not e-mail the receipt for rental request {Request}", requestId); }
    }

    private async Task NotifyAdminsAsync(int requestId, string baseUri)
    {
        try
        {
            var s = await settings.GetAsync();
            if (s.RentalRecipients.Count == 0 || !mail.IsConfigured) return;
            var (r, weeks) = await LoadAsync(requestId);
            var enc = HtmlEncoder.Default;
            var link = baseUri.TrimEnd('/') + "/admin/uthyrning";
            var html = $"""
                <p><b>Ny intresseanmälan, ärende {r.Id}</b> från {enc.Encode(r.FullName)} ({enc.Encode(r.Email)}, {enc.Encode(r.MobilePhone)}).</p>
                {WeekList(weeks)}
                {(r.CreatedMember ? "<p>Personen fanns inte i registret och har lagts upp som tillfällig medlem.</p>" : "<p>Personen finns redan i medlemsregistret.</p>")}
                {(r.Remark is null ? "" : $"<p><b>Att kontrollera:</b> {enc.Encode(r.Remark)}</p>")}
                <p><a href="{enc.Encode(link)}">Öppna Uthyrning för att godkänna eller avböja</a></p>
                """;
            foreach (var to in s.RentalRecipients)
            {
                try { await mail.SendAsync(to, $"{s.ShortName}: ny intresseanmälan (ärende {r.Id})", html); }
                catch (Exception ex) { logger.LogWarning(ex, "Could not send the rental notice to {To}", to); }
            }
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not notify administrators about rental request {Request}", requestId); }
    }

    private async Task SendDecisionAsync(int requestId, string baseUri)
    {
        if (!mail.IsConfigured) return;
        try
        {
            var (r, weeks) = await LoadAsync(requestId);
            var s = await settings.GetAsync();
            var enc = HtmlEncoder.Default;
            var html = new StringBuilder();
            html.Append($"<p>Hej {enc.Encode(r.FirstName)}!</p>");
            string subject;
            if (r.Status == RentalRequestStatus.Approved)
            {
                subject = $"{s.ShortName}: din uthyrning är godkänd (ärende {r.Id})";
                html.Append($"<p>Din intresseanmälan, ärende nr {r.Id}, är <b>godkänd</b> för:</p>");
                html.Append(WeekList(weeks.Where(w => w.Status == RentalWeekStatus.Approved)));
                if (weeks.Any(w => w.Status == RentalWeekStatus.Declined))
                {
                    html.Append("<p>Följande veckor kunde vi tyvärr inte hyra ut:</p>");
                    html.Append(WeekList(weeks.Where(w => w.Status == RentalWeekStatus.Declined)));
                }
                if (r.DecisionNote is not null) html.Append($"<p>{Lines(r.DecisionNote)}</p>");
                if (r.Fee is decimal fee && fee > 0)
                    html.Append($"<p><b>Avgift att betala: {fee:N0} kr.</b> Ange ärendenummer {r.Id} när du betalar.</p>");
                if (s.RentalPaymentInfo is { Length: > 0 } pay) html.Append($"<p>{Lines(pay)}</p>");
                html.Append($"<p>Veckan finns nu under <a href=\"{enc.Encode(baseUri.TrimEnd('/') + "/mina-sidor")}\">Mina sidor</a>. "
                            + "Gör ankomstanmälan där innan du åker upp: utan ankomstanmälan får du ingen nyckel och värmen slås inte på.</p>");
            }
            else
            {
                subject = $"{s.ShortName}: besked om din intresseanmälan (ärende {r.Id})";
                html.Append($"<p>Tyvärr kan vi inte godkänna din intresseanmälan, ärende nr {r.Id}, för:</p>");
                html.Append(WeekList(weeks));
                if (r.DecisionNote is not null) html.Append($"<p>{Lines(r.DecisionNote)}</p>");
                html.Append("<p>Du är välkommen att anmäla intresse för andra veckor.</p>");
            }
            html.Append(Signature(s));
            await mail.SendAsync(r.Email, subject, html.ToString());
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not e-mail the decision for rental request {Request}", requestId); }
    }

    /// <summary>Tells the owners who put a week out that it has been rented.</summary>
    private async Task NotifyOwnersAsync(int requestId)
    {
        if (!mail.IsConfigured) return;
        try
        {
            await using var db = await factory.CreateAsync(DataScope.Staff);
            var weeks = await db.RentalRequestWeeks.AsNoTracking()
                .Where(w => w.RequestId == requestId && w.Status == RentalWeekStatus.Approved && w.OfferId != null)
                .Select(w => new { w.ShareId, w.Year, w.ShareWeek!.House, w.ShareWeek.WeekNumber })
                .ToListAsync();
            var s = await settings.GetAsync();
            foreach (var w in weeks)
            {
                var emails = await db.Ownerships.AsNoTracking()
                    .Where(o => o.ShareId == w.ShareId && o.Category != OwnerCategory.Excluded && o.Member!.Email != null)
                    .Select(o => o.Member!.Email!).Distinct().ToListAsync();
                var text = $"<p>Hej!</p><p>Din vecka i stuga {w.House}, vecka {w.WeekNumber} {w.Year} ({HtmlEncoder.Default.Encode(RentalText.Dates(w.Year, w.WeekNumber))}), "
                           + "som du lade ut för uthyrning, är nu uthyrd via föreningen.</p>" + Signature(s);
                foreach (var to in emails)
                {
                    try { await mail.SendAsync(to, $"{s.ShortName}: din vecka {w.WeekNumber} är uthyrd", text); }
                    catch (Exception ex) { logger.LogWarning(ex, "Could not tell owner {To} about the rental", to); }
                }
            }
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not notify owners about rental request {Request}", requestId); }
    }

    private sealed record WeekLine(int House, int WeekNumber, int Year, RentalWeekStatus Status);

    private async Task<(RentalRequest Request, List<WeekLine> Weeks)> LoadAsync(int requestId)
    {
        await using var db = await factory.CreateAsync(DataScope.Staff);
        var r = await db.RentalRequests.AsNoTracking().SingleAsync(x => x.Id == requestId);
        var weeks = await db.RentalRequestWeeks.AsNoTracking().Where(w => w.RequestId == requestId)
            .Select(w => new WeekLine(w.ShareWeek!.House, w.ShareWeek.WeekNumber, w.Year, w.Status))
            .ToListAsync();
        return (r, weeks.OrderBy(w => w.Year).ThenBy(w => w.WeekNumber).ThenBy(w => w.House).ToList());
    }

    private static string WeekList(IEnumerable<WeekLine> weeks)
    {
        var enc = HtmlEncoder.Default;
        return "<ul>" + string.Concat(weeks.Select(w =>
            $"<li>Stuga {w.House}, vecka {w.WeekNumber} {w.Year} ({enc.Encode(RentalText.Dates(w.Year, w.WeekNumber))})</li>")) + "</ul>";
    }

    private static string Lines(string text) => HtmlEncoder.Default.Encode(text).Replace("\n", "<br>");

    private static string Signature(SettingsValues s)
    {
        var enc = HtmlEncoder.Default;
        return $"<p>Vänliga hälsningar<br>{enc.Encode(s.AssociationName)}<br>{enc.Encode(s.ContactEmail)}{(s.Phone is { Length: > 0 } p ? "<br>" + enc.Encode(p) : "")}</p>";
    }

    private static string Join(string? a, string b) => string.IsNullOrWhiteSpace(a) ? b : $"{a} {b}";
}

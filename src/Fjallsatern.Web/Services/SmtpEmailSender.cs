using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using System.Text.Encodings.Web;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Integrations;
using Fjallsatern.Core.Services;
using Microsoft.AspNetCore.Identity;

namespace Fjallsatern.Web.Services;

/// <summary>SMTP settings, section "Smtp". Keep the password in a secret store or appsettings on the server, never in git.</summary>
public class SmtpOptions
{
    /// <summary>For simply.com: websmtp.simply.com</summary>
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    /// <summary>STARTTLS on port 587.</summary>
    public bool EnableSsl { get; set; } = true;
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";
    public string From { get; set; } = "";
    public string FromName { get; set; } = "Fjällsätern";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From);
}

/// <summary>
/// Sends the app's e-mail (invitations, password resets, notices). Every mail gets the association's layout
/// (<see cref="EmailLayout"/>): logo sent inline, name, contact details and a plain-text version. With "GraphMail" set
/// it goes through Microsoft Graph (Microsoft 365) as Smtp:From; otherwise over SMTP.
/// </summary>
public class SmtpEmailSender(SmtpOptions options, GraphMailClient graph, SystemSettings settings, IWebHostEnvironment env,
                             IConfiguration config, ILogger<SmtpEmailSender> logger) : IEmailSender<ApplicationUser>
{
    /// <summary>Built-in logo for mail (PNG; WebP and ICO don't show in Outlook).</summary>
    private const string DefaultLogoPath = "img/lodjuret-mail.png";

    private sealed record CachedLogo(long? Version, EmailImage? Image);
    private volatile CachedLogo? _logo;

    private bool UseGraph => graph.IsConfigured && !string.IsNullOrWhiteSpace(options.From);

    public bool IsConfigured => UseGraph || options.IsConfigured;

    /// <summary>Sends <paramref name="bodyHtml"/> (the message only) in the association's layout.</summary>
    public async Task SendAsync(string to, string subject, string bodyHtml)
    {
        var s = await settings.GetAsync();
        // Every subject carries the association's name (Mikael 2026-12-17: "Brf Fjällsätern", never the system's name).
        subject = EmailLayout.Subject(s, subject);
        // Test environments: "[TEST]" in the subject and a red banner, so a staging mail is never taken for a real one.
        if (!env.IsProduction())
        {
            subject = MailEnvironment.TestSubject(subject);
            bodyHtml = MailEnvironment.TestBanner(env.EnvironmentName) + bodyHtml;
        }
        // Links always use this environment's public address, whichever of its host names the sender used.
        // The address is set in Systeminställningar ("Adress i länkar"), else App:PublicHost; it may differ from where the site is hosted.
        bodyHtml = MailEnvironment.RewriteLinks(bodyHtml, PublicLinks.Host(s, config), MailEnvironment.SplitHosts(config["AllowedHosts"]));
        var mail = EmailLayout.Build(s, subject, bodyHtml, await LogoAsync(s));
        var fromName = string.IsNullOrWhiteSpace(s.AssociationName) ? options.FromName : s.AssociationName;
        if (UseGraph)
        {
            await graph.SendAsync(options.From, fromName, to, mail.Subject, mail.Html, mail.InlineImages, mail.ReplyTo);
            logger.LogInformation("Sent e-mail '{Subject}' to {To} via Microsoft Graph", subject, to);
            return;
        }
        if (!options.IsConfigured) throw new InvalidOperationException("E-post är inte inställd (Smtp eller GraphMail i konfigurationen).");
        using var msg = new MailMessage
        {
            From = new MailAddress(options.From, fromName),
            Subject = mail.Subject,
            SubjectEncoding = Encoding.UTF8,
            BodyEncoding = Encoding.UTF8,
        };
        msg.To.Add(to);
        if (mail.ReplyTo is { } replyTo && MailAddress.TryCreate(replyTo, out var r)) msg.ReplyToList.Add(r);
        // multipart/alternative: plain text first, then HTML with the logo as a related inline image.
        msg.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(mail.Text, Encoding.UTF8, MediaTypeNames.Text.Plain));
        var htmlView = AlternateView.CreateAlternateViewFromString(mail.Html, Encoding.UTF8, MediaTypeNames.Text.Html);
        foreach (var img in mail.InlineImages)
            htmlView.LinkedResources.Add(new LinkedResource(new MemoryStream(img.Data), img.ContentType) { ContentId = img.ContentId });
        msg.AlternateViews.Add(htmlView);
        using var client = new SmtpClient(options.Host, options.Port)
        {
            EnableSsl = options.EnableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Credentials = string.IsNullOrEmpty(options.UserName) ? null : new NetworkCredential(options.UserName, options.Password),
        };
        await client.SendMailAsync(msg);
        logger.LogInformation("Sent e-mail '{Subject}' to {To}", subject, to);
    }

    /// <summary>
    /// The uploaded logo when it is PNG, JPEG or GIF (what all mail programs show), otherwise the built-in one.
    /// Cached until a new logo is uploaded.
    /// </summary>
    private async Task<EmailImage?> LogoAsync(SettingsValues s)
    {
        if (_logo is { } cached && cached.Version == s.LogoVersion) return cached.Image;
        EmailImage? image = null;
        try
        {
            if (s.LogoVersion is not null && await settings.GetFileAsync(SystemSettings.LogoKey) is { } file
                && file.ContentType is "image/png" or "image/jpeg" or "image/gif")
            {
                var ext = file.ContentType switch { "image/png" => "png", "image/jpeg" => "jpg", _ => "gif" };
                image = new EmailImage(EmailLayout.LogoContentId, $"logo.{ext}", file.ContentType, file.Data);
            }
            else if (env.WebRootFileProvider.GetFileInfo(DefaultLogoPath) is { Exists: true } builtIn)
            {
                await using var stream = builtIn.CreateReadStream();
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                image = new EmailImage(EmailLayout.LogoContentId, "logo.png", "image/png", ms.ToArray());
            }
        }
        catch (Exception ex) { logger.LogWarning(ex, "Could not load the logo for e-mail; sending without it"); }
        _logo = new CachedLogo(s.LogoVersion, image);
        return image;
    }

    /// <summary>Invitation to a new user, with a link where they choose their password.</summary>
    public async Task SendInvitationAsync(string email, string link, IEnumerable<string> permissions, string? memberName)
    {
        var s = await settings.GetAsync();
        var enc = HtmlEncoder.Default;
        var perms = string.Join(", ", permissions);
        await SendAsync(email, $"Inbjudan till {s.AssociationName}",
            $"""
            <p>Hej!</p>
            <p>Du har fått ett konto i {enc.Encode(s.AssociationName)}s medlemssystem.</p>
            {(perms.Length > 0 ? $"<p>Behörigheter: {enc.Encode(perms)}</p>" : "")}
            {(memberName is null ? "" : $"<p>Kontot är kopplat till andelsägaren {enc.Encode(memberName)}, så du ser dina andelar och avgifter under Mina sidor.</p>")}
            <p>Välj ditt lösenord med knappen nedan. Länken gäller i ett dygn.</p>
            {EmailLayout.Button(link, "Välj lösenord")}
            <p>Logga sedan in med din e-postadress och slå på tvåstegsverifiering under Konto.</p>
            {EmailLayout.Signature(s)}
            """);
    }

    /// <summary>To a delägare whom the huvudägare (with the association's approval) took off a share.</summary>
    public async Task SendCoOwnerRemovedAsync(string email, string name, string shareText)
    {
        var s = await settings.GetAsync();
        var enc = HtmlEncoder.Default;
        await SendAsync(email, $"Du är inte längre delägare – {s.AssociationName}",
            $"""
            <p>Hej {enc.Encode(name)}!</p>
            <p>Du är inte längre registrerad som delägare på {enc.Encode(shareText)} i {enc.Encode(s.AssociationName)}.
            Huvudägaren har begärt ändringen och föreningen har godkänt den.</p>
            <p>Du ser därför inte längre andelen under Mina sidor. Tror du att det är fel, kontakta föreningen.</p>
            {EmailLayout.Signature(s)}
            """);
    }

    /// <summary>To a user whose login an administrator disconnected from a share owner.</summary>
    public async Task SendLoginUnlinkedAsync(string email, string? memberName)
    {
        var s = await settings.GetAsync();
        var enc = HtmlEncoder.Default;
        await SendAsync(email, $"Din inloggning är bortkopplad – {s.AssociationName}",
            $"""
            <p>Hej!</p>
            <p>Din inloggning ({enc.Encode(email)}) i {enc.Encode(s.AssociationName)}s medlemssystem är inte längre kopplad till
            {(memberName is null ? "en andelsägare" : "andelsägaren " + enc.Encode(memberName))}. Du ser därför inte längre andelar och avgifter under Mina sidor.</p>
            <p>Tror du att det är fel, kontakta föreningen.</p>
            {EmailLayout.Signature(s)}
            """);
    }

    // Identity's own mails (forgot password etc.) are skipped with a warning when SMTP isn't set up, as before.
    private Task SendOrSkipAsync(string to, string subject, string html)
    {
        if (IsConfigured) return SendAsync(to, subject, html);
        logger.LogWarning("E-mail is not configured; did not send '{Subject}' to {To}", subject, to);
        return Task.CompletedTask;
    }

    private string Greeting => EmailLayout.Signature(settings.Current);

    public Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink) =>
        SendOrSkipAsync(email, "Bekräfta din e-postadress",
            "<p>Hej!</p><p>Bekräfta att det är din e-postadress med knappen nedan.</p>"
            + EmailLayout.Button(confirmationLink, "Bekräfta e-postadressen")
            + "<p>Har du inte bett om det här kan du bortse från mejlet.</p>" + Greeting);

    public Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink) =>
        SendOrSkipAsync(email, "Återställ ditt lösenord",
            "<p>Hej!</p><p>Någon (förhoppningsvis du) har bett om att få återställa lösenordet. Välj ett nytt med knappen nedan. Länken gäller i ett dygn.</p>"
            + EmailLayout.Button(resetLink, "Välj nytt lösenord")
            + "<p>Har du inte bett om det här kan du bortse från mejlet, lösenordet ändras inte.</p>" + Greeting);

    public Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode) =>
        SendOrSkipAsync(email, "Återställ ditt lösenord",
            $"<p>Hej!</p><p>Din kod för att återställa lösenordet: <b>{HtmlEncoder.Default.Encode(resetCode)}</b></p>"
            + "<p>Har du inte bett om det här kan du bortse från mejlet.</p>" + Greeting);
}

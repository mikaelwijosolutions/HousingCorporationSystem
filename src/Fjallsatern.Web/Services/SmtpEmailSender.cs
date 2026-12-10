using System.Net;
using System.Net.Mail;
using System.Text.Encodings.Web;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Integrations;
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
/// Sends the app's e-mail (invitations, password resets). With "GraphMail" set it goes through Microsoft Graph
/// (Microsoft 365) as Smtp:From; otherwise over SMTP.
/// </summary>

public class SmtpEmailSender(SmtpOptions options, GraphMailClient graph, ILogger<SmtpEmailSender> logger) : IEmailSender<ApplicationUser>
{
    private bool UseGraph => graph.IsConfigured && !string.IsNullOrWhiteSpace(options.From);

    public bool IsConfigured => UseGraph || options.IsConfigured;

    public async Task SendAsync(string to, string subject, string html)
    {
        if (UseGraph)
        {
            await graph.SendAsync(options.From, options.FromName, to, subject, html);
            logger.LogInformation("Sent e-mail '{Subject}' to {To} via Microsoft Graph", subject, to);
            return;
        }
        if (!options.IsConfigured) throw new InvalidOperationException("E-post är inte inställd (Smtp eller GraphMail i konfigurationen).");
        using var msg = new MailMessage
        {
            From = new MailAddress(options.From, options.FromName),
            Subject = subject,
            Body = html,
            IsBodyHtml = true,
        };
        msg.To.Add(to);
        using var client = new SmtpClient(options.Host, options.Port)
        {
            EnableSsl = options.EnableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            Credentials = string.IsNullOrEmpty(options.UserName) ? null : new NetworkCredential(options.UserName, options.Password),
        };
        await client.SendMailAsync(msg);
        logger.LogInformation("Sent e-mail '{Subject}' to {To}", subject, to);
    }

    /// <summary>Invitation to a new user, with a link where they choose their password.</summary>
    public Task SendInvitationAsync(string email, string link, IEnumerable<string> permissions, string? memberName)
    {
        var enc = HtmlEncoder.Default;
        var perms = string.Join(", ", permissions);
        return SendAsync(email, "Inbjudan till Fjällsätern",
            $"""
            <p>Hej!</p>
            <p>Du har fått ett konto i Fjällsäterns medlemssystem.</p>
            {(perms.Length > 0 ? $"<p>Behörigheter: {enc.Encode(perms)}</p>" : "")}
            {(memberName is null ? "" : $"<p>Kontot är kopplat till andelsägaren {enc.Encode(memberName)}, så du ser dina andelar och avgifter under Mina sidor.</p>")}
            <p><a href="{enc.Encode(link)}">Välj ditt lösenord här</a>. Länken gäller i ett dygn.</p>
            <p>Logga sedan in med din e-postadress och slå på tvåstegsverifiering under Konto.</p>
            """);
    }

    // Identity's own mails (forgot password etc.) are skipped with a warning when SMTP isn't set up, as before.
    private Task SendOrSkipAsync(string to, string subject, string html)
    {
        if (IsConfigured) return SendAsync(to, subject, html);
        logger.LogWarning("E-mail is not configured; did not send '{Subject}' to {To}", subject, to);
        return Task.CompletedTask;
    }

    public Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink) =>
        SendOrSkipAsync(email, "Bekräfta din e-postadress", $"<p><a href=\"{confirmationLink}\">Klicka här</a> för att bekräfta din e-postadress.</p>");

    public Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink) =>
        SendOrSkipAsync(email, "Återställ ditt lösenord", $"<p><a href=\"{resetLink}\">Klicka här</a> för att välja ett nytt lösenord. Länken gäller i ett dygn.</p>");

    public Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode) =>
        SendOrSkipAsync(email, "Återställ ditt lösenord", $"<p>Din kod för att återställa lösenordet: {HtmlEncoder.Default.Encode(resetCode)}</p>");
}

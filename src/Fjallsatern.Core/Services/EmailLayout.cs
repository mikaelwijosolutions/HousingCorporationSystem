using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;

namespace Fjallsatern.Core.Services;

/// <summary>An image sent inside the mail (referenced as <c>cid:{ContentId}</c>), so it shows without loading anything from the web.</summary>
public sealed record EmailImage(string ContentId, string FileName, string ContentType, byte[] Data);

/// <summary>A finished mail: the HTML in the association's layout, a plain-text version, and the inline images.</summary>
public sealed record EmailContent(string Subject, string Html, string Text, IReadOnlyList<EmailImage> InlineImages, string? ReplyTo);

/// <summary>
/// The one layout every mail from the app uses: the association's logo and name at the top, the message in a white
/// card, and the association's contact details at the bottom, with a note on what the association never asks for by
/// e-mail. Callers write only the message (simple HTML: p, b, ul/li, table, a) and use <see cref="Button"/> for the
/// main link. Built with tables and inline styles so it looks the same in Outlook, Gmail and phone mail apps.
/// </summary>
public static partial class EmailLayout
{
    public const string LogoContentId = "logo";

    private const string Green = "#1F4D3F";
    private const string Text = "#1C2A25";
    private const string Muted = "#5B6B64";
    private const string Font = "'Segoe UI', Helvetica, Arial, sans-serif";

    /// <summary>Wraps <paramref name="bodyHtml"/> in the layout. <paramref name="logo"/> is attached inline when given.</summary>
    public static EmailContent Build(SettingsValues s, string subject, string bodyHtml, EmailImage? logo)
    {
        var enc = HtmlEncoder.Default;
        var html = new StringBuilder();
        html.Append($"""
            <!DOCTYPE html>
            <html lang="sv"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="light only"><title>{enc.Encode(subject)}</title></head>
            <body style="margin:0; padding:0; background:#EEF2F0;">
            <div style="display:none; max-height:0; overflow:hidden; mso-hide:all;">{enc.Encode(Preheader(bodyHtml))}</div>
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="background:#EEF2F0;">
            <tr><td align="center" style="padding:24px 12px;">
            <table role="presentation" width="600" cellpadding="0" cellspacing="0" border="0" style="width:100%; max-width:600px; background:#FFFFFF; border:1px solid #DCE3DF; border-radius:10px; border-collapse:separate; overflow:hidden;">
            <tr><td style="background:{Green}; padding:18px 28px; border-radius:10px 10px 0 0;">
            <table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr>
            """);
        if (logo is not null)
        {
            var (w, h) = LogoSize(logo.Data, 56);
            html.Append($"""<td style="padding-right:16px; vertical-align:middle;"><img src="cid:{logo.ContentId}" alt="{enc.Encode(s.ShortName)}" """
                        + $"""{(w > 0 ? $"width=\"{w}\" " : "")}height="{h}" style="display:block; height:{h}px; {(w > 0 ? $"width:{w}px; " : "")}border:0; background:#FFFFFF; border-radius:8px; padding:4px;"></td>""");
        }
        html.Append($"""
            <td style="vertical-align:middle; font-family:{Font}; color:#FFFFFF;">
            <div style="font-size:20px; font-weight:bold; line-height:1.3;">{enc.Encode(s.AssociationName)}</div>
            {(string.IsNullOrWhiteSpace(s.Place) ? "" : $"<div style=\"font-size:13px; color:#CFE1D8; line-height:1.4;\">{enc.Encode(s.Place)}</div>")}
            </td></tr></table>
            </td></tr>
            <tr><td style="padding:28px; font-family:{Font}; font-size:15px; line-height:1.55; color:{Text};">
            {bodyHtml}
            </td></tr>
            <tr><td style="padding:18px 28px 22px; background:#F6F8F7; border-top:1px solid #E2E8E4; border-radius:0 0 10px 10px; font-family:{Font}; font-size:12px; line-height:1.6; color:{Muted};">
            {FooterHtml(s)}
            </td></tr>
            </table>
            </td></tr></table>
            </body></html>
            """);

        var text = ToText(bodyHtml) + "\n\n-- \n" + FooterText(s);
        return new EmailContent(subject, html.ToString(), text, logo is null ? [] : [logo],
            string.IsNullOrWhiteSpace(s.ContactEmail) ? null : s.ContactEmail.Trim());
    }

    /// <summary>
    /// The subject with the association's name in front ("Brf Fjällsätern: …"), unless it already names it.
    /// </summary>
    public static string Subject(SettingsValues s, string subject)
    {
        var name = s.AssociationName?.Trim();
        if (string.IsNullOrEmpty(name) || subject.Contains(name, StringComparison.OrdinalIgnoreCase)) return subject;
        return $"{name}: {subject}";
    }

    /// <summary>A green button for the mail's main link. Also readable as a plain link in the text version.</summary>
    public static string Button(string url, string label)
    {
        var enc = HtmlEncoder.Default;
        return $"""
            <table role="presentation" cellpadding="0" cellspacing="0" border="0" style="margin:20px 0;"><tr>
            <td style="background:{Green}; border-radius:6px;"><a href="{enc.Encode(url)}" style="display:inline-block; padding:11px 22px; font-family:{Font}; font-size:15px; font-weight:600; color:#FFFFFF; text-decoration:none; border-radius:6px;">{enc.Encode(label)}</a></td>
            </tr></table>
            """;
    }

    /// <summary>The closing greeting, from the association.</summary>
    public static string Signature(SettingsValues s) =>
        $"<p style=\"margin-top:24px;\">Vänliga hälsningar<br>{HtmlEncoder.Default.Encode(s.AssociationName)}</p>";

    private static string FooterHtml(SettingsValues s)
    {
        var enc = HtmlEncoder.Default;
        var link = $"color:{Green}; text-decoration:underline;";
        var lines = new List<string> { $"<b style=\"color:{Text};\">{enc.Encode(s.AssociationName)}</b>" };
        var address = Join(", ", s.StreetAddress, s.PostalAddress);
        if (address.Length > 0) lines.Add(enc.Encode(address));
        var contact = new List<string>();
        if (!string.IsNullOrWhiteSpace(s.Phone)) contact.Add("Tel " + enc.Encode(s.Phone.Trim()));
        if (!string.IsNullOrWhiteSpace(s.ContactEmail))
            contact.Add($"<a href=\"mailto:{enc.Encode(s.ContactEmail.Trim())}\" style=\"{link}\">{enc.Encode(s.ContactEmail.Trim())}</a>");
        if (!string.IsNullOrWhiteSpace(s.Website))
            contact.Add($"<a href=\"{enc.Encode(s.Website.Trim())}\" style=\"{link}\">{enc.Encode(WebsiteLabel(s.Website))}</a>");
        if (contact.Count > 0) lines.Add(string.Join(" &nbsp;·&nbsp; ", contact));
        if (!string.IsNullOrWhiteSpace(s.OrganisationNumber)) lines.Add("Org.nr " + enc.Encode(s.OrganisationNumber.Trim()));
        return string.Join("<br>", lines)
               + $"<p style=\"margin:12px 0 0; color:{Muted};\">{enc.Encode(SafetyNote(s))}</p>";
    }

    private static string FooterText(SettingsValues s)
    {
        var lines = new List<string> { s.AssociationName };
        var address = Join(", ", s.StreetAddress, s.PostalAddress);
        if (address.Length > 0) lines.Add(address);
        var contact = Join(" · ", string.IsNullOrWhiteSpace(s.Phone) ? null : "Tel " + s.Phone.Trim(), s.ContactEmail, s.Website);
        if (contact.Length > 0) lines.Add(contact);
        if (!string.IsNullOrWhiteSpace(s.OrganisationNumber)) lines.Add("Org.nr " + s.OrganisationNumber.Trim());
        lines.Add("");
        lines.Add(SafetyNote(s));
        return string.Join("\n", lines);
    }

    private static string SafetyNote(SettingsValues s) =>
        $"Det här mejlet kommer från {s.ShortName}s medlemssystem. Vi ber dig aldrig om lösenord, BankID-koder eller kortuppgifter via e-post. "
        + (string.IsNullOrWhiteSpace(s.ContactEmail) ? "" : $"Har du frågor, svara på mejlet eller skriv till {s.ContactEmail.Trim()}.");

    private static string WebsiteLabel(string url) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) ? u.Host + u.AbsolutePath.TrimEnd('/') : url.Trim();

    private static string Join(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

    /// <summary>The first words of the message, shown as preview text in the inbox.</summary>
    private static string Preheader(string bodyHtml)
    {
        var t = WhiteSpace().Replace(ToText(bodyHtml), " ").Trim();
        return t.Length > 140 ? t[..140].TrimEnd() + "…" : t;
    }

    /// <summary>The plain-text version of a message written in the simple HTML the app uses.</summary>
    public static string ToText(string html)
    {
        var t = html.Replace("\r", "");
        t = Anchor().Replace(t, m =>
        {
            var href = WebUtility.HtmlDecode(m.Groups["href"].Value);
            var label = WebUtility.HtmlDecode(Tag().Replace(m.Groups["text"].Value, "")).Trim();
            if (href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) href = href[7..];
            return label.Length == 0 || label == href ? href : $"{label}: {href}";
        });
        t = t.Replace("\n", " ");
        t = LineBreak().Replace(t, "\n");
        t = BlockEnd().Replace(t, "\n\n");
        t = ListItem().Replace(t, "\n• ");
        t = CellEnd().Replace(t, "  ");
        t = RowEnd().Replace(t, "\n");
        t = WebUtility.HtmlDecode(Tag().Replace(t, ""));
        var lines = t.Split('\n').Select(l => Spaces().Replace(l, " ").Trim());
        return ManyNewLines().Replace(string.Join("\n", lines), "\n\n").Trim();
    }

    /// <summary>Display size for the logo at the given height, from the PNG/GIF/JPEG header; width 0 if unknown.</summary>
    public static (int Width, int Height) LogoSize(byte[] data, int height)
    {
        var (w, h) = ImageSize(data);
        if (w <= 0 || h <= 0) return (0, height);
        // Very wide logos are limited in width instead, so the name still fits beside them.
        var width = (int)Math.Round(w * (double)height / h);
        if (width > 200) return (200, Math.Max(1, (int)Math.Round(h * 200.0 / w)));
        return (width, height);
    }

    private static (int W, int H) ImageSize(byte[] d)
    {
        if (d.Length >= 24 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47)
            return (BigEndian(d, 16), BigEndian(d, 20));
        if (d.Length >= 10 && d[0] == 'G' && d[1] == 'I' && d[2] == 'F')
            return (d[6] | d[7] << 8, d[8] | d[9] << 8);
        if (d.Length >= 4 && d[0] == 0xFF && d[1] == 0xD8)
        {
            var i = 2;
            while (i + 9 < d.Length)
            {
                if (d[i] != 0xFF) { i++; continue; }
                var marker = d[i + 1];
                if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; }
                var len = d[i + 2] << 8 | d[i + 3];
                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                    return (d[i + 7] << 8 | d[i + 8], d[i + 5] << 8 | d[i + 6]);
                i += 2 + len;
            }
        }
        return (0, 0);
    }

    private static int BigEndian(byte[] d, int i) => d[i] << 24 | d[i + 1] << 16 | d[i + 2] << 8 | d[i + 3];

    [GeneratedRegex("""<a\s[^>]*href\s*=\s*"(?<href>[^"]*)"[^>]*>(?<text>.*?)</a>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Anchor();
    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex LineBreak();
    [GeneratedRegex(@"</(p|ul|ol|table|h[1-6]|div)>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();
    [GeneratedRegex(@"<li[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItem();
    [GeneratedRegex(@"</t[dh]>", RegexOptions.IgnoreCase)]
    private static partial Regex CellEnd();
    [GeneratedRegex(@"</tr>", RegexOptions.IgnoreCase)]
    private static partial Regex RowEnd();
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tag();
    [GeneratedRegex(@"[ \t ]+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();
    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyNewLines();
}

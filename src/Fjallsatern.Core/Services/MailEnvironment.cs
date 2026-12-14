using System.Net;
using System.Text.RegularExpressions;

namespace Fjallsatern.Core.Services;

/// <summary>
/// Keeps e-mail tied to the environment that sends it. Links are written with the address the user happened
/// to use, so with several host names (hcs.wijosolutions.se, app.fjallsatern.se …) this rewrites every link to
/// one of the site's own names into the configured public address (App:PublicHost). Mail from any environment
/// other than Production is marked as a test, in the subject and with a banner at the top.
/// </summary>
public static partial class MailEnvironment
{
    public const string TestSubjectPrefix = "[TEST] ";

    /// <summary>
    /// Rewrites http(s)://&lt;host&gt; for each of <paramref name="siteHosts"/> (other than the public one) to
    /// https://&lt;publicHost&gt;. Hosts match whole names only, case-insensitively. Other links are left alone.
    /// </summary>
    public static string RewriteLinks(string html, string? publicHost, IEnumerable<string> siteHosts)
    {
        if (string.IsNullOrWhiteSpace(publicHost) || string.IsNullOrEmpty(html)) return html;
        var target = publicHost.Trim().TrimEnd('/');
        var hosts = siteHosts
            .Select(h => h.Trim())
            .Where(h => h.Length > 0 && h != "*" && !h.StartsWith("*.") && !h.Equals(target, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (hosts.Count == 0) return html;
        var pattern = @"https?://(?:" + string.Join("|", hosts.Select(Regex.Escape)) + @")(?=[/:?#""'\s<]|$)";
        return Regex.Replace(html, pattern, "https://" + target, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>AllowedHosts is a semicolon-separated list.</summary>
    public static IEnumerable<string> SplitHosts(string? allowedHosts) =>
        (allowedHosts ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static string TestSubject(string subject) =>
        subject.StartsWith(TestSubjectPrefix, StringComparison.Ordinal) ? subject : TestSubjectPrefix + subject;

    /// <summary>Red banner put above the message in mail from a test environment.</summary>
    public static string TestBanner(string environmentName) =>
        "<div style=\"background:#b3261e;color:#ffffff;padding:10px 14px;border-radius:6px;margin:0 0 16px 0;font-weight:600\">"
        + $"TESTMILJÖ ({WebUtility.HtmlEncode(environmentName)}) – det här mejlet kommer från testsystemet. "
        + "Länkarna går till testmiljön, inte till det riktiga systemet.</div>";
}

using Fjallsatern.Core.Services;

namespace Fjallsatern.Web.Services;

/// <summary>
/// The address used in links in e-mail. Mikael 2026-12-17: links must say e.g. app.fjallsatern.se (prod) or
/// app.staging.fjallsatern.se (staging) even when the site is hosted somewhere else. Order: "Adress i länkar"
/// in Systeminställningar, then App:PublicHost in the configuration, then the first fixed name in AllowedHosts.
/// </summary>
public static class PublicLinks
{
    /// <summary>The host name for links, or null if none is configured (links are left as written).</summary>
    public static string? Host(SettingsValues s, IConfiguration config) =>
        SystemSettings.NormalizeHost(s.LinkHost) ?? SystemSettings.NormalizeHost(config["App:PublicHost"]);

    /// <summary>"https://app.fjallsatern.se/", for mail sent without a request (background jobs).</summary>
    public static string BaseUrl(SettingsValues s, IConfiguration config)
    {
        var host = Host(s, config)
                   ?? MailEnvironment.SplitHosts(config["AllowedHosts"]).Select(SystemSettings.NormalizeHost).FirstOrDefault(h => h is not null)
                   ?? "localhost";
        return $"https://{host}/";
    }
}

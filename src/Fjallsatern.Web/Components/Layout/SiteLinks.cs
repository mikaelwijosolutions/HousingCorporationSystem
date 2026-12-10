using MudBlazor;

namespace Fjallsatern.Web.Components.Layout;

/// <summary>
/// Links to the association's public website fjallsatern.se, shown on the start page and in the footer.
/// Things members do (ankomstanmälan, utcheckning) are pages in this app, not links.
/// </summary>
public static class SiteLinks
{
    public const string Website = "https://fjallsatern.se/";
    public const string Email = "info@fjallsatern.se";

    public sealed record Link(string Title, string Url, string Icon, string? Description = null);

    /// <summary>About the village and the area.</summary>
    public static readonly Link[] Area =
    [
        new("Stugbyn", "https://fjallsatern.se/fjallsatern/stugby", Icons.Material.Outlined.Cabin),
        new("Närområdet", "https://fjallsatern.se/fjallsatern/omradet", Icons.Material.Outlined.Terrain),
        new("Webbkamera", "https://fjallsatern.se/fjallsatern/webbkamera", Icons.Material.Outlined.Videocam),
        new("Sopor och återvinning", "https://fjallsatern.se/fjallsatern/sophantering", Icons.Material.Outlined.Recycling),
    ];

    /// <summary>Association news and contact.</summary>
    public static readonly Link[] Association =
    [
        new("Nyheter", "https://fjallsatern.se/mitt-boende/las-alla-nyheter", Icons.Material.Outlined.Newspaper),
        new("Kontaktuppgifter", "https://fjallsatern.se/kontakt/kontaktuppgifter", Icons.Material.Outlined.ContactPhone),
        new("Receptionen", "https://fjallsatern.se/kontakt/receptionen", Icons.Material.Outlined.SupportAgent),
    ];
}

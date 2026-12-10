using MudBlazor;

namespace Fjallsatern.Web.Components.Layout;

/// <summary>Links to the association's public website fjallsatern.se, shown in the menu, on the start page and in the footer.</summary>
public static class SiteLinks
{
    public const string Website = "https://fjallsatern.se/";
    public const string Email = "info@fjallsatern.se";

    public sealed record Link(string Title, string Url, string Icon, string? Description = null);

    /// <summary>Practical pages before and during a stay.</summary>
    public static readonly Link[] Stay =
    [
        new("Ankomstanmälan", "https://fjallsatern.se/ankomst/ankomstanmalan", Icons.Material.Outlined.HowToReg, "Anmäl din ankomst till receptionen"),
        new("Vid ankomst", "https://fjallsatern.se/ankomst/vid-ankomst", Icons.Material.Outlined.VpnKey, "Nycklar, parkering och incheckning"),
        new("Utcheckning", "https://fjallsatern.se/ankomst/check-out", Icons.Material.Outlined.CleaningServices, "Så lämnar du stugan när veckan är slut"),
        new("Bastu", "https://fjallsatern.se/ankomst/bastu", Icons.Material.Outlined.HotTub, "Bokning och tider för bastun"),
    ];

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

    /// <summary>The short list shown in the side menu.</summary>
    public static readonly Link[] Menu =
    [
        Stay[0], Stay[1], Area[2], Association[0], Association[1],
    ];
}

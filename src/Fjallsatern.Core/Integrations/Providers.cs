using Fjallsatern.Core.Domain;

namespace Fjallsatern.Core.Integrations;

/// <summary>The external systems the app knows about, with their default OAuth2 settings.</summary>
public static class Providers
{
    public const string Spiris = "spiris";

    public static readonly IReadOnlyList<ProviderInfo> All =
    [
        new(Spiris, "Spiris", "Ekonomisystemet Spiris (tidigare Visma eEkonomi). Används för att exportera kunder och fakturor.",
            AuthorizeUrl: "https://identity.vismaonline.com/connect/authorize",
            TokenUrl: "https://identity.vismaonline.com/connect/token",
            RevocationUrl: "https://identity.vismaonline.com/connect/revocation",
            Scopes: "ea:api offline_access ea:sales",
            // Service id Visma recommends for eAccounting/Spiris logins; select_account lets the user pick company.
            AuthorizeExtraParameters: "acr_values=service:44643EB1-3F76-4C1C-A672-402AE8085934&prompt=select_account",
            ApiBaseUrl: "https://eaccountingapi.vismaonline.com/v2/",
            DeveloperUrl: "https://developer.vismaonline.com/docs/authentication"),
    ];

    public static ProviderInfo? Find(string provider) =>
        All.FirstOrDefault(p => string.Equals(p.Key, provider, StringComparison.OrdinalIgnoreCase));

    /// <summary>A new, unconnected row with the provider's defaults.</summary>
    public static IntegrationConnection NewConnection(ProviderInfo p) => new()
    {
        Provider = p.Key,
        AuthorizeUrl = p.AuthorizeUrl,
        TokenUrl = p.TokenUrl,
        RevocationUrl = p.RevocationUrl,
        Scopes = p.Scopes,
        AuthorizeExtraParameters = p.AuthorizeExtraParameters,
        ApiBaseUrl = p.ApiBaseUrl,
    };
}

public sealed record ProviderInfo(
    string Key, string Name, string Description,
    string AuthorizeUrl, string TokenUrl, string? RevocationUrl, string Scopes,
    string? AuthorizeExtraParameters, string ApiBaseUrl, string DeveloperUrl);

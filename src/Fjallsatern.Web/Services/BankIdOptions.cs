namespace Fjallsatern.Web.Services;

/// <summary>Idura (formerly Criipto) Verify settings for Swedish BankID. Section "BankId" in configuration.</summary>
public class BankIdOptions
{
    public const string Scheme = "BankID";

    /// <summary>For example https://fjallsatern.idura.broker</summary>
    public string Authority { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";

    /// <summary>urn:grn:authn:se:bankid lets the user choose; :same-device or :qr force one.</summary>
    public string AcrValues { get; set; } = "urn:grn:authn:se:bankid";

    /// <summary>Claim that holds the 12-digit personnummer.</summary>
    public string PersonalNumberClaim { get; set; } = "ssn";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Authority) && !string.IsNullOrWhiteSpace(ClientId);
}

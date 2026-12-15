namespace Fjallsatern.Core.Domain;

/// <summary>
/// Settings and OAuth2 tokens for one external system, e.g. Spiris. Secrets and tokens are stored
/// encrypted with the app's encryption key (Security:EncryptionKey), never in plain text.
/// </summary>
public class IntegrationConnection
{
    public int Id { get; set; }
    /// <summary>Short key, e.g. "spiris". Unique.</summary>
    public string Provider { get; set; } = "";
    public bool Enabled { get; set; }

    // ---- OAuth2 client registration ----
    public string? ClientId { get; set; }
    public string? ClientSecretEncrypted { get; set; }
    public string? AuthorizeUrl { get; set; }
    public string? TokenUrl { get; set; }
    public string? RevocationUrl { get; set; }
    /// <summary>Space-separated scopes.</summary>
    public string? Scopes { get; set; }
    /// <summary>Extra query string for the authorize request, e.g. "acr_values=...&amp;prompt=select_account".</summary>
    public string? AuthorizeExtraParameters { get; set; }
    public string? ApiBaseUrl { get; set; }

    // ---- What is sent automatically (Spiris), all off by default ----
    /// <summary>Update the linked customer when Systemadmin/Administratör saves changes to a member.</summary>
    public bool PushMemberEdits { get; set; }
    /// <summary>Update the linked customer when an administrator approves a member's change request.</summary>
    public bool PushApprovedChangeRequests { get; set; }

    // ---- Tokens from the connect flow ----
    public string? AccessTokenEncrypted { get; set; }
    public string? RefreshTokenEncrypted { get; set; }
    /// <summary>UTC.</summary>
    public DateTime? AccessTokenExpiresAt { get; set; }
    /// <summary>UTC.</summary>
    public DateTime? ConnectedAt { get; set; }
    public string? ConnectedBy { get; set; }
    /// <summary>Name of the connected company, when the provider tells us.</summary>
    public string? AccountName { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
    public string? LastError { get; set; }

    public bool HasClientSecret => !string.IsNullOrEmpty(ClientSecretEncrypted);
    public bool IsConnected => !string.IsNullOrEmpty(RefreshTokenEncrypted) || !string.IsNullOrEmpty(AccessTokenEncrypted);
}

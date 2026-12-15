using Fjallsatern.Core.Data;
using Fjallsatern.Core.Integrations;
using Fjallsatern.Core.Security;
using Microsoft.AspNetCore.Components.Authorization;

namespace Fjallsatern.Web.Services;

/// <summary>
/// Links members to customers in Spiris (the customer's unique id is stored on the member). Integrations
/// belong to Systemadmin, so every call checks that the caller is Systemadmin.
/// </summary>
public class SpirisMembers(SpirisClient spiris, MemberData data, IFieldProtector protector,
                           AuthenticationStateProvider auth, ILogger<SpirisMembers> logger)
{
    /// <summary>Proposes links for every active member without one (customer number, personnummer, e-mail, name). Saves nothing.</summary>
    public async Task<SpirisLinkPreview> PreviewLinksAsync(CancellationToken ct = default)
    {
        await RequireSystemAdminAsync();
        var customers = await spiris.GetCustomersAsync(ct);
        await using var db = await data.OpenAsync(ct);
        return await SpirisCustomers.PreviewAsync(db, customers, protector, ct);
    }

    /// <summary>Saves the links the administrator ticked, after checking them again against Spiris and the register.</summary>
    public async Task<SpirisLinkResult> ApplyLinksAsync(IReadOnlyCollection<SpirisLinkProposal> chosen, CancellationToken ct = default)
    {
        var me = await RequireSystemAdminAsync();
        var customers = await spiris.GetCustomersAsync(ct);
        await using var db = await data.OpenAsync(ct);
        var result = await SpirisCustomers.ApplyAsync(db, customers, chosen.Select(p => (p.MemberId, p.CustomerId)).ToList(), ct);
        logger.LogInformation("Audit: {User} linked {Linked} members to Spiris customers ({Sure} by customer number/personnummer, {Suggested} by e-mail/name), {Skipped} skipped",
                              me, result.Linked, chosen.Count(p => p.IsSure), chosen.Count(p => !p.IsSure), result.Skipped.Count);
        return result;
    }

    /// <summary>Links one member by hand to the customer with this customer number (or id). Returns an error, or null.</summary>
    public async Task<string?> LinkAsync(int memberId, string numberOrId, CancellationToken ct = default)
    {
        var me = await RequireSystemAdminAsync();
        if (string.IsNullOrWhiteSpace(numberOrId)) return "Ange kundnumret i Spiris.";
        var customers = await spiris.GetCustomersAsync(ct);
        await using var db = await data.OpenAsync(ct);
        var error = await SpirisCustomers.LinkOneAsync(db, memberId, numberOrId, customers, ct);
        if (error is null) logger.LogInformation("Audit: {User} linked member {MemberId} to Spiris customer {Customer}", me, memberId, numberOrId.Trim());
        return error;
    }

    public async Task UnlinkAsync(int memberId, CancellationToken ct = default)
    {
        var me = await RequireSystemAdminAsync();
        await using var db = await data.OpenAsync(ct);
        var member = await db.Members.FindAsync([memberId], ct);
        if (member is null) return;
        member.SpirisCustomerId = null;
        member.SpirisCustomerNumber = null;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Audit: {User} removed the Spiris link of member {MemberId}", me, memberId);
    }

    private async Task<string> RequireSystemAdminAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!user.IsInRole(Roles.SystemAdmin)) throw new UnauthorizedAccessException("Kräver Systemadmin.");
        return user.Identity?.Name ?? "?";
    }
}

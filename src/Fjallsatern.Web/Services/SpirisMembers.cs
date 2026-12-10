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
    /// <summary>Matches every active member without a link (customer number = Ägar-id, then personnummer).</summary>
    public async Task<SpirisLinkResult> LinkAllAsync(CancellationToken ct = default)
    {
        var me = await RequireSystemAdminAsync();
        var customers = await spiris.GetCustomersAsync(ct);
        await using var db = await data.OpenAsync(ct);
        var result = await SpirisCustomers.LinkAllAsync(db, customers, protector, ct);
        logger.LogInformation("Audit: {User} linked members to Spiris customers: {ByNumber} by customer number, {ByPnr} by personnummer, {Unmatched} unmatched, {Ambiguous} ambiguous",
                              me, result.ByCustomerNumber, result.ByPersonalNumber, result.Unmatched.Count, result.Ambiguous.Count);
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

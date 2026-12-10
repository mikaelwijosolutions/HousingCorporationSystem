using System.Security.Claims;
using Fjallsatern.Core.Data;
using Microsoft.AspNetCore.Components.Authorization;

namespace Fjallsatern.Web.Services;

/// <summary>
/// Turns the signed-in user into a <see cref="DataScope"/> and hands out database contexts bound to it.
/// Pages use this instead of injecting AppDbContext, so they can't forget to apply the scope.
/// </summary>
public class MemberData(AuthenticationStateProvider auth, ScopedDbContextFactory factory)
{
    public static DataScope ScopeFor(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true) return DataScope.None;
        int? memberId = int.TryParse(user.FindFirstValue(AppClaimTypes.MemberId), out var id) ? id : null;
        return Roles.ScopeFor(user.IsInRole, memberId);
    }

    public async Task<DataScope> GetScopeAsync()
    {
        var state = await auth.GetAuthenticationStateAsync();
        return ScopeFor(state.User);
    }

    public async Task<AppDbContext> OpenAsync(CancellationToken ct = default)
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        var db = await factory.CreateAsync(ScopeFor(user), ct);
        db.Actor = user.Identity?.Name;
        return db;
    }

    /// <summary>
    /// A context that only sees the signed-in user's own member data, even for staff who also own a share.
    /// Mina sidor uses this.
    /// </summary>
    public async Task<AppDbContext> OpenOwnAsync(CancellationToken ct = default)
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        var scope = user.Identity?.IsAuthenticated == true && int.TryParse(user.FindFirstValue(AppClaimTypes.MemberId), out var id)
            ? DataScope.ForMember(id) : DataScope.None;
        var db = await factory.CreateAsync(scope, ct);
        db.Actor = user.Identity?.Name;
        return db;
    }
}

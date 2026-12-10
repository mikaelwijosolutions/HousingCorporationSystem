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
        if (user.IsInRole(Roles.Admin) || user.IsInRole(Roles.Board)) return DataScope.Staff;
        return int.TryParse(user.FindFirstValue(AppClaimTypes.MemberId), out var id) ? DataScope.ForMember(id) : DataScope.None;
    }

    public async Task<DataScope> GetScopeAsync()
    {
        var state = await auth.GetAuthenticationStateAsync();
        return ScopeFor(state.User);
    }

    public async Task<AppDbContext> OpenAsync(CancellationToken ct = default) =>
        await factory.CreateAsync(await GetScopeAsync(), ct);
}

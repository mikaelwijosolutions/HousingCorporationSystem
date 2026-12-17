using System.Security.Claims;
using Fjallsatern.Core.Data;
using Fjallsatern.Core.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Web.Services;

/// <summary>
/// The board's pages (Styrelsen): open to a login linked to an active member marked "Sitter i styrelsen", and to
/// Systemadmin/Administratör, who can act for the board. The flag is read from the database on every check, so
/// adding or removing someone from the board takes effect without signing in again.
/// </summary>
public sealed class BoardRequirement : IAuthorizationRequirement;

public sealed class BoardAuthorizationHandler(ScopedDbContextFactory factory) : AuthorizationHandler<BoardRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, BoardRequirement requirement)
    {
        if (await BoardAccess.IsBoardOrAdminAsync(context.User, factory)) context.Succeed(requirement);
    }
}

public static class BoardAccess
{
    /// <summary>Whether the signed-in member sits on the board (not counting administrator roles).</summary>
    public static async Task<bool> IsBoardMemberAsync(ClaimsPrincipal user, ScopedDbContextFactory factory)
    {
        if (user.Identity?.IsAuthenticated != true) return false;
        if (!int.TryParse(user.FindFirstValue(AppClaimTypes.MemberId), out var memberId)) return false;
        try
        {
            await using var db = await factory.CreateAsync(DataScope.ForMember(memberId));
            return await db.Members.AnyAsync(m => m.Id == memberId && m.IsBoardMember && m.Status == MemberStatus.Active && !m.IsTemporary);
        }
        catch (Exception) { return false; } // no database, no board pages
    }

    public static async Task<bool> IsBoardOrAdminAsync(ClaimsPrincipal user, ScopedDbContextFactory factory) =>
        Roles.IsAdministrator(user.IsInRole) || await IsBoardMemberAsync(user, factory);
}

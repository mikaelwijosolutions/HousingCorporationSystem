using System.Security.Claims;
using Fjallsatern.Core.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Fjallsatern.Web.Services;

/// <summary>Adds the member id claim, which <see cref="MemberData"/> reads to scope queries.</summary>
public class AppClaimsPrincipalFactory(
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole> roleManager,
    IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>(userManager, roleManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        if (user.MemberId is int id) identity.AddClaim(new Claim(AppClaimTypes.MemberId, id.ToString()));
        return identity;
    }
}

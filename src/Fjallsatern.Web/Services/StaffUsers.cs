using System.Security.Claims;
using Fjallsatern.Core.Data;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Web.Services;

/// <summary>
/// User and permission management for Systemadmin. Each call uses its own DI scope, so a long-lived
/// Blazor circuit never works on a stale UserManager/DbContext. Every call checks that the caller is
/// Systemadmin, and refuses changes that would leave nobody (or the caller) without Systemadmin.
/// </summary>
public class StaffUsers(IServiceScopeFactory scopes, AuthenticationStateProvider auth, SmtpEmailSender mail, ILogger<StaffUsers> logger)
{
    public sealed record StaffUser(string Id, string Email, IReadOnlySet<string> Roles, bool Locked, bool TwoFactor,
                                   int? MemberId, string? MemberName, bool HasPassword);

    public sealed record MemberOption(int Id, string Code, string Name)
    {
        public override string ToString() => $"{Name} ({Code})";
    }

    /// <summary>Result of an invitation: whether the e-mail went out, and the link to pass on by hand if not.</summary>
    public sealed record InviteResult(IdentityResult Result, bool Sent, string? Link);

    /// <param name="includeAllMembers">Also list BankID-only member logins (there can be hundreds).</param>
    public async Task<List<StaffUser>> ListAsync(bool includeAllMembers = false)
    {
        await RequireSystemAdminAsync();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var staffRoles = Roles.Staff.Select(s => s.Role).ToList();
        var roleRows = await (from ur in db.UserRoles
                              join r in db.Roles on ur.RoleId equals r.Id
                              where staffRoles.Contains(r.Name!)
                              select new { ur.UserId, r.Name }).ToListAsync();
        var byUser = roleRows.GroupBy(x => x.UserId).ToDictionary(g => g.Key, g => (IReadOnlySet<string>)g.Select(x => x.Name!).ToHashSet());
        var ids = byUser.Keys.ToList();
        // Staff and e-mail accounts by default; member logins created by BankID have no e-mail.
        var users = await db.Users.AsNoTracking()
            .Where(u => includeAllMembers || ids.Contains(u.Id) || u.MemberId == null || u.Email != null)
            .ToListAsync();
        var memberIds = users.Where(u => u.MemberId != null).Select(u => u.MemberId!.Value).ToList();
        // Systemadmin only (checked above): names of the linked members, past the member filter.
        var names = await db.Members.IgnoreQueryFilters().AsNoTracking().Where(m => memberIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => $"{(m.LastName + " " + m.FirstName).Trim()} ({m.MemberCode})");
        var now = DateTimeOffset.UtcNow;
        return users
            .Select(u => new StaffUser(u.Id, u.Email ?? u.UserName ?? u.Id, byUser.GetValueOrDefault(u.Id) ?? new HashSet<string>(),
                                       u.LockoutEnd > now, u.TwoFactorEnabled, u.MemberId,
                                       u.MemberId is int m ? names.GetValueOrDefault(m) : null, u.PasswordHash != null))
            .OrderBy(u => u.Email, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Members whose name or Ägar-id matches, for linking a user to a share owner.</summary>
    public async Task<List<MemberOption>> SearchMembersAsync(string? text, CancellationToken ct = default)
    {
        await RequireSystemAdminAsync();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var q = db.Members.IgnoreQueryFilters().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(text))
        {
            var t = text.Trim();
            q = q.Where(m => m.MemberCode.Contains(t) || m.FirstName.Contains(t) || m.LastName.Contains(t));
        }
        return await q.OrderBy(m => m.LastName).ThenBy(m => m.FirstName).Take(20)
            .Select(m => new MemberOption(m.Id, m.MemberCode, (m.LastName + " " + m.FirstName).Trim()))
            .ToListAsync(ct);
    }

    /// <summary>
    /// Creates a user without a password and e-mails a link where they choose one. The user can be linked to
    /// a share owner straight away. If e-mail isn't set up, the link is returned so the admin can pass it on.
    /// </summary>
    public async Task<InviteResult> InviteAsync(string email, IEnumerable<string> roles, int? memberId, string baseUri)
    {
        var me = await RequireSystemAdminAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        email = email.Trim();
        if (!System.Net.Mail.MailAddress.TryCreate(email, out _))
            return new(Fail("Ange en giltig e-postadress."), false, null);
        if (await um.FindByEmailAsync(email) is not null)
            return new(Fail("Det finns redan en användare med den e-postadressen."), false, null);
        if (memberId is int mid && await db.Users.AnyAsync(u => u.MemberId == mid))
            return new(Fail("Andelsägaren är redan kopplad till en annan användare. Koppla loss den först."), false, null);

        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, MemberId = memberId };
        var result = await um.CreateAsync(user);
        if (!result.Succeeded) return new(result, false, null);
        var wanted = ValidRoles(roles);
        if (memberId is not null) wanted.Add(Roles.Member);
        if (wanted.Count > 0) result = await um.AddToRolesAsync(user, wanted);
        if (!result.Succeeded) return new(result, false, null);
        logger.LogInformation("Audit: {Admin} invited {User} with permissions {Roles}, member {MemberId}", me, email, string.Join(",", wanted), memberId);
        return await SendInviteAsync(um, db, user, baseUri);
    }

    /// <summary>Sends a new invitation / password link to an existing user.</summary>
    public async Task<InviteResult> ResendInviteAsync(string userId, string baseUri)
    {
        var me = await RequireSystemAdminAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await um.FindByIdAsync(userId) ?? throw new InvalidOperationException("Användaren finns inte.");
        if (string.IsNullOrEmpty(user.Email)) return new(Fail("Användaren har ingen e-postadress."), false, null);
        logger.LogInformation("Audit: {Admin} sent a new password link to {User}", me, user.Email);
        return await SendInviteAsync(um, db, user, baseUri);
    }

    /// <summary>Links a user to a share owner (or unlinks with null). The user then sees that owner's data under Mina sidor.</summary>
    public async Task<IdentityResult> LinkMemberAsync(string userId, int? memberId)
    {
        var me = await RequireSystemAdminAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await um.FindByIdAsync(userId) ?? throw new InvalidOperationException("Användaren finns inte.");
        if (user.MemberId == memberId) return IdentityResult.Success;
        if (memberId is int mid && await db.Users.AnyAsync(u => u.MemberId == mid && u.Id != user.Id))
            return Fail("Andelsägaren är redan kopplad till en annan användare. Koppla loss den först.");
        if (memberId is null && user.Email is null)
            return Fail("Kontot skapades med BankID och har ingen e-post. Det kan inte kopplas loss, spärra det i stället.");

        user.MemberId = memberId;
        var result = await um.UpdateAsync(user);
        if (result.Succeeded)
        {
            var isMember = await um.IsInRoleAsync(user, Roles.Member);
            if (memberId is not null && !isMember) result = await um.AddToRoleAsync(user, Roles.Member);
            if (memberId is null && isMember) result = await um.RemoveFromRoleAsync(user, Roles.Member);
        }
        if (result.Succeeded) await um.UpdateSecurityStampAsync(user);
        logger.LogInformation("Audit: {Admin} linked user {User} to member {MemberId}", me, user.Email, memberId);
        return result;
    }

    private async Task<InviteResult> SendInviteAsync(UserManager<ApplicationUser> um, AppDbContext db, ApplicationUser user, string baseUri)
    {
        var token = await um.GeneratePasswordResetTokenAsync(user);
        var code = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes(token));
        var link = $"{baseUri.TrimEnd('/')}/Account/ResetPassword?code={code}";
        if (!mail.IsConfigured) return new(IdentityResult.Success, false, link);

        var perms = (await um.GetRolesAsync(user)).Where(r => r != Roles.Member).Select(Roles.Label);
        string? memberName = null;
        if (user.MemberId is int mid)
            memberName = await db.Members.IgnoreQueryFilters().Where(m => m.Id == mid)
                .Select(m => (m.FirstName + " " + m.LastName).Trim()).SingleOrDefaultAsync();
        try
        {
            await mail.SendInvitationAsync(user.Email!, link, perms, memberName);
            return new(IdentityResult.Success, true, null);
        }
        catch (Exception ex) when (ex is System.Net.Mail.SmtpException or InvalidOperationException or IOException or HttpRequestException or TaskCanceledException)
        {
            logger.LogError(ex, "Could not send invitation to {User}", user.Email);
            return new(Fail($"Kontot är skapat men e-posten kunde inte skickas ({ex.Message}). Skicka länken själv."), false, link);
        }
    }

    public async Task<IdentityResult> SetRolesAsync(string userId, IEnumerable<string> roles)
    {
        var me = await RequireSystemAdminAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await um.FindByIdAsync(userId) ?? throw new InvalidOperationException("Användaren finns inte.");
        var wanted = ValidRoles(roles);
        var current = (await um.GetRolesAsync(user)).Where(r => Roles.Staff.Any(s => s.Role == r)).ToList();

        if (current.Contains(Roles.SystemAdmin) && !wanted.Contains(Roles.SystemAdmin))
        {
            if (user.Id == await CurrentUserIdAsync())
                return Fail("Du kan inte ta bort Systemadmin från dig själv.");
            if ((await um.GetUsersInRoleAsync(Roles.SystemAdmin)).Count <= 1)
                return Fail("Det måste finnas minst en Systemadmin.");
        }

        var remove = current.Except(wanted).ToList();
        var add = wanted.Except(current).ToList();
        var result = IdentityResult.Success;
        if (remove.Count > 0) result = await um.RemoveFromRolesAsync(user, remove);
        if (result.Succeeded && add.Count > 0) result = await um.AddToRolesAsync(user, add);
        // Makes the user's open sessions pick up the change at the next revalidation (within 30 minutes).
        if (result.Succeeded) await um.UpdateSecurityStampAsync(user);
        logger.LogInformation("Audit: {Admin} set permissions of {User} to {Roles}", me, user.Email, string.Join(",", wanted));
        return result;
    }

    public async Task<IdentityResult> SetLockedAsync(string userId, bool locked)
    {
        var me = await RequireSystemAdminAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await um.FindByIdAsync(userId) ?? throw new InvalidOperationException("Användaren finns inte.");
        if (locked && user.Id == await CurrentUserIdAsync()) return Fail("Du kan inte spärra dig själv.");
        await um.SetLockoutEnabledAsync(user, true);
        var result = await um.SetLockoutEndDateAsync(user, locked ? DateTimeOffset.MaxValue : null);
        if (result.Succeeded) await um.UpdateSecurityStampAsync(user);
        logger.LogInformation("Audit: {Admin} {Action} user {User}", me, locked ? "locked" : "unlocked", user.Email);
        return result;
    }

    private static List<string> ValidRoles(IEnumerable<string> roles) =>
        roles.Where(r => Roles.Staff.Any(s => s.Role == r)).Distinct().ToList();

    private static IdentityResult Fail(string message) => IdentityResult.Failed(new IdentityError { Description = message });

    private async Task<string?> CurrentUserIdAsync() =>
        (await auth.GetAuthenticationStateAsync()).User.FindFirstValue(ClaimTypes.NameIdentifier);

    private async Task<string> RequireSystemAdminAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!user.IsInRole(Roles.SystemAdmin)) throw new UnauthorizedAccessException("Kräver Systemadmin.");
        return user.Identity?.Name ?? "?";
    }
}

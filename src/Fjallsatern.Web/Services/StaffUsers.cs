using System.Security.Claims;
using Fjallsatern.Core.Data;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Fjallsatern.Web.Services;

/// <summary>
/// User and permission management for Systemadmin and Administratör. Each call uses its own DI scope, so a
/// long-lived Blazor circuit never works on a stale UserManager/DbContext. Every call checks the caller:
/// an Administratör may only grant permissions up to their own level (<see cref="Roles.Grantable"/>) and may
/// not change a Systemadmin. Nobody can delete, lock or demote themselves, and there is always a Systemadmin.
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
        await RequireCallerAsync();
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
        // Systemadmin/Administratör only (checked above): names of the linked members, past the member filter.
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

    /// <summary>The user linked to the member, if any (a BankID login or an invited user).</summary>
    public async Task<StaffUser?> ForMemberAsync(int memberId)
    {
        await RequireCallerAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var u = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.MemberId == memberId);
        if (u is null) return null;
        var roles = (await um.GetRolesAsync(u)).Where(r => Roles.Staff.Any(s => s.Role == r)).ToHashSet();
        return new StaffUser(u.Id, u.Email ?? u.UserName ?? u.Id, roles, u.LockoutEnd > DateTimeOffset.UtcNow, u.TwoFactorEnabled,
                             u.MemberId, null, u.PasswordHash != null);
    }

    /// <summary>Members whose name or Ägar-id matches, for linking a user to a share owner.</summary>
    public async Task<List<MemberOption>> SearchMembersAsync(string? text, CancellationToken ct = default)
    {
        await RequireCallerAsync();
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
        var me = await RequireCallerAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        email = email.Trim();
        var wanted = ValidRoles(roles);
        if (wanted.FirstOrDefault(r => !me.Grantable.Contains(r)) is { } notAllowed)
            return new(Fail($"Du får inte ge behörigheten {Roles.Label(notAllowed)}."), false, null);
        if (!System.Net.Mail.MailAddress.TryCreate(email, out _))
            return new(Fail("Ange en giltig e-postadress."), false, null);
        if (await um.FindByEmailAsync(email) is not null)
            return new(Fail("Det finns redan en användare med den e-postadressen."), false, null);
        if (memberId is int mid && await LinkBlockerAsync(um, db, mid, null) is { } blocker)
            return new(Fail(blocker), false, null);

        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        var result = await um.CreateAsync(user);
        if (!result.Succeeded) return new(result, false, null);
        if (wanted.Count > 0) result = await um.AddToRolesAsync(user, wanted);
        if (result.Succeeded && memberId is not null) result = await LinkCoreAsync(um, db, user, memberId, me.Name);
        if (!result.Succeeded) return new(result, false, null);
        logger.LogInformation("Audit: {Admin} invited {User} with permissions {Roles}, member {MemberId}", me.Name, email, string.Join(",", wanted), memberId);
        return await SendInviteAsync(um, db, user, baseUri);
    }

    /// <summary>
    /// A huvudägare on Mina sidor invites a delägare on their share to log in (Mikael, 2026-12-14). The login gets
    /// no staff permissions, only Mina sidor for the delägare's own member. If the delägare already has an invited
    /// login that has no password yet, the invitation is sent again to its address.
    /// </summary>
    public async Task<InviteResult> InviteCoOwnerAsync(int coOwnerMemberId, string? email, string baseUri)
    {
        var caller = (await auth.GetAuthenticationStateAsync()).User;
        if (!int.TryParse(caller.FindFirstValue(AppClaimTypes.MemberId), out var me) || !Roles.CanEditOwn(caller.IsInRole))
            return new(Fail("Du kan inte bjuda in användare."), false, null);
        var actor = caller.Identity?.Name ?? "Huvudägare";
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Actor = actor;
        if (!await Fjallsatern.Core.Services.CoOwnerChangeRequests.IsMainOwnerOfAsync(db, me, coOwnerMemberId))
            return new(Fail("Du kan bara bjuda in delägare på andelar där du är huvudägare."), false, null);

        var linked = await um.Users.SingleOrDefaultAsync(u => u.MemberId == coOwnerMemberId);
        if (linked is { Email: not null })
        {
            if (linked.PasswordHash is not null)
                return new(Fail($"Delägaren har redan en inloggning ({linked.Email})."), false, null);
            if (await IsStaffAsync(um, linked)) return new(Fail("Delägarens konto hanteras av en administratör."), false, null);
            logger.LogInformation("Audit: {Owner} sent a new invitation to co-owner {User}", actor, linked.Email);
            return await SendInviteAsync(um, db, linked, baseUri);
        }

        email = email?.Trim() ?? "";
        if (!System.Net.Mail.MailAddress.TryCreate(email, out _))
            return new(Fail("Ange en giltig e-postadress."), false, null);
        if (await um.FindByEmailAsync(email) is not null)
            return new(Fail("Det finns redan en användare med den e-postadressen. Kontakta föreningen."), false, null);

        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        var result = await um.CreateAsync(user);
        if (result.Succeeded) result = await LinkCoreAsync(um, db, user, coOwnerMemberId, actor);
        if (!result.Succeeded)
        {
            if (user.MemberId is null) await um.DeleteAsync(user);
            return new(result, false, null);
        }
        var member = await db.Members.IgnoreQueryFilters().SingleAsync(m => m.Id == coOwnerMemberId);
        if (string.IsNullOrEmpty(member.Email))
        {
            member.Email = email;
            await db.SaveChangesAsync();
        }
        logger.LogInformation("Audit: {Owner} (member {MemberId}) invited co-owner {User}, member {CoOwnerId}", actor, me, email, coOwnerMemberId);
        return await SendInviteAsync(um, db, user, baseUri);
    }

    private static async Task<bool> IsStaffAsync(UserManager<ApplicationUser> um, ApplicationUser u) =>
        (await um.GetRolesAsync(u)).Any(r => Roles.Staff.Any(s => s.Role == r));

    /// <summary>Sends a new invitation / password link to an existing user.</summary>
    public async Task<InviteResult> ResendInviteAsync(string userId, string baseUri)
    {
        var me = await RequireCallerAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await um.FindByIdAsync(userId) ?? throw new InvalidOperationException("Användaren finns inte.");
        if (await OutOfReachAsync(um, me, user) is { } denied) return new(denied, false, null);
        if (string.IsNullOrEmpty(user.Email)) return new(Fail("Användaren har ingen e-postadress."), false, null);
        logger.LogInformation("Audit: {Admin} sent a new password link to {User}", me.Name, user.Email);
        return await SendInviteAsync(um, db, user, baseUri);
    }

    /// <summary>Links a user to a share owner (or unlinks with null). The user then sees that owner's data under Mina sidor.</summary>
    public async Task<IdentityResult> LinkMemberAsync(string userId, int? memberId)
    {
        var me = await RequireCallerAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await um.FindByIdAsync(userId) ?? throw new InvalidOperationException("Användaren finns inte.");
        if (await OutOfReachAsync(um, me, user) is { } denied) return denied;
        if (user.MemberId == memberId) return IdentityResult.Success;
        if (memberId is null && user.Email is null)
            return Fail("Kontot skapades med BankID och har ingen e-post. Det kan inte kopplas loss, spärra det i stället.");
        var previous = user.MemberId;
        var result = await LinkCoreAsync(um, db, user, memberId, me.Name);
        logger.LogInformation("Audit: {Admin} linked user {User} to member {MemberId}", me.Name, user.Email, memberId);
        // Mikael 2026-12-14: whoever is disconnected gets an e-mail about it.
        if (result.Succeeded && memberId is null && previous is int was && user.Email is { } email && mail.IsConfigured)
        {
            var name = await db.Members.IgnoreQueryFilters().Where(m => m.Id == was)
                .Select(m => (m.FirstName + " " + m.LastName).Trim()).SingleOrDefaultAsync();
            try { await mail.SendLoginUnlinkedAsync(email, name); }
            catch (Exception ex) { logger.LogError(ex, "Could not tell {User} that the login was disconnected", email); }
        }
        return result;
    }

    /// <summary>
    /// Why the member can't be linked to another user, or null if it can. A BankID-only login for the member
    /// (no e-mail, no staff permissions) is not a blocker: linking replaces it, see <see cref="LinkCoreAsync"/>.
    /// </summary>
    private static async Task<string?> LinkBlockerAsync(UserManager<ApplicationUser> um, AppDbContext db, int memberId, string? exceptUserId)
    {
        var other = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.MemberId == memberId && u.Id != exceptUserId);
        if (other is null || await IsBankIdOnlyAsync(um, other)) return null;
        return $"Andelsägaren är redan kopplad till {other.Email ?? other.UserName}. Koppla loss den först.";
    }

    private static async Task<bool> IsBankIdOnlyAsync(UserManager<ApplicationUser> um, ApplicationUser u) =>
        u.Email is null && u.PasswordHash is null
        && !(await um.GetRolesAsync(u)).Any(r => Roles.Staff.Any(s => s.Role == r));

    /// <summary>
    /// Links the user to the member (or unlinks with null). If the member already has a BankID-only login, that
    /// login account is removed, so the member's next BankID login signs in to this user instead.
    /// </summary>
    private async Task<IdentityResult> LinkCoreAsync(UserManager<ApplicationUser> um, AppDbContext db, ApplicationUser user, int? memberId,
                                                     string actor)
    {
        var previous = user.MemberId;
        if (memberId is int mid)
        {
            if (await LinkBlockerAsync(um, db, mid, user.Id) is { } blocker) return Fail(blocker);
            var old = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.MemberId == mid && u.Id != user.Id);
            if (old is not null)
            {
                var oldUser = await um.FindByIdAsync(old.Id);
                var deleted = await um.DeleteAsync(oldUser!);
                if (!deleted.Succeeded) return deleted;
                logger.LogInformation("Audit: removed BankID-only account {Account} of member {MemberId}, replaced by {User}", old.UserName, mid, user.Email);
            }
        }

        user.MemberId = memberId;
        var result = await um.UpdateAsync(user);
        if (result.Succeeded)
        {
            var isMember = await um.IsInRoleAsync(user, Roles.Member);
            if (memberId is not null && !isMember) result = await um.AddToRoleAsync(user, Roles.Member);
            if (memberId is null && isMember) result = await um.RemoveFromRoleAsync(user, Roles.Member);
        }
        if (result.Succeeded) await um.UpdateSecurityStampAsync(user);
        if (result.Succeeded) await LogLoginChangeAsync(db, user, previous, memberId, actor);
        return result;
    }

    /// <summary>Notes in the member change log that a login was linked to or unlinked from the member.</summary>
    private async Task LogLoginChangeAsync(AppDbContext db, ApplicationUser user, int? from, int? to, string actor)
    {
        if (from == to) return;
        var login = user.Email ?? user.UserName;
        var ids = new[] { from, to }.OfType<int>().ToList();
        var names = await db.Members.IgnoreQueryFilters().Where(m => ids.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => (m.FirstName + " " + m.LastName).Trim());
        var now = DateTime.UtcNow;
        if (from is int f)
            db.MemberChanges.Add(new Fjallsatern.Core.Domain.MemberChange
            {
                MemberId = f, MemberName = names.GetValueOrDefault(f), Field = "Inloggning",
                OldValue = login, NewValue = "Bortkopplad", Actor = actor, AtUtc = now,
            });
        if (to is int t)
            db.MemberChanges.Add(new Fjallsatern.Core.Domain.MemberChange
            {
                MemberId = t, MemberName = names.GetValueOrDefault(t), Field = "Inloggning",
                NewValue = $"Kopplad till {login}", Actor = actor, AtUtc = now,
            });
        try { await db.SaveChangesAsync(); }
        catch (Exception ex) { logger.LogWarning(ex, "Could not write the member change log for user {User}", login); }
    }

    private async Task<InviteResult> SendInviteAsync(UserManager<ApplicationUser> um, AppDbContext db, ApplicationUser user, string baseUri)
    {
        var token = await um.GeneratePasswordResetTokenAsync(user);
        var code = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(System.Text.Encoding.UTF8.GetBytes(token));
        var link = $"{baseUri.TrimEnd('/')}/Account/ResetPassword?code={code}&email={Uri.EscapeDataString(user.Email ?? "")}";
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
        var me = await RequireCallerAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await um.FindByIdAsync(userId) ?? throw new InvalidOperationException("Användaren finns inte.");
        if (await OutOfReachAsync(um, me, user) is { } denied) return denied;
        var requested = ValidRoles(roles);
        var current = (await um.GetRolesAsync(user)).Where(r => Roles.Staff.Any(s => s.Role == r)).ToList();
        if (requested.Concat(current).Distinct()
                .FirstOrDefault(r => requested.Contains(r) != current.Contains(r) && !me.Grantable.Contains(r)) is { } notAllowed)
            return Fail($"Du får inte ändra behörigheten {Roles.Label(notAllowed)}.");
        var wanted = Roles.MergeRoles(current, requested, me.Grantable);

        foreach (var own in new[] { Roles.SystemAdmin, Roles.Administrator })
            if (user.Id == me.Id && current.Contains(own) && !wanted.Contains(own))
                return Fail($"Du kan inte ta bort {Roles.Label(own)} från dig själv.");
        if (current.Contains(Roles.SystemAdmin) && !wanted.Contains(Roles.SystemAdmin)
            && (await um.GetUsersInRoleAsync(Roles.SystemAdmin)).Count <= 1)
            return Fail("Det måste finnas minst en Systemadmin.");

        var remove = current.Except(wanted).ToList();
        var add = wanted.Except(current).ToList();
        var result = IdentityResult.Success;
        if (remove.Count > 0) result = await um.RemoveFromRolesAsync(user, remove);
        if (result.Succeeded && add.Count > 0) result = await um.AddToRolesAsync(user, add);
        // Makes the user's open sessions pick up the change at the next revalidation (within 30 minutes).
        if (result.Succeeded) await um.UpdateSecurityStampAsync(user);
        logger.LogInformation("Audit: {Admin} set permissions of {User} to {Roles}", me.Name, user.Email, string.Join(",", wanted));
        return result;
    }

    /// <summary>Deletes a login. The member data it may be linked to is kept.</summary>
    public async Task<IdentityResult> DeleteAsync(string userId)
    {
        var me = await RequireCallerAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await um.FindByIdAsync(userId) ?? throw new InvalidOperationException("Användaren finns inte.");
        if (user.Id == me.Id) return Fail("Du kan inte ta bort dig själv.");
        if (await OutOfReachAsync(um, me, user) is { } denied) return denied;
        if (await um.IsInRoleAsync(user, Roles.SystemAdmin) && (await um.GetUsersInRoleAsync(Roles.SystemAdmin)).Count <= 1)
            return Fail("Det måste finnas minst en Systemadmin.");
        var result = await um.DeleteAsync(user);
        logger.LogInformation("Audit: {Admin} deleted user {User} (member {MemberId})", me.Name, user.Email ?? user.UserName, user.MemberId);
        return result;
    }

    public async Task<IdentityResult> SetLockedAsync(string userId, bool locked)
    {
        var me = await RequireCallerAsync();
        await using var scope = scopes.CreateAsyncScope();
        var um = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await um.FindByIdAsync(userId) ?? throw new InvalidOperationException("Användaren finns inte.");
        if (locked && user.Id == me.Id) return Fail("Du kan inte spärra dig själv.");
        if (await OutOfReachAsync(um, me, user) is { } denied) return denied;
        await um.SetLockoutEnabledAsync(user, true);
        var result = await um.SetLockoutEndDateAsync(user, locked ? DateTimeOffset.MaxValue : null);
        if (result.Succeeded) await um.UpdateSecurityStampAsync(user);
        logger.LogInformation("Audit: {Admin} {Action} user {User}", me.Name, locked ? "locked" : "unlocked", user.Email);
        return result;
    }

    private static List<string> ValidRoles(IEnumerable<string> roles) =>
        roles.Where(r => Roles.Staff.Any(s => s.Role == r)).Distinct().ToList();

    private static IdentityResult Fail(string message) => IdentityResult.Failed(new IdentityError { Description = message });

    /// <summary>The signed-in user managing users, and the permissions they may grant.</summary>
    public sealed record Caller(string Id, string Name, bool IsSystemAdmin, IReadOnlySet<string> Grantable);

    /// <summary>The current user's rights here, for the pages to show only what they may change.</summary>
    public Task<Caller> CurrentCallerAsync() => RequireCallerAsync();

    /// <summary>An Administratör may not change a Systemadmin's account.</summary>
    private static async Task<IdentityResult?> OutOfReachAsync(UserManager<ApplicationUser> um, Caller me, ApplicationUser user) =>
        !me.IsSystemAdmin && await um.IsInRoleAsync(user, Roles.SystemAdmin)
            ? Fail("Bara en Systemadmin kan ändra en Systemadmins konto.")
            : null;

    private async Task<Caller> RequireCallerAsync()
    {
        var user = (await auth.GetAuthenticationStateAsync()).User;
        if (!Roles.IsAdministrator(user.IsInRole)) throw new UnauthorizedAccessException("Kräver Systemadmin eller Administratör.");
        return new(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", user.Identity?.Name ?? "?",
                   user.IsInRole(Roles.SystemAdmin), Roles.Grantable(user.IsInRole));
    }
}

using Microsoft.AspNetCore.Identity;

namespace Fjallsatern.Core.Data;

public class ApplicationUser : IdentityUser
{
    /// <summary>The member this login belongs to. Null for staff-only accounts.</summary>
    public int? MemberId { get; set; }
}

/// <summary>
/// Identity roles. Staff permissions are separate roles that can be combined on one user,
/// e.g. Read + Reports. <see cref="SystemAdmin"/> can do everything, including managing users.
/// </summary>
public static class Roles
{
    /// <summary>Systemadmin: everything, including users, permissions and integrations.</summary>
    public const string SystemAdmin = "SystemAdmin";
    /// <summary>
    /// Administratör: the Administration pages (members, fees, cabins, arrivals) and users, but may only grant
    /// permissions up to their own level, never Systemadmin (Mikael, 2026-12-10).
    /// </summary>
    public const string Administrator = "Administrator";
    /// <summary>Skriva: may change their own data on Mina sidor.</summary>
    public const string Write = "Write";
    /// <summary>Läsa: may only read their own data on Mina sidor.</summary>
    public const string Read = "Read";
    /// <summary>Rapporter: run reports, including the member register export to Excel.</summary>
    public const string Reports = "Reports";
    /// <summary>Exportera: export data to the accounting system, e.g. customers to Spiris.</summary>
    public const string Export = "Export";
    /// <summary>
    /// Integrera: no longer assignable. Integrations belong to Systemadmin (Mikael, 2026-12-10); the role is kept
    /// only so existing role rows stay valid, and it grants nothing.
    /// </summary>
    public const string Integrate = "Integrate";
    /// <summary>A member who logs in with BankID and sees only their own data.</summary>
    public const string Member = "Member";

    /// <summary>The staff permissions in display order, with Swedish labels.</summary>
    public static readonly IReadOnlyList<(string Role, string Label, string Description)> Staff =
    [
        (SystemAdmin, "Systemadmin", "Allt, inklusive alla behörigheter och integrationer mot externa system"),
        (Administrator, "Administratör", "Administration: medlemmar, andelar, årsavgift, stugor och veckans gäster, samt användare (får bara ge behörigheter upp till sin egen nivå)"),
        (Write, "Skriva", "Egna uppgifter och stuga på Mina sidor: får ändra kontaktuppgifter och svara om ankomst"),
        (Read, "Läsa", "Egna uppgifter och stuga på Mina sidor: bara läsa"),
        (Reports, "Rapporter", "Ta fram rapporter och exportera medlemsregistret till Excel"),
        (Export, "Exportera", "Exportera data till ekonomisystemet, t.ex. kunder till Spiris"),
    ];

    /// <summary>Every role the app uses; created by the migrate command and at startup.</summary>
    public static readonly IReadOnlyList<string> All = [.. Staff.Select(s => s.Role), Integrate, Member];

    /// <summary>
    /// Roles that see the Administration menu. Läsa and Skriva are not among them: they only concern the
    /// user's own data and cabin on Mina sidor (Mikael, 2026-12-10).
    /// </summary>
    public static readonly IReadOnlyList<string> Administration = [SystemAdmin, Administrator, Reports, Export];

    /// <summary>Roles that may see every member's data (reports and exports need it too).</summary>
    public static readonly IReadOnlyList<string> SeeAllMembers = [SystemAdmin, Administrator, Reports, Export];

    /// <summary>
    /// Whether the user may change their own data on Mina sidor. Members without any permission can, as
    /// before; Läsa without Skriva makes it read-only.
    /// </summary>
    public static bool CanEditOwn(Func<string, bool> isInRole) =>
        !isInRole(Read) || isInRole(Write) || isInRole(SystemAdmin) || isInRole(Administrator);

    /// <summary>May use the Administration pages: Systemadmin or Administratör.</summary>
    public static bool IsAdministrator(Func<string, bool> isInRole) => isInRole(SystemAdmin) || isInRole(Administrator);

    /// <summary>
    /// The permissions this user may give or take away. Systemadmin: all. Administratör: up to their own level,
    /// i.e. Administratör, Skriva and Läsa, plus Rapporter/Exportera only if they have them themselves.
    /// </summary>
    public static IReadOnlySet<string> Grantable(Func<string, bool> isInRole)
    {
        if (isInRole(SystemAdmin)) return Staff.Select(s => s.Role).ToHashSet();
        if (!isInRole(Administrator)) return new HashSet<string>();
        var set = new HashSet<string> { Administrator, Write, Read };
        foreach (var r in new[] { Reports, Export }) if (isInRole(r)) set.Add(r);
        return set;
    }

    /// <summary>
    /// The roles a user ends up with when someone who may grant <paramref name="grantable"/> asks for
    /// <paramref name="wanted"/>: roles outside the granter's reach are left exactly as they were.
    /// </summary>
    public static HashSet<string> MergeRoles(IEnumerable<string> current, IEnumerable<string> wanted, IReadOnlySet<string> grantable)
    {
        var result = current.Where(r => !grantable.Contains(r)).ToHashSet();
        result.UnionWith(wanted.Where(grantable.Contains));
        return result;
    }

    public static string Label(string role) => Staff.FirstOrDefault(s => s.Role == role).Label ?? role;

    /// <summary>The data scope for a user with these roles and member id.</summary>
    public static DataScope ScopeFor(Func<string, bool> isInRole, int? memberId) =>
        SeeAllMembers.Any(isInRole) ? DataScope.Staff
        : memberId is int id ? DataScope.ForMember(id)
        : DataScope.None;
}

public static class AppClaimTypes
{
    public const string MemberId = "fjs:member_id";
}

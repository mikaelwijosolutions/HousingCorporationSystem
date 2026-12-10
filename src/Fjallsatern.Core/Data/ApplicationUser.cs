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
    /// <summary>Skriva: change member and fee data (includes reading).</summary>
    public const string Write = "Write";
    /// <summary>Läsa: see members, ownerships and invoices.</summary>
    public const string Read = "Read";
    /// <summary>Rapporter: run reports.</summary>
    public const string Reports = "Reports";
    /// <summary>Exportera: export data, e.g. customers to Spiris.</summary>
    public const string Export = "Export";
    /// <summary>Integrera: settings and connections for external systems.</summary>
    public const string Integrate = "Integrate";
    /// <summary>A member who logs in with BankID and sees only their own data.</summary>
    public const string Member = "Member";

    /// <summary>The staff permissions in display order, with Swedish labels.</summary>
    public static readonly IReadOnlyList<(string Role, string Label, string Description)> Staff =
    [
        (SystemAdmin, "Systemadmin", "Allt, inklusive användare och behörigheter"),
        (Write, "Skriva", "Ändra medlemmar, ägande och årsavgifter (kan även läsa)"),
        (Read, "Läsa", "Se medlemmar, ägande och fakturor"),
        (Reports, "Rapporter", "Ta fram rapporter"),
        (Export, "Exportera", "Exportera data, t.ex. kunder till Spiris"),
        (Integrate, "Integrera", "Inställningar och anslutningar mot externa system"),
    ];

    /// <summary>Every role the app uses; created by the migrate command and at startup.</summary>
    public static readonly IReadOnlyList<string> All = [.. Staff.Select(s => s.Role), Member];

    /// <summary>Roles that may see every member's data (reports and exports need it too).</summary>
    public static readonly IReadOnlyList<string> SeeAllMembers = [SystemAdmin, Write, Read, Reports, Export];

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

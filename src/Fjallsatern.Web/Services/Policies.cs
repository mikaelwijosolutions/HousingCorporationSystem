using Fjallsatern.Core.Data;
using Microsoft.AspNetCore.Authorization;

namespace Fjallsatern.Web.Services;

/// <summary>
/// Authorization policies. Systemadmin passes every policy. Läsa and Skriva give no admin access at all;
/// they only decide whether the user may change their own data on Mina sidor (see Roles.CanEditOwn).
/// </summary>
public static class Policies
{
    /// <summary>Any staff permission at all (shows the Administration menu).</summary>
    public const string Staff = "Staff";
    public const string SystemAdmin = "SystemAdmin";
    /// <summary>Administration pages: Systemadmin or Administratör.</summary>
    public const string Admin = "Admin";
    /// <summary>Old name for <see cref="Admin"/>, kept so pages written before the change still compile.</summary>
    public const string Read = Admin;
    /// <summary>Rapporter, which also covers the member register export to Excel.</summary>
    public const string Reports = "Reports";
    /// <summary>Users and permissions: Systemadmin or Administratör (who may only grant up to their own level).</summary>
    public const string Users = Admin;
    public const string Export = "Export";
    public const string Integrate = "Integrate";
    public const string Member = "Member";
    /// <summary>Styrelsen: members marked as board members, and Systemadmin/Administratör (see <see cref="BoardAuthorizationHandler"/>).</summary>
    public const string Board = "Board";

    public static AuthorizationBuilder AddAppPolicies(this AuthorizationBuilder b) => b
        .AddPolicy(Staff, p => p.RequireRole(Roles.Administration))
        .AddPolicy(SystemAdmin, p => p.RequireRole(Roles.SystemAdmin))
        .AddPolicy(Admin, p => p.RequireRole(Roles.SystemAdmin, Roles.Administrator))
        .AddPolicy(Reports, p => p.RequireRole(Roles.SystemAdmin, Roles.Reports))
        .AddPolicy(Export, p => p.RequireRole(Roles.SystemAdmin, Roles.Export))
        // Integrations belong to Systemadmin only (Mikael, 2026-12-10).
        .AddPolicy(Integrate, p => p.RequireRole(Roles.SystemAdmin))
        .AddPolicy(Member, p => p.RequireClaim(AppClaimTypes.MemberId))
        .AddPolicy(Board, p => p.AddRequirements(new BoardRequirement()));
}

using Fjallsatern.Core.Data;
using Microsoft.AspNetCore.Authorization;

namespace Fjallsatern.Web.Services;

/// <summary>
/// Authorization policies, one per permission. Systemadmin passes every policy, and Skriva includes Läsa.
/// </summary>
public static class Policies
{
    /// <summary>Any staff permission at all (shows the Administration menu).</summary>
    public const string Staff = "Staff";
    public const string SystemAdmin = "SystemAdmin";
    public const string Read = "Read";
    public const string Write = "Write";
    public const string Reports = "Reports";
    public const string Export = "Export";
    public const string Integrate = "Integrate";
    public const string Member = "Member";

    public static AuthorizationBuilder AddAppPolicies(this AuthorizationBuilder b) => b
        .AddPolicy(Staff, p => p.RequireRole(Roles.Staff.Select(s => s.Role)))
        .AddPolicy(SystemAdmin, p => p.RequireRole(Roles.SystemAdmin))
        .AddPolicy(Read, p => p.RequireRole(Roles.SystemAdmin, Roles.Write, Roles.Read))
        .AddPolicy(Write, p => p.RequireRole(Roles.SystemAdmin, Roles.Write))
        .AddPolicy(Reports, p => p.RequireRole(Roles.SystemAdmin, Roles.Reports))
        .AddPolicy(Export, p => p.RequireRole(Roles.SystemAdmin, Roles.Export))
        .AddPolicy(Integrate, p => p.RequireRole(Roles.SystemAdmin, Roles.Integrate))
        .AddPolicy(Member, p => p.RequireClaim(AppClaimTypes.MemberId));
}

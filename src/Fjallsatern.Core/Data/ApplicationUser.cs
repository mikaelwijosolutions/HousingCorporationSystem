using Microsoft.AspNetCore.Identity;

namespace Fjallsatern.Core.Data;

public class ApplicationUser : IdentityUser
{
    /// <summary>The member this login belongs to. Null for staff-only accounts.</summary>
    public int? MemberId { get; set; }
}

public static class Roles
{
    public const string Admin = "Admin";
    public const string Board = "Board";
    public const string Member = "Member";
}

public static class AppClaimTypes
{
    public const string MemberId = "fjs:member_id";
}

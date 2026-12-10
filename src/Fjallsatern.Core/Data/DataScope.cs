namespace Fjallsatern.Core.Data;

/// <summary>
/// Who the data is being read for. Every <see cref="AppDbContext"/> carries one, and the
/// global query filters use it. The default is <see cref="None"/>: no member data visible.
/// </summary>
public sealed record DataScope(int? MemberId, bool IsStaff)
{
    public static readonly DataScope None = new(null, false);
    public static readonly DataScope Staff = new(null, true);
    public static DataScope ForMember(int memberId) => new(memberId, false);
}

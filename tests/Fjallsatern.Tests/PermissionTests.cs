using Fjallsatern.Core.Data;

namespace Fjallsatern.Tests;

public class PermissionTests
{
    [Theory]
    [InlineData(Roles.SystemAdmin)]
    [InlineData(Roles.Write)]
    [InlineData(Roles.Read)]
    [InlineData(Roles.Reports)]
    [InlineData(Roles.Export)]
    public void Data_roles_see_all_members(string role) =>
        Assert.Equal(DataScope.Staff, Roles.ScopeFor(r => r == role, null));

    [Fact]
    public void Integrate_alone_sees_no_member_data() =>
        Assert.Equal(DataScope.None, Roles.ScopeFor(r => r == Roles.Integrate, null));

    [Fact]
    public void Member_sees_only_own_data() =>
        Assert.Equal(DataScope.ForMember(7), Roles.ScopeFor(r => r == Roles.Member, 7));

    [Fact]
    public void Integrate_user_linked_to_member_sees_own_data() =>
        Assert.Equal(DataScope.ForMember(7), Roles.ScopeFor(r => r == Roles.Integrate, 7));

    [Fact]
    public void All_staff_roles_have_labels() =>
        Assert.Equal(new[] { "Systemadmin", "Skriva", "Läsa", "Rapporter", "Exportera", "Integrera" }, Roles.Staff.Select(s => s.Label));
}

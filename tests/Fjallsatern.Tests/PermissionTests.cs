using Fjallsatern.Core.Data;

namespace Fjallsatern.Tests;

public class PermissionTests
{
    [Theory]
    [InlineData(Roles.SystemAdmin)]
    [InlineData(Roles.Administrator)]
    [InlineData(Roles.Reports)]
    [InlineData(Roles.Export)]
    public void Data_roles_see_all_members(string role) =>
        Assert.Equal(DataScope.Staff, Roles.ScopeFor(r => r == role, null));

    [Theory]
    [InlineData(Roles.Read)]
    [InlineData(Roles.Write)]
    public void Read_and_write_see_only_own_data(string role)
    {
        Assert.Equal(DataScope.ForMember(7), Roles.ScopeFor(r => r == role, 7));
        Assert.Equal(DataScope.None, Roles.ScopeFor(r => r == role, null));
        Assert.DoesNotContain(role, Roles.Administration);
    }

    [Fact]
    public void Read_without_write_makes_own_data_read_only()
    {
        Assert.False(Roles.CanEditOwn(r => r == Roles.Read));
        Assert.True(Roles.CanEditOwn(r => r is Roles.Read or Roles.Write));
        Assert.True(Roles.CanEditOwn(r => r == Roles.Write));
        Assert.True(Roles.CanEditOwn(r => r == Roles.Member)); // plain BankID member, as before
    }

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
        Assert.Equal(new[] { "Systemadmin", "Administratör", "Skriva", "Läsa", "Rapporter", "Exportera", "Integrera" }, Roles.Staff.Select(s => s.Label));
}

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
        Assert.Equal(new[] { "Systemadmin", "Administratör", "Skriva", "Läsa", "Rapporter", "Exportera" }, Roles.Staff.Select(s => s.Label));

    [Fact]
    public void Integrate_is_no_longer_assignable_but_the_role_still_exists()
    {
        Assert.DoesNotContain(Roles.Staff, s => s.Role == Roles.Integrate);
        Assert.Contains(Roles.Integrate, Roles.All);
        Assert.DoesNotContain(Roles.Integrate, Roles.Administration);
    }

    [Fact]
    public void Systemadmin_may_grant_everything() =>
        Assert.Equal(Roles.Staff.Select(s => s.Role).Order(), Roles.Grantable(r => r == Roles.SystemAdmin).Order());

    [Fact]
    public void Administrator_may_grant_up_to_own_level()
    {
        var g = Roles.Grantable(r => r == Roles.Administrator);
        Assert.Equal(new[] { Roles.Administrator, Roles.Read, Roles.Write }.Order(), g.Order());

        var withReports = Roles.Grantable(r => r is Roles.Administrator or Roles.Reports);
        Assert.Contains(Roles.Reports, withReports);
        Assert.DoesNotContain(Roles.Export, withReports);
        Assert.DoesNotContain(Roles.SystemAdmin, withReports);
    }

    [Theory]
    [InlineData(Roles.Read)]
    [InlineData(Roles.Write)]
    [InlineData(Roles.Reports)]
    [InlineData(Roles.Export)]
    public void Other_roles_may_grant_nothing(string role) =>
        Assert.Empty(Roles.Grantable(r => r == role));

    [Fact]
    public void Merge_keeps_roles_the_granter_cannot_touch()
    {
        var grantable = Roles.Grantable(r => r == Roles.Administrator);
        var result = Roles.MergeRoles([Roles.Export, Roles.Read], [Roles.Write], grantable);
        Assert.Equal(new[] { Roles.Export, Roles.Write }.Order(), result.Order());
        // Asking for a role out of reach does not add it.
        Assert.DoesNotContain(Roles.SystemAdmin, Roles.MergeRoles([], [Roles.SystemAdmin], grantable));
    }
}

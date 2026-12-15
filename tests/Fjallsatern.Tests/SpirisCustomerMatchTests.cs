using Fjallsatern.Core.Integrations;
using static Fjallsatern.Core.Integrations.SpirisCustomers;

namespace Fjallsatern.Tests;

public class SpirisCustomerMatchTests
{
    private static SpirisCustomer C(string id, string? number, string? pnr = null, bool active = true) => new(id, number, pnr, "Kund " + id, active);

    [Fact]
    public void Matches_on_customer_number_equal_to_member_code_first()
    {
        var outcome = FindMatches([new MemberKey(1, "lonan", "19600101-1234", null)],
                            [C("a", "LONAN"), C("b", "999", "600101-1234")]);
        var m = Assert.Single(outcome.Matches);
        Assert.Equal("a", m.Customer.Id);
        Assert.Equal(SpirisMatchKind.CustomerNumber, m.Kind);
    }

    [Fact]
    public void Falls_back_to_personal_number_in_any_format()
    {
        var outcome = FindMatches([new MemberKey(1, "lonan", "600101-1234", null)], [C("b", "1001", "196001011234")]);
        var m = Assert.Single(outcome.Matches);
        Assert.Equal("b", m.Customer.Id);
        Assert.Equal(SpirisMatchKind.PersonalNumber, m.Kind);
    }

    [Fact]
    public void Several_candidates_are_ambiguous_unless_only_one_is_active()
    {
        var two = FindMatches([new MemberKey(1, "x", "600101-1234", null)], [C("a", "1", "6001011234"), C("b", "2", "6001011234")]);
        Assert.Empty(two.Matches);
        Assert.Equal(new[] { 1 }, two.Ambiguous);

        var oneActive = FindMatches([new MemberKey(1, "x", "600101-1234", null)], [C("a", "1", "6001011234", active: false), C("b", "2", "6001011234")]);
        Assert.Equal("b", Assert.Single(oneActive.Matches).Customer.Id);
    }

    [Fact]
    public void Existing_links_are_kept_and_their_customer_is_taken()
    {
        var outcome = FindMatches([new MemberKey(1, "x", null, "a"), new MemberKey(2, "y", "6001011234", null)],
                            [C("a", "1", "6001011234")]);
        Assert.Equal(new[] { 1 }, outcome.AlreadyLinked);
        Assert.Empty(outcome.Matches);
        Assert.Equal(new[] { 2 }, outcome.Unmatched);
    }

    [Fact]
    public void A_link_to_a_customer_that_is_gone_is_reported()
    {
        var outcome = FindMatches([new MemberKey(1, "x", null, "gone")], [C("a", "1")]);
        Assert.Equal(new[] { 1 }, outcome.LinkMissing);
    }

    [Fact]
    public void One_customer_is_never_given_to_two_members()
    {
        var outcome = FindMatches([new MemberKey(1, "x", "6001011234", null), new MemberKey(2, "y", "196001011234", null)],
                            [C("a", "1", "600101-1234")]);
        Assert.Empty(outcome.Matches);
        Assert.Equal(new[] { 1, 2 }, outcome.Ambiguous.Order());
    }

    [Fact]
    public void No_hit_is_unmatched()
    {
        var outcome = FindMatches([new MemberKey(1, "x", null, null)], [C("a", "1", "6001011234")]);
        Assert.Equal(new[] { 1 }, outcome.Unmatched);
    }

    [Fact]
    public void Falls_back_to_email_then_name_as_suggestions()
    {
        var byEmail = FindMatches([new MemberKey(1, "x", null, null, "Anna@Exempel.se", "Anna", "Berg")],
                                  [new SpirisCustomer("a", "1", null, "Någon annan", true, "anna@exempel.se")]);
        var e = Assert.Single(byEmail.Matches);
        Assert.Equal(SpirisMatchKind.Email, e.Kind);

        var byName = FindMatches([new MemberKey(1, "x", null, null, null, "Anna", "Berg")],
                                 [new SpirisCustomer("a", "1", null, "berg  anna", true)]);
        var n = Assert.Single(byName.Matches);
        Assert.Equal(SpirisMatchKind.Name, n.Kind);
    }

    [Fact]
    public void Two_customers_with_the_same_name_are_ambiguous()
    {
        var outcome = FindMatches([new MemberKey(1, "x", null, null, null, "Anna", "Berg")],
                                  [new SpirisCustomer("a", "1", null, "Anna Berg", true), new SpirisCustomer("b", "2", null, "Berg Anna", true)]);
        Assert.Empty(outcome.Matches);
        Assert.Equal(new[] { 1 }, outcome.Ambiguous);
    }
}

using System.Text.Json.Nodes;
using Fjallsatern.Core.Integrations;
using Fjallsatern.Core.Services;

namespace Fjallsatern.Tests;

public class SpirisCustomerUpdateTests
{
    private static ContactDetails D(string first = "Anna", string last = "Berg", string? street = "Storgatan 1", string? postal = "123 45 Åre",
                                    string? email = "anna@exempel.se", string? phone = null, string? mobile = "070-1234567") =>
        new(first, last, street, postal, email, phone, mobile);

    private static JsonObject Customer(string name = "Anna Berg") => new()
    {
        ["Id"] = "abc", ["Name"] = name, ["InvoiceAddress1"] = "Storgatan 1", ["InvoicePostalCode"] = "123 45",
        ["InvoiceCity"] = "Åre", ["EmailAddress"] = "anna@exempel.se", ["TermsOfPaymentId"] = "t1", ["Note"] = "kvar",
    };

    [Fact]
    public void Only_changed_fields_are_set_and_the_rest_is_kept()
    {
        var c = Customer();
        var fields = SpirisCustomerUpdate.Apply(c, D(), D(email: "ny@exempel.se", postal: "83013 Hamra"));
        Assert.Equal(["Postnummer och ort", "E-post"], fields);
        Assert.Equal("ny@exempel.se", (string?)c["EmailAddress"]);
        Assert.Equal("830 13", (string?)c["InvoicePostalCode"]);
        Assert.Equal("Hamra", (string?)c["InvoiceCity"]);
        Assert.Equal("Anna Berg", (string?)c["Name"]);
        Assert.Equal("kvar", (string?)c["Note"]);
        Assert.Equal("t1", (string?)c["TermsOfPaymentId"]);
    }

    [Fact]
    public void Nothing_changed_gives_no_fields()
    {
        Assert.Empty(SpirisCustomerUpdate.Apply(Customer(), D(), D()));
    }

    [Fact]
    public void Name_keeps_the_order_used_in_spiris()
    {
        var lastFirst = Customer("Berg Anna");
        SpirisCustomerUpdate.Apply(lastFirst, D(), D(last: "Lund"));
        Assert.Equal("Lund Anna", (string?)lastFirst["Name"]);

        var firstLast = Customer("Anna Berg");
        SpirisCustomerUpdate.Apply(firstLast, D(), D(last: "Lund"));
        Assert.Equal("Anna Lund", (string?)firstLast["Name"]);
    }

    [Fact]
    public void Unreadable_postal_address_leaves_postnummer_and_ort()
    {
        var c = Customer();
        var fields = SpirisCustomerUpdate.Apply(c, D(), D(postal: "Åre"));
        Assert.Empty(fields);
        Assert.Equal("123 45", (string?)c["InvoicePostalCode"]);
    }

    [Theory]
    [InlineData("123 45 Åre", "123 45", "Åre")]
    [InlineData("12345 Åre", "123 45", "Åre")]
    [InlineData("SE-123 45  Undersåker", "123 45", "Undersåker")]
    public void Splits_postal_address(string value, string code, string city)
    {
        Assert.Equal((code, city), SpirisCustomerUpdate.SplitPostalAddress(value));
    }
}

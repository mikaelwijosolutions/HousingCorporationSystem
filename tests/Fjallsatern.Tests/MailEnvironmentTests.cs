using Fjallsatern.Core.Services;

namespace Fjallsatern.Tests;

public class MailEnvironmentTests
{
    private static readonly string[] ProdHosts = ["hcs.wijosolutions.se", "app.fjallsatern.se"];

    [Fact]
    public void Links_to_another_name_of_the_site_use_the_public_address()
    {
        var html = """<a href="https://hcs.wijosolutions.se/mina-sidor?x=1">a</a> http://HCS.wijosolutions.se/b""";
        var result = MailEnvironment.RewriteLinks(html, "app.fjallsatern.se", ProdHosts);
        Assert.Equal("""<a href="https://app.fjallsatern.se/mina-sidor?x=1">a</a> https://app.fjallsatern.se/b""", result);
    }

    [Fact]
    public void Other_sites_and_longer_host_names_are_left_alone()
    {
        var html = "https://fjallsatern.se/kontakt https://hcs.wijosolutions.se.evil.example/x https://hcs.staging.wijosolutions.se/";
        Assert.Equal(html, MailEnvironment.RewriteLinks(html, "app.fjallsatern.se", ProdHosts));
    }

    [Fact]
    public void Without_a_public_host_nothing_changes()
    {
        var html = "https://hcs.wijosolutions.se/x";
        Assert.Equal(html, MailEnvironment.RewriteLinks(html, "", ProdHosts));
        Assert.Equal(html, MailEnvironment.RewriteLinks(html, "app.fjallsatern.se", MailEnvironment.SplitHosts("*")));
    }

    [Fact]
    public void Test_subject_is_marked_once()
    {
        Assert.Equal("[TEST] Inbjudan", MailEnvironment.TestSubject("Inbjudan"));
        Assert.Equal("[TEST] Inbjudan", MailEnvironment.TestSubject("[TEST] Inbjudan"));
    }
}

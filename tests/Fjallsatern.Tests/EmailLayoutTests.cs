using System.Net;
using System.Text.Json;
using Fjallsatern.Core.Integrations;
using Fjallsatern.Core.Services;

namespace Fjallsatern.Tests;

public class EmailLayoutTests
{
    private static readonly SettingsValues Settings = new()
    {
        AssociationName = "Brf Fjällsätern", ShortName = "Fjällsätern", Place = "Tänndalen",
        StreetAddress = "Fjällvägen 1", PostalAddress = "840 98 Tänndalen", Phone = "0684-123 45",
        ContactEmail = "info@fjallsatern.se", Website = "https://fjallsatern.se/", OrganisationNumber = "769600-0000",
    };

    // 1x1 PNG
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    [Fact]
    public void Wraps_the_message_with_logo_name_and_contact_details()
    {
        var logo = new EmailImage(EmailLayout.LogoContentId, "logo.png", "image/png", Png);
        var mail = EmailLayout.Build(Settings, "Fjällsätern: testmejl", "<p>Hej!</p><p>Välkommen.</p>", logo);

        Assert.Contains("src=\"cid:logo\"", mail.Html);
        Assert.Contains("Brf Fj", mail.Html);
        Assert.Contains("<p>Välkommen.</p>", mail.Html);
        Assert.Contains("mailto:info@fjallsatern.se", mail.Html);
        Assert.Contains("769600-0000", mail.Html);
        Assert.Contains("Vi ber dig aldrig om lösenord", WebUtility.HtmlDecode(mail.Html));
        Assert.Single(mail.InlineImages);
        Assert.Equal("info@fjallsatern.se", mail.ReplyTo);
    }

    [Fact]
    public void Without_a_logo_no_image_is_referenced()
    {
        var mail = EmailLayout.Build(Settings, "s", "<p>x</p>", null);
        Assert.DoesNotContain("cid:", mail.Html);
        Assert.Empty(mail.InlineImages);
    }

    [Fact]
    public void Text_version_keeps_links_lists_and_footer()
    {
        var body = "<p>Hej <b>Anna</b>!</p><ul><li>Stuga 3, vecka 2 2027</li><li>Stuga 4, vecka 3 2027</li></ul>"
                   + EmailLayout.Button("https://hcs.example/mina-sidor?a=1&b=2", "Öppna Mina sidor")
                   + "<p>Rad ett<br>Rad två &amp; tre</p>";
        var text = EmailLayout.Build(Settings, "s", body, null).Text;

        Assert.Contains("Hej Anna!", text);
        Assert.Contains("• Stuga 3, vecka 2 2027\n• Stuga 4, vecka 3 2027", text);
        Assert.Contains("Öppna Mina sidor: https://hcs.example/mina-sidor?a=1&b=2", text);
        Assert.Contains("Rad ett\nRad två & tre", text);
        Assert.Contains("Brf Fjällsätern", text);
        Assert.Contains("info@fjallsatern.se", text);
        Assert.DoesNotContain("<", text);
    }

    [Fact]
    public void Logo_size_follows_the_png_header()
    {
        var png = new byte[24];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(png, 0);
        png[19] = 152; png[23] = 147;   // width 152, height 147
        Assert.Equal((58, 56), EmailLayout.LogoSize(png, 56));
        png[18] = 4; png[19] = 0; png[23] = 100;   // 1024 x 100: limited to 200 wide
        Assert.Equal((200, 20), EmailLayout.LogoSize(png, 56));
        Assert.Equal((0, 56), EmailLayout.LogoSize([1, 2, 3], 56));
    }

    [Fact]
    public async Task Graph_sends_the_logo_as_an_inline_attachment_and_sets_reply_to()
    {
        var http = new FakeHandler();
        http.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"access_token":"tok","expires_in":3599}""", System.Text.Encoding.UTF8, "application/json"),
        });
        http.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Accepted));
        var client = new GraphMailClient(new GraphMailOptions { TenantId = "t", ClientId = "c", ClientSecret = "s" },
            new HttpClient(http), TimeProvider.System);
        var logo = new EmailImage("logo", "logo.png", "image/png", Png);

        await client.SendAsync("noreply@wijosolutions.se", "Brf Fjällsätern", "a@b.se", "Hej", "<img src=\"cid:logo\">",
            [logo], "info@fjallsatern.se");

        using var doc = JsonDocument.Parse(http.Bodies[1]);
        var msg = doc.RootElement.GetProperty("message");
        var att = msg.GetProperty("attachments")[0];
        Assert.Equal("#microsoft.graph.fileAttachment", att.GetProperty("@odata.type").GetString());
        Assert.True(att.GetProperty("isInline").GetBoolean());
        Assert.Equal("logo", att.GetProperty("contentId").GetString());
        Assert.Equal(Convert.ToBase64String(Png), att.GetProperty("contentBytes").GetString());
        Assert.Equal("info@fjallsatern.se", msg.GetProperty("replyTo")[0].GetProperty("emailAddress").GetProperty("address").GetString());
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public Queue<HttpResponseMessage> Responses { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            return Responses.Dequeue();
        }
    }
}

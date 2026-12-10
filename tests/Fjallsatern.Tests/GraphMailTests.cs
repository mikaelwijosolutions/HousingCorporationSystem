using System.Net;
using System.Text.Json;
using Fjallsatern.Core.Integrations;

namespace Fjallsatern.Tests;

public class GraphMailTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string Body)> Calls { get; } = [];
        public Queue<HttpResponseMessage> Responses { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return Responses.Dequeue();
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    private static readonly GraphMailOptions Options = new() { TenantId = "wijosolutions.se", ClientId = "app-id", ClientSecret = "s3cret" };

    [Fact]
    public async Task Gets_a_token_then_sends_as_the_from_mailbox()
    {
        var http = new FakeHandler();
        http.Responses.Enqueue(Json("""{"access_token":"tok","expires_in":3599}"""));
        http.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Accepted));
        var client = new GraphMailClient(Options, new HttpClient(http), TimeProvider.System);

        await client.SendAsync("noreply@wijosolutions.se", "Fjällsätern", "a@b.se", "Hej", "<p>x</p>");

        var (tokenReq, tokenBody) = http.Calls[0];
        Assert.Equal("https://login.microsoftonline.com/wijosolutions.se/oauth2/v2.0/token", tokenReq.RequestUri!.ToString());
        Assert.Contains("grant_type=client_credentials", tokenBody);
        Assert.Contains("scope=https%3A%2F%2Fgraph.microsoft.com%2F.default", tokenBody);

        var (sendReq, sendBody) = http.Calls[1];
        Assert.Equal("https://graph.microsoft.com/v1.0/users/noreply%40wijosolutions.se/sendMail", sendReq.RequestUri!.ToString());
        Assert.Equal("Bearer tok", sendReq.Headers.Authorization!.ToString());
        using var doc = JsonDocument.Parse(sendBody);
        var msg = doc.RootElement.GetProperty("message");
        Assert.Equal("Hej", msg.GetProperty("subject").GetString());
        Assert.Equal("a@b.se", msg.GetProperty("toRecipients")[0].GetProperty("emailAddress").GetProperty("address").GetString());
    }

    [Fact]
    public async Task Reuses_the_token_for_the_next_mail()
    {
        var http = new FakeHandler();
        http.Responses.Enqueue(Json("""{"access_token":"tok","expires_in":3599}"""));
        http.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Accepted));
        http.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.Accepted));
        var client = new GraphMailClient(Options, new HttpClient(http), TimeProvider.System);

        await client.SendAsync("noreply@wijosolutions.se", "F", "a@b.se", "1", "x");
        await client.SendAsync("noreply@wijosolutions.se", "F", "c@d.se", "2", "y");

        Assert.Equal(3, http.Calls.Count);
    }

    [Fact]
    public async Task Graph_error_is_reported_with_its_message()
    {
        var http = new FakeHandler();
        http.Responses.Enqueue(Json("""{"access_token":"tok","expires_in":3599}"""));
        http.Responses.Enqueue(Json("""{"error":{"code":"ErrorAccessDenied","message":"Access is denied."}}""", HttpStatusCode.Forbidden));
        var client = new GraphMailClient(Options, new HttpClient(http), TimeProvider.System);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.SendAsync("noreply@wijosolutions.se", "F", "a@b.se", "s", "x"));
        Assert.Contains("403", ex.Message);
        Assert.Contains("ErrorAccessDenied", ex.Message);
    }
}

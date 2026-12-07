using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Mindflow.Api.Services.Email;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests.Reminders;

public class GmailClientTests
{
    private static readonly IConfiguration Configuration = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Google:ClientId"] = "gmail-client.apps.googleusercontent.com",
            ["Google:ClientSecret"] = "gmail-client-secret",
            ["Google:Gmail:RedirectUri"] = "https://api.test/integrations/google/gmail/callback"
        })
        .Build();

    private static string IdToken(string email)
    {
        static string Part(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"{Part("""{"alg":"none"}""")}.{Part($$"""{"email":"{{email}}"}""")}.sig";
    }

    [Fact]
    public async Task Exchange_reads_the_account_address_refresh_token_and_send_permission()
    {
        var http = new FakeGoogleHttp(_ => (HttpStatusCode.OK, $$"""
            {"access_token":"access","expires_in":3599,"refresh_token":"refresh","token_type":"Bearer",
             "scope":"openid https://www.googleapis.com/auth/userinfo.email https://www.googleapis.com/auth/gmail.send",
             "id_token":"{{IdToken("me@gmail.test")}}"}
            """));

        var authorization = await new GmailClient(Configuration, http).ExchangeCodeAsync("the-code", CancellationToken.None);

        Assert.Equal(new GmailAuthorization("me@gmail.test", "refresh", true), authorization);
        var (method, uri, body) = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("https://oauth2.googleapis.com/token", uri.ToString());
        Assert.Contains("code=the-code", body);
        Assert.Contains("redirect_uri=https%3A%2F%2Fapi.test%2Fintegrations%2Fgoogle%2Fgmail%2Fcallback", body);
    }

    [Fact]
    public async Task Exchange_without_the_send_scope_reports_it()
    {
        var http = new FakeGoogleHttp(_ => (HttpStatusCode.OK, $$"""
            {"access_token":"access","expires_in":3599,"refresh_token":"refresh","scope":"openid email","id_token":"{{IdToken("me@gmail.test")}}"}
            """));

        var authorization = await new GmailClient(Configuration, http).ExchangeCodeAsync("the-code", CancellationToken.None);

        Assert.False(authorization.CanSend);
    }

    [Fact]
    public async Task Revoke_posts_the_token_to_google()
    {
        var http = new FakeGoogleHttp(_ => (HttpStatusCode.OK, "{}"));

        await new GmailClient(Configuration, http).RevokeAsync("refresh", CancellationToken.None);

        var (method, uri, body) = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("https://oauth2.googleapis.com/revoke", uri.ToString());
        Assert.Equal("token=refresh", body);
    }

    [Fact]
    public async Task Send_refreshes_the_access_token_and_posts_the_raw_message()
    {
        var http = new FakeGoogleHttp(request => request.RequestUri!.Host == "oauth2.googleapis.com"
            ? (HttpStatusCode.OK, """{"access_token":"fresh-access","expires_in":3599,"token_type":"Bearer"}""")
            : (HttpStatusCode.OK, """{"id":"m1","threadId":"t1"}"""));
        var message = new EmailMessage("inbox@own.test", "Mindflow: test poczty", "<p>Cześć</p>", "Cześć").ToMime("me@gmail.test");

        await new GmailClient(Configuration, http).SendAsync("refresh", message, CancellationToken.None);

        Assert.Equal(2, http.Requests.Count);
        Assert.Equal("https://oauth2.googleapis.com/token", http.Requests[0].Uri.ToString());
        Assert.Contains("refresh_token=refresh", http.Requests[0].Body);
        var (method, uri, body) = http.Requests[1];
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("https://gmail.googleapis.com/gmail/v1/users/me/messages/send", uri.GetLeftPart(UriPartial.Path));
        Assert.Equal("Bearer fresh-access", http.Authorizations[1]);
        var raw = JsonDocument.Parse(body).RootElement.GetProperty("raw").GetString()!;
        Assert.DoesNotContain("+", raw);
        Assert.DoesNotContain("/", raw);
        var padded = raw.Replace('-', '+').Replace('_', '/').PadRight(raw.Length + (4 - raw.Length % 4) % 4, '=');
        var mime = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
        Assert.Contains("From: me@gmail.test", mime);
        Assert.Contains("To: inbox@own.test", mime);
        Assert.Contains("Subject: Mindflow: test poczty", mime);
    }

    [Fact]
    public async Task Send_with_a_revoked_refresh_token_reports_expired_authorization()
    {
        var http = new FakeGoogleHttp(_ => (HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}"""));
        var message = new EmailMessage("inbox@own.test", "s", "<p>h</p>", "t").ToMime("me@gmail.test");

        await Assert.ThrowsAsync<GmailAuthorizationExpiredException>(() =>
            new GmailClient(Configuration, http).SendAsync("refresh", message, CancellationToken.None));

        Assert.Single(http.Requests);
    }
}

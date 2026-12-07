using System.Net;
using System.Text;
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
}

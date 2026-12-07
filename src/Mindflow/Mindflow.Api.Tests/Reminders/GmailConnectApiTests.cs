using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services.Ai;
using Mindflow.Api.Services.Email;
using Mindflow.Api.Services.GoogleCalendar;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests.Reminders;

public class GmailApiFactory : MindflowApiFactory
{
    public const string GmailRedirectUri = "https://api.test/integrations/google/gmail/callback";

    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>(base.Settings)
    {
        ["Ai:KeyEncryptionKey"] = EmailReminderChannelTests.KeyEncryptionKey,
        ["Google:ClientId"] = "gmail-client.apps.googleusercontent.com",
        ["Google:ClientSecret"] = "gmail-client-secret",
        ["Google:Gmail:RedirectUri"] = GmailRedirectUri,
        ["Google:Gmail:FrontendReturnUrl"] = "https://app.test/"
    };

    public WebApplicationFactory<Program> WithGmail(IGmailClient gmail, Action<IWebHostBuilder>? configure = null) =>
        WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services => services.AddSingleton(gmail));
            configure?.Invoke(builder);
        });

    public static HttpClient UserClient(WebApplicationFactory<Program> app, Guid userId)
    {
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", CreateUserJwt(userId));
        return client;
    }

    public async Task<string> ConnectAsync(Guid userId, string email = "me@gmail.test", string refreshToken = "refresh-token-1")
    {
        var encrypted = Services.GetRequiredService<IAiKeyProtector>().Protect(userId, refreshToken);
        await WithDbAsync(async db =>
        {
            db.GmailConnections.Add(new GmailConnection
            {
                UserId = userId,
                Email = email,
                RefreshTokenEncrypted = encrypted,
                ConnectedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        });
        return encrypted;
    }
}

public class GmailConnectApiTests(GmailApiFactory factory) : IClassFixture<GmailApiFactory>
{
    private string StateFor(Guid userId) => factory.Services.GetRequiredService<IOAuthStateProtector>().Create(userId);

    private static async Task<string?> CallbackAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync($"/integrations/google/gmail/callback?{query}");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location?.ToString();
    }

    [LocalDatabaseFact]
    public async Task Connect_returns_a_consent_url_for_offline_gmail_send()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);

        var response = await client.GetFromJsonAsync<GmailConnectResponse>("/integrations/google/gmail/connect", MindflowApiFactory.Json);

        var url = new Uri(response!.Url);
        Assert.Equal("accounts.google.com", url.Host);
        var query = QueryHelpers.ParseQuery(url.Query);
        Assert.Contains("https://www.googleapis.com/auth/gmail.send", query["scope"].ToString().Split(' '));
        Assert.Contains("email", query["scope"].ToString().Split(' '));
        Assert.Equal("offline", query["access_type"].ToString());
        Assert.Equal("consent", query["prompt"].ToString());
        Assert.Equal(GmailApiFactory.GmailRedirectUri, query["redirect_uri"].ToString());
        Assert.Equal("gmail-client.apps.googleusercontent.com", query["client_id"].ToString());
        Assert.True(factory.Services.GetRequiredService<IOAuthStateProtector>().TryRead(query["state"].ToString(), out var stateUser));
        Assert.Equal(user.Id, stateUser);
    }

    [LocalDatabaseFact]
    public async Task Connect_is_unavailable_without_gmail_configuration_or_encryption_key()
    {
        var user = await factory.CreateUserAsync();

        foreach (var (key, value) in new[] { ("Google:Gmail:RedirectUri", ""), ("Google:ClientSecret", ""), ("Ai:KeyEncryptionKey", "") })
        {
            using var client = GmailApiFactory.UserClient(factory.WithWebHostBuilder(builder => builder.UseSetting(key, value)), user.Id);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/integrations/google/gmail/connect")).StatusCode);
        }
    }

    [LocalDatabaseFact]
    public async Task Callback_with_invalid_state_or_consent_error_redirects_with_error()
    {
        var user = await factory.CreateUserAsync();
        var gmail = new FakeGmailClient();
        using var client = GmailApiFactory.UserClient(factory.WithGmail(gmail), user.Id);
        var state = Uri.EscapeDataString(StateFor(user.Id));

        Assert.Equal("https://app.test/?gmail=error", await CallbackAsync(client, "code=abc&state=forged.state"));
        Assert.Equal("https://app.test/?gmail=error", await CallbackAsync(client, "code=abc"));
        Assert.Equal("https://app.test/?gmail=error", await CallbackAsync(client, $"error=access_denied&state={state}"));

        Assert.Empty(gmail.Codes);
        Assert.False(await factory.WithDbAsync(db => db.GmailConnections.AnyAsync(c => c.UserId == user.Id)));
    }

    [LocalDatabaseFact]
    public async Task Callback_stores_the_encrypted_refresh_token_and_redirects_connected()
    {
        var user = await factory.CreateUserAsync();
        var gmail = new FakeGmailClient { Authorization = new GmailAuthorization("first@gmail.test", "refresh-token-1", true) };
        using var client = GmailApiFactory.UserClient(factory.WithGmail(gmail), user.Id);

        var location = await CallbackAsync(client, $"code=code-1&state={Uri.EscapeDataString(StateFor(user.Id))}");

        Assert.Equal("https://app.test/?gmail=connected", location);
        Assert.Equal(["code-1"], gmail.Codes);
        var stored = await factory.WithDbAsync(db => db.GmailConnections.AsNoTracking().SingleAsync(c => c.UserId == user.Id));
        Assert.Equal("first@gmail.test", stored.Email);
        Assert.DoesNotContain("refresh-token-1", stored.RefreshTokenEncrypted);
        var protector = factory.Services.GetRequiredService<IAiKeyProtector>();
        Assert.Equal("refresh-token-1", protector.Unprotect(user.Id, stored.RefreshTokenEncrypted));

        gmail.Authorization = new GmailAuthorization("second@gmail.test", "refresh-token-2", true);
        Assert.Equal("https://app.test/?gmail=connected", await CallbackAsync(client, $"code=code-2&state={Uri.EscapeDataString(StateFor(user.Id))}"));
        var replaced = await factory.WithDbAsync(db => db.GmailConnections.AsNoTracking().SingleAsync(c => c.UserId == user.Id));
        Assert.Equal("second@gmail.test", replaced.Email);
        Assert.Equal("refresh-token-2", protector.Unprotect(user.Id, replaced.RefreshTokenEncrypted));
    }

    [LocalDatabaseFact]
    public async Task Callback_without_refresh_token_or_send_permission_redirects_with_error()
    {
        var user = await factory.CreateUserAsync();
        var gmail = new FakeGmailClient();
        using var client = GmailApiFactory.UserClient(factory.WithGmail(gmail), user.Id);

        gmail.Authorization = new GmailAuthorization("me@gmail.test", null, true);
        Assert.Equal("https://app.test/?gmail=error", await CallbackAsync(client, $"code=a&state={Uri.EscapeDataString(StateFor(user.Id))}"));
        gmail.Authorization = new GmailAuthorization("me@gmail.test", "refresh-token-1", false);
        Assert.Equal("https://app.test/?gmail=error", await CallbackAsync(client, $"code=b&state={Uri.EscapeDataString(StateFor(user.Id))}"));

        Assert.False(await factory.WithDbAsync(db => db.GmailConnections.AnyAsync(c => c.UserId == user.Id)));
    }

    [LocalDatabaseFact]
    public async Task Delete_revokes_the_token_and_removes_the_connection()
    {
        var user = await factory.CreateUserAsync();
        await factory.ConnectAsync(user.Id);
        var gmail = new FakeGmailClient();
        using var client = GmailApiFactory.UserClient(factory.WithGmail(gmail), user.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/integrations/google/gmail")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/integrations/google/gmail")).StatusCode);

        Assert.Equal(["refresh-token-1"], gmail.Revoked);
        Assert.False(await factory.WithDbAsync(db => db.GmailConnections.AnyAsync(c => c.UserId == user.Id)));
    }

    [LocalDatabaseFact]
    public async Task Delete_keeps_the_google_grant_when_the_calendar_uses_the_same_account()
    {
        var user = await factory.CreateUserAsync();
        await factory.ConnectAsync(user.Id, email: "me@gmail.test");
        await factory.WithDbAsync(async db =>
        {
            db.GoogleCalendarConnections.Add(new GoogleCalendarConnection
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                GoogleAccountEmail = "Me@Gmail.test",
                RefreshTokenEncrypted = "calendar-token",
                DedicatedCalendarId = "mindflow",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        });
        var gmail = new FakeGmailClient();
        using var client = GmailApiFactory.UserClient(factory.WithGmail(gmail), user.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/integrations/google/gmail")).StatusCode);

        Assert.Empty(gmail.Revoked);
        Assert.False(await factory.WithDbAsync(db => db.GmailConnections.AnyAsync(c => c.UserId == user.Id)));
    }
}

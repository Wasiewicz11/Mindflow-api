using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests.Reminders;

public class GmailEmailApiTests(GmailApiFactory factory) : IClassFixture<GmailApiFactory>
{
    [LocalDatabaseFact]
    public async Task Email_settings_show_gmail_availability_and_the_connected_address()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);

        var before = await client.GetFromJsonAsync<EmailSettingsResponse>("/notifications/email", MindflowApiFactory.Json);
        Assert.True(before!.GmailAvailable);
        Assert.Null(before.GmailAddress);

        await factory.ConnectAsync(user.Id, email: "me@gmail.test");

        var after = await client.GetFromJsonAsync<EmailSettingsResponse>("/notifications/email", MindflowApiFactory.Json);
        Assert.Equal("me@gmail.test", after!.GmailAddress);
        Assert.False(after.OwnServer);
        Assert.Equal(user.Email, after.EffectiveRecipient);

        using var unconfigured = GmailApiFactory.UserClient(
            factory.WithWebHostBuilder(builder => builder.UseSetting("Google:Gmail:RedirectUri", "")), user.Id);
        var unavailable = await unconfigured.GetFromJsonAsync<EmailSettingsResponse>("/notifications/email", MindflowApiFactory.Json);
        Assert.False(unavailable!.GmailAvailable);
    }

    [LocalDatabaseFact]
    public async Task Email_counts_as_configured_with_a_gmail_connection_only()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);

        var before = await client.GetFromJsonAsync<NotificationSettingsResponse>("/notifications/settings", MindflowApiFactory.Json);
        Assert.False(before!.EmailConfigured);

        await factory.ConnectAsync(user.Id);

        var after = await client.GetFromJsonAsync<NotificationSettingsResponse>("/notifications/settings", MindflowApiFactory.Json);
        Assert.True(after!.EmailConfigured);
    }
}

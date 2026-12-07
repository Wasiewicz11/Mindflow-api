using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services.Email;
using Mindflow.Api.Services.Reminders;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests.Reminders;

public class GmailEmailApiTests(GmailApiFactory factory) : IClassFixture<GmailApiFactory>
{
    private sealed class RecordingSender : IEmailSender
    {
        public List<(EmailOptions Smtp, EmailMessage Message)> Sent { get; } = [];
        public Task SendAsync(EmailOptions smtp, EmailMessage message, CancellationToken ct) { Sent.Add((smtp, message)); return Task.CompletedTask; }
    }

    private static object OwnServer(string? recipient = "inbox@own.test") => new
    {
        host = "mail.own.test", port = 465, useSsl = true, username = "me@own.test", password = "s3cret", from = "me@own.test", recipient
    };

    private WebApplicationFactory<Program> App(FakeGmailClient gmail, RecordingSender smtp, string? gmailRedirectUri = null) =>
        factory.WithGmail(gmail, builder =>
        {
            builder.UseSetting("Email:Smtp:Host", "smtp.global.test");
            builder.UseSetting("Email:Smtp:From", "Mindflow <noreply@mindflow.test>");
            builder.UseSetting("Notifications:FrontendUrl", "https://app.test");
            if (gmailRedirectUri is not null) builder.UseSetting("Google:Gmail:RedirectUri", gmailRedirectUri);
            builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender>(smtp));
        });

    private static ReminderMessage MessageFor(Guid userId) => new(
        Guid.NewGuid(), userId, Guid.NewGuid(), "⏰ Lek", "Teraz · termin dziś 08:00", "dziś 08:00", DateTimeOffset.UtcNow, "https://app.test/zadania/x", "tok");

    private static async Task<bool> SendReminderAsync(WebApplicationFactory<Program> app, Guid userId)
    {
        using var scope = app.Services.CreateScope();
        var channel = scope.ServiceProvider.GetServices<IReminderChannel>().Single(c => c.Name == "email");
        return await channel.SendAsync(MessageFor(userId), CancellationToken.None);
    }

    private static string Address(InternetAddressList list) => ((MailboxAddress)Assert.Single(list)).Address;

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

    [LocalDatabaseFact]
    public async Task Test_message_goes_through_gmail_from_the_connected_address_to_the_effective_recipient()
    {
        var user = await factory.CreateUserAsync();
        var gmail = new FakeGmailClient();
        var smtp = new RecordingSender();
        using var client = GmailApiFactory.UserClient(App(gmail, smtp), user.Id);
        await client.PutAsJsonAsync("/notifications/email", OwnServer());
        await factory.ConnectAsync(user.Id, email: "me@gmail.test", refreshToken: "refresh-token-1");

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/notifications/email/test", null)).StatusCode);

        var (refreshToken, message) = Assert.Single(gmail.Sent);
        Assert.Equal("refresh-token-1", refreshToken);
        Assert.Equal("me@gmail.test", Address(message.From));
        Assert.Equal("inbox@own.test", Address(message.To));
        Assert.Empty(smtp.Sent);
    }

    [LocalDatabaseFact]
    public async Task Test_message_with_an_expired_gmail_connection_is_a_bad_request()
    {
        var user = await factory.CreateUserAsync();
        var gmail = new FakeGmailClient { SendFailure = new GmailAuthorizationExpiredException() };
        using var client = GmailApiFactory.UserClient(App(gmail, new RecordingSender()), user.Id);
        await factory.ConnectAsync(user.Id);

        var response = await client.PostAsync("/notifications/email/test", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Połączenie z Google wygasło. Połącz konto ponownie.",
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [LocalDatabaseFact]
    public async Task Reminder_mail_prefers_gmail_over_own_and_global_smtp()
    {
        var user = await factory.CreateUserAsync();
        var gmail = new FakeGmailClient();
        var smtp = new RecordingSender();
        var app = App(gmail, smtp);
        using var client = GmailApiFactory.UserClient(app, user.Id);
        await client.PutAsJsonAsync("/notifications/email", OwnServer(recipient: null));
        await factory.ConnectAsync(user.Id, email: "me@gmail.test");

        Assert.True(await SendReminderAsync(app, user.Id));

        var (_, message) = Assert.Single(gmail.Sent);
        Assert.Equal("me@gmail.test", Address(message.From));
        Assert.Equal(user.Email, Address(message.To));
        Assert.Contains("https://app.test/przypomnienie?t=tok", message.TextBody);
        Assert.Empty(smtp.Sent);
    }

    [LocalDatabaseFact]
    public async Task Reminder_mail_with_an_expired_gmail_connection_is_not_delivered()
    {
        var user = await factory.CreateUserAsync();
        var gmail = new FakeGmailClient { SendFailure = new GmailAuthorizationExpiredException() };
        var smtp = new RecordingSender();
        await factory.ConnectAsync(user.Id);

        Assert.False(await SendReminderAsync(App(gmail, smtp), user.Id));
        Assert.Empty(smtp.Sent);
    }

    [LocalDatabaseFact]
    public async Task Gmail_connection_is_ignored_when_gmail_is_not_configured()
    {
        var user = await factory.CreateUserAsync();
        var gmail = new FakeGmailClient();
        var smtp = new RecordingSender();
        await factory.ConnectAsync(user.Id);

        Assert.True(await SendReminderAsync(App(gmail, smtp, gmailRedirectUri: ""), user.Id));

        Assert.Empty(gmail.Sent);
        Assert.Equal("smtp.global.test", Assert.Single(smtp.Sent).Smtp.Host);
    }
}

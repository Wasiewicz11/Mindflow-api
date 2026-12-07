using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Mindflow.Api.Models;
using Mindflow.Api.Services.Ai;
using Mindflow.Api.Services.Email;
using Mindflow.Api.Services.Reminders;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests.Reminders;

public class EmailReminderChannelTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    public static readonly string KeyEncryptionKey = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

    private sealed class RecordingSender : IEmailSender
    {
        public List<(EmailOptions Smtp, EmailMessage Message)> Sent { get; } = [];
        public Task SendAsync(EmailOptions smtp, EmailMessage message, CancellationToken ct) { Sent.Add((smtp, message)); return Task.CompletedTask; }
    }

    private sealed class FailingSender(string? brokenHost = null) : IEmailSender
    {
        public int Calls { get; private set; }
        public List<EmailOptions> Delivered { get; } = [];
        public Task SendAsync(EmailOptions smtp, EmailMessage message, CancellationToken ct)
        {
            Calls++;
            if (brokenHost is null || smtp.Host == brokenHost) throw new TimeoutException("SMTP send timed out.");
            Delivered.Add(smtp);
            return Task.CompletedTask;
        }
    }

    private (IServiceProvider Services, RecordingSender Sender) Configured(bool smtp = true, string frontendUrl = "https://app.test")
    {
        var sender = new RecordingSender();
        return (App(sender, smtp, frontendUrl), sender);
    }

    private IServiceProvider App(IEmailSender sender, bool smtp = true, string frontendUrl = "https://app.test") =>
        factory.WithWebHostBuilder(builder =>
        {
            if (smtp)
            {
                builder.UseSetting("Email:Smtp:Host", "smtp.test");
                builder.UseSetting("Email:Smtp:From", "Mindflow <noreply@mindflow.test>");
            }
            if (!smtp)
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Email:Smtp:Host"] = "",
                    ["Email:Smtp:From"] = ""
                }));
            builder.UseSetting("Notifications:FrontendUrl", frontendUrl);
            builder.UseSetting("Ai:KeyEncryptionKey", KeyEncryptionKey);
            builder.ConfigureTestServices(services => services.AddSingleton(sender));
        }).Services;

    private static ReminderMessage MessageFor(Guid userId) => new(
        Guid.NewGuid(), userId, Guid.NewGuid(), "⏰ Lek", "Teraz · termin dziś 08:00", "dziś 08:00", DateTimeOffset.UtcNow, "https://app.test/zadania/x", "tok");

    private static async Task<bool> SendAsync(IServiceProvider services, ReminderMessage message)
    {
        using var scope = services.CreateScope();
        var channel = scope.ServiceProvider.GetServices<IReminderChannel>().Single(c => c.Name == "email");
        return await channel.SendAsync(message, CancellationToken.None);
    }

    private async Task SeedOwnServerAsync(IServiceProvider services, Guid userId, string host = "mail.own.test", string? recipient = "inbox@own.test", string? password = "s3cret", string? encrypted = null)
    {
        var protector = services.GetRequiredService<IAiKeyProtector>();
        await factory.WithDbAsync(async db =>
        {
            db.EmailSettings.Add(new EmailSettings
            {
                UserId = userId,
                Host = host,
                Port = 465,
                UseSsl = true,
                Username = "me@own.test",
                PasswordEncrypted = encrypted ?? (password is null ? null : protector.Protect(userId, password)),
                FromAddress = "me@own.test",
                Recipient = recipient,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        });
    }

    [LocalDatabaseFact]
    public async Task Sends_to_the_users_address_when_enabled()
    {
        var user = await factory.CreateUserAsync();
        var (services, sender) = Configured();

        Assert.True(await SendAsync(services, MessageFor(user.Id)));

        var (smtp, email) = Assert.Single(sender.Sent);
        Assert.Equal("smtp.test", smtp.Host);
        Assert.Equal(user.Email, email.To);
        Assert.Contains("https://app.test/przypomnienie?t=tok", email.Text);
    }

    [LocalDatabaseFact]
    public async Task Skips_when_user_turned_email_off_or_smtp_missing()
    {
        var user = await factory.CreateUserAsync();
        await factory.WithDbAsync(async db =>
        {
            db.NotificationSettings.Add(new NotificationSettings { UserId = user.Id, EmailRemindersEnabled = false, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
        var (services, sender) = Configured();
        Assert.False(await SendAsync(services, MessageFor(user.Id)));

        var other = await factory.CreateUserAsync();
        var (unconfigured, otherSender) = Configured(smtp: false);
        Assert.False(await SendAsync(unconfigured, MessageFor(other.Id)));

        Assert.Empty(sender.Sent);
        Assert.Empty(otherSender.Sent);
    }

    [LocalDatabaseFact]
    public async Task Own_server_and_recipient_win_over_the_global_server()
    {
        var user = await factory.CreateUserAsync();
        var (services, sender) = Configured(smtp: false);
        await SeedOwnServerAsync(services, user.Id);

        Assert.True(await SendAsync(services, MessageFor(user.Id)));

        var (smtp, email) = Assert.Single(sender.Sent);
        Assert.Equal(new EmailOptions("mail.own.test", 465, "me@own.test", "s3cret", "me@own.test", true, PublicHostsOnly: true), smtp);
        Assert.Equal("inbox@own.test", email.To);
    }

    [LocalDatabaseFact]
    public async Task Own_server_without_recipient_sends_to_the_account_address()
    {
        var user = await factory.CreateUserAsync();
        var (services, sender) = Configured();
        await SeedOwnServerAsync(services, user.Id, recipient: null, password: null);

        Assert.True(await SendAsync(services, MessageFor(user.Id)));

        var (smtp, email) = Assert.Single(sender.Sent);
        Assert.Equal("mail.own.test", smtp.Host);
        Assert.Null(smtp.Password);
        Assert.Equal(user.Email, email.To);
    }

    [LocalDatabaseFact]
    public async Task Undecryptable_password_falls_back_to_the_global_server()
    {
        var user = await factory.CreateUserAsync();
        var (services, sender) = Configured();
        await SeedOwnServerAsync(services, user.Id, encrypted: "v1:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");

        Assert.True(await SendAsync(services, MessageFor(user.Id)));

        var (smtp, email) = Assert.Single(sender.Sent);
        Assert.Equal("smtp.test", smtp.Host);
        Assert.Equal(user.Email, email.To);
    }

    [LocalDatabaseFact]
    public async Task Stops_sending_in_the_same_scope_after_smtp_failure()
    {
        var user = await factory.CreateUserAsync();
        var failing = new FailingSender();
        using var scope = App(failing).CreateScope();
        var channel = scope.ServiceProvider.GetServices<IReminderChannel>().Single(c => c.Name == "email");

        await Assert.ThrowsAsync<TimeoutException>(() => channel.SendAsync(MessageFor(user.Id), CancellationToken.None));
        Assert.False(await channel.SendAsync(MessageFor(user.Id), CancellationToken.None));

        Assert.Equal(1, failing.Calls);
    }

    [LocalDatabaseFact]
    public async Task Failing_own_server_does_not_block_other_users()
    {
        var owner = await factory.CreateUserAsync();
        var other = await factory.CreateUserAsync();
        var failing = new FailingSender(brokenHost: "mail.own.test");
        var services = App(failing);
        await SeedOwnServerAsync(services, owner.Id);
        using var scope = services.CreateScope();
        var channel = scope.ServiceProvider.GetServices<IReminderChannel>().Single(c => c.Name == "email");

        await Assert.ThrowsAsync<TimeoutException>(() => channel.SendAsync(MessageFor(owner.Id), CancellationToken.None));
        Assert.True(await channel.SendAsync(MessageFor(other.Id), CancellationToken.None));

        Assert.Equal("smtp.test", Assert.Single(failing.Delivered).Host);
    }

    [LocalDatabaseFact]
    public async Task Skips_when_frontend_url_is_not_absolute()
    {
        var user = await factory.CreateUserAsync();
        var (services, sender) = Configured(frontendUrl: "/relative");

        Assert.False(await SendAsync(services, MessageFor(user.Id)));
        Assert.Empty(sender.Sent);
    }
}

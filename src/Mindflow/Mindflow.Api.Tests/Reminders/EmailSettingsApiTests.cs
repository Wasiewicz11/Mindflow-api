using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services.Ai;
using Mindflow.Api.Services.Email;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests.Reminders;

public class EmailSettingsApiFactory : MindflowApiFactory
{
    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>(base.Settings)
    {
        ["Ai:KeyEncryptionKey"] = EmailReminderChannelTests.KeyEncryptionKey,
        ["Email:Smtp:Host"] = "smtp.global.test",
        ["Email:Smtp:From"] = "Mindflow <noreply@mindflow.test>"
    };
}

public class EmailSettingsApiTests(EmailSettingsApiFactory factory) : IClassFixture<EmailSettingsApiFactory>
{
    private sealed class RecordingSender : IEmailSender
    {
        public List<(EmailOptions Smtp, EmailMessage Message)> Sent { get; } = [];
        public Task SendAsync(EmailOptions smtp, EmailMessage message, CancellationToken ct) { Sent.Add((smtp, message)); return Task.CompletedTask; }
    }

    private static object Body(string? password = "s3cret", string? recipient = "inbox@own.test", string host = "mail.own.test", int port = 465, string from = "me@own.test") => new
    {
        host, port, useSsl = true, username = "me@own.test", password, from, recipient
    };

    private static HttpClient ClientFor(WebApplicationFactory<Program> app, Guid userId)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", MindflowApiFactory.CreateUserJwt(userId));
        return client;
    }

    private WebApplicationFactory<Program> WithoutGlobalSmtp(Action<IWebHostBuilder>? configure = null) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:Smtp:Host"] = "",
                ["Email:Smtp:From"] = ""
            }));
            configure?.Invoke(builder);
        });

    [LocalDatabaseFact]
    public async Task Without_own_server_returns_empty_fields_and_the_account_address()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);

        var settings = await client.GetFromJsonAsync<EmailSettingsResponse>("/notifications/email", MindflowApiFactory.Json);

        Assert.Equal(new EmailSettingsResponse(false, null, null, null, null, false, null, null, user.Email, true), settings);
    }

    [LocalDatabaseFact]
    public async Task Saves_own_server_and_keeps_the_password_encrypted()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);

        var response = await client.PutAsJsonAsync("/notifications/email", Body());

        response.EnsureSuccessStatusCode();
        var settings = await response.Content.ReadFromJsonAsync<EmailSettingsResponse>(MindflowApiFactory.Json);
        Assert.Equal(new EmailSettingsResponse(true, "mail.own.test", 465, true, "me@own.test", true, "me@own.test", "inbox@own.test", "inbox@own.test", true), settings);
        var stored = await factory.WithDbAsync(db => db.EmailSettings.AsNoTracking().SingleAsync(s => s.UserId == user.Id));
        Assert.NotNull(stored.PasswordEncrypted);
        Assert.DoesNotContain("s3cret", stored.PasswordEncrypted);
        Assert.Equal("s3cret", factory.Services.GetRequiredService<IAiKeyProtector>().Unprotect(user.Id, stored.PasswordEncrypted));
    }

    [LocalDatabaseFact]
    public async Task Json_uses_the_documented_field_names()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        await client.PutAsJsonAsync("/notifications/email", Body(recipient: null));

        var json = JsonDocument.Parse(await client.GetStringAsync("/notifications/email")).RootElement;

        Assert.Equal(
            ["ownServer", "host", "port", "useSsl", "username", "hasPassword", "from", "recipient", "effectiveRecipient", "serverFallback", "gmailAvailable", "gmailAddress"],
            json.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("recipient").ValueKind);
        Assert.Equal(user.Email, json.GetProperty("effectiveRecipient").GetString());
    }

    [LocalDatabaseFact]
    public async Task Null_password_keeps_the_current_one_and_empty_removes_it()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        await client.PutAsJsonAsync("/notifications/email", Body());
        var original = await factory.WithDbAsync(db => db.EmailSettings.AsNoTracking().Where(s => s.UserId == user.Id).Select(s => s.PasswordEncrypted).SingleAsync());

        var kept = await (await client.PutAsJsonAsync("/notifications/email", Body(password: null, host: "smtp.changed.test")))
            .Content.ReadFromJsonAsync<EmailSettingsResponse>(MindflowApiFactory.Json);
        Assert.True(kept!.HasPassword);
        Assert.Equal("smtp.changed.test", kept.Host);
        Assert.Equal(original, await factory.WithDbAsync(db => db.EmailSettings.AsNoTracking().Where(s => s.UserId == user.Id).Select(s => s.PasswordEncrypted).SingleAsync()));

        var removed = await (await client.PutAsJsonAsync("/notifications/email", Body(password: "")))
            .Content.ReadFromJsonAsync<EmailSettingsResponse>(MindflowApiFactory.Json);
        Assert.False(removed!.HasPassword);
        Assert.Null(await factory.WithDbAsync(db => db.EmailSettings.AsNoTracking().Where(s => s.UserId == user.Id).Select(s => s.PasswordEncrypted).SingleAsync()));
    }

    [LocalDatabaseFact]
    public async Task Rejects_invalid_settings()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);

        object[] bodies =
        [
            Body(host: ""),
            Body(host: "smtp bad host"),
            Body(port: 0),
            Body(port: 65536),
            Body(from: "nope"),
            Body(from: ""),
            Body(recipient: "also-bad"),
            new { host = new string('a', 256), port = 25, useSsl = false, from = "me@own.test" }
        ];
        foreach (var body in bodies)
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/notifications/email", body)).StatusCode);

        Assert.False(await factory.WithDbAsync(db => db.EmailSettings.AnyAsync(s => s.UserId == user.Id)));
    }

    [LocalDatabaseFact]
    public async Task Accepts_a_named_sender_address()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);

        var response = await client.PutAsJsonAsync("/notifications/email", Body(from: "Mindflow <me@own.test>"));

        Assert.Equal("Mindflow <me@own.test>", (await response.Content.ReadFromJsonAsync<EmailSettingsResponse>(MindflowApiFactory.Json))!.From);
    }

    [LocalDatabaseFact]
    public async Task Password_without_encryption_key_is_service_unavailable()
    {
        var user = await factory.CreateUserAsync();
        var app = factory.WithWebHostBuilder(builder => builder.UseSetting("Ai:KeyEncryptionKey", ""));
        using var client = ClientFor(app, user.Id);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PutAsJsonAsync("/notifications/email", Body())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/notifications/email", Body(password: null))).StatusCode);
    }

    [LocalDatabaseFact]
    public async Task Delete_removes_own_server()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        await client.PutAsJsonAsync("/notifications/email", Body());

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/notifications/email")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/notifications/email")).StatusCode);

        var settings = await client.GetFromJsonAsync<EmailSettingsResponse>("/notifications/email", MindflowApiFactory.Json);
        Assert.False(settings!.OwnServer);
    }

    [LocalDatabaseFact]
    public async Task Email_counts_as_configured_with_own_server_only()
    {
        var user = await factory.CreateUserAsync();
        using var client = ClientFor(WithoutGlobalSmtp(), user.Id);

        var before = await client.GetFromJsonAsync<NotificationSettingsResponse>("/notifications/settings", MindflowApiFactory.Json);
        Assert.False(before!.EmailConfigured);
        var email = await (await client.PutAsJsonAsync("/notifications/email", Body())).Content.ReadFromJsonAsync<EmailSettingsResponse>(MindflowApiFactory.Json);
        Assert.False(email!.ServerFallback);

        var after = await client.GetFromJsonAsync<NotificationSettingsResponse>("/notifications/settings", MindflowApiFactory.Json);
        Assert.True(after!.EmailConfigured);
    }

    [LocalDatabaseFact]
    public async Task Test_message_goes_to_the_effective_recipient_through_the_effective_server()
    {
        var user = await factory.CreateUserAsync();
        var sender = new RecordingSender();
        var app = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender>(sender)));
        using var client = ClientFor(app, user.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/notifications/email/test", null)).StatusCode);
        await client.PutAsJsonAsync("/notifications/email", Body());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/notifications/email/test", null)).StatusCode);

        Assert.Equal(
            [("smtp.global.test", user.Email), ("mail.own.test", "inbox@own.test")],
            sender.Sent.Select(s => (s.Smtp.Host, s.Message.To)).ToArray());
        Assert.Equal("s3cret", sender.Sent[1].Smtp.Password);
    }

    [LocalDatabaseFact]
    public async Task Test_reports_smtp_errors_and_missing_server_as_bad_request()
    {
        var user = await factory.CreateUserAsync();
        using var client = ClientFor(WithoutGlobalSmtp(), user.Id);

        var missing = await client.PostAsync("/notifications/email/test", null);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()));

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        await client.PutAsJsonAsync("/notifications/email", new { host = "127.0.0.1", port, useSsl = false, from = "me@own.test" });

        var refused = await client.PostAsync("/notifications/email/test", null);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("publiczny", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        using var local = ClientFor(WithoutGlobalSmtp().WithWebHostBuilder(builder => builder.UseSetting("Email:AllowPrivateUserHosts", "true")), user.Id);
        var failed = await local.PostAsync("/notifications/email/test", null);
        Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
        Assert.DoesNotContain("publiczny", (await failed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [LocalDatabaseFact]
    public async Task Test_message_is_limited_per_user()
    {
        var user = await factory.CreateUserAsync();
        var app = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender>(new RecordingSender())));
        using var client = ClientFor(app, user.Id);

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/notifications/email/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsync("/notifications/email/test", null)).StatusCode);
    }
}

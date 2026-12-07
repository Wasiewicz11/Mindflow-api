using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Services.Email;

namespace Mindflow.Api.Services.Reminders;

public class EmailReminderChannel(
    MindflowDbContext db,
    IEmailDelivery delivery,
    IEmailSettingsResolver resolver,
    IConfiguration configuration,
    ILogger<EmailReminderChannel> logger) : IReminderChannel
{
    private readonly HashSet<EmailOptions> unavailableServers = [];

    public string Name => "email";

    public async Task<bool> SendAsync(ReminderMessage message, CancellationToken ct)
    {
        var frontendUrl = ReminderLinks.FrontendUrl(configuration);
        if (!Uri.TryCreate(frontendUrl, UriKind.Absolute, out var frontend) || (frontend.Scheme != Uri.UriSchemeHttp && frontend.Scheme != Uri.UriSchemeHttps))
            return false;

        var enabled = await db.NotificationSettings.AsNoTracking()
            .Where(settings => settings.UserId == message.UserId)
            .Select(settings => (bool?)settings.EmailRemindersEnabled)
            .SingleOrDefaultAsync(ct) ?? true;
        if (!enabled) return false;

        var target = await resolver.ResolveAsync(message.UserId, ct);
        if (target is null || target is SmtpEmailTarget { Smtp: var server } && unavailableServers.Contains(server)) return false;

        try
        {
            await delivery.SendAsync(
                target,
                ReminderEmail.Build(message, ReminderLinks.ActionPageUrl(configuration, message.ActionToken), target.Recipient, $"{frontendUrl}/ustawienia"),
                ct);
        }
        catch (Exception exception) when (target is SmtpEmailTarget smtpTarget
                                          && exception is TimeoutException or SmtpCommandException or SmtpProtocolException or ServiceNotConnectedException or SocketException or IOException)
        {
            unavailableServers.Add(smtpTarget.Smtp);
            throw;
        }
        catch (GmailAuthorizationExpiredException)
        {
            logger.LogWarning("Gmail connection of user {UserId} expired; reminder e-mail for task {TaskId} was not sent.", message.UserId, message.TaskId);
            return false;
        }

        return true;
    }
}

namespace Mindflow.Api.Services.Email;

/// <summary>Sends a message through the provider of the resolved target.</summary>
public interface IEmailDelivery
{
    Task SendAsync(EmailTarget target, EmailMessage message, CancellationToken ct);
}

public class EmailDelivery(IEmailSender smtp, IGmailClient gmail) : IEmailDelivery
{
    public Task SendAsync(EmailTarget target, EmailMessage message, CancellationToken ct) => target switch
    {
        SmtpEmailTarget smtpTarget => smtp.SendAsync(smtpTarget.Smtp, message, ct),
        GmailEmailTarget gmailTarget => gmail.SendAsync(gmailTarget.RefreshToken, message.ToMime(gmailTarget.Address), ct),
        _ => throw new ArgumentOutOfRangeException(nameof(target), target.GetType().Name, "Unsupported e-mail target.")
    };
}

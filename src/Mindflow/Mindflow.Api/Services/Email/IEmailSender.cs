namespace Mindflow.Api.Services.Email;

public record EmailMessage(string To, string Subject, string Html, string Text);

public interface IEmailSender
{
    Task SendAsync(EmailOptions smtp, EmailMessage message, CancellationToken ct);
}

using MimeKit;

namespace Mindflow.Api.Services.Email;

public record EmailMessage(string To, string Subject, string Html, string Text)
{
    public MimeMessage ToMime(string from)
    {
        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(from));
        mime.To.Add(MailboxAddress.Parse(To));
        mime.Subject = Subject;
        mime.Body = new BodyBuilder { HtmlBody = Html, TextBody = Text }.ToMessageBody();
        return mime;
    }
}

public interface IEmailSender
{
    Task SendAsync(EmailOptions smtp, EmailMessage message, CancellationToken ct);
}

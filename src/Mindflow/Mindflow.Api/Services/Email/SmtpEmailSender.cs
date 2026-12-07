using System.Net.Sockets;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Mindflow.Api.Services.Email;

public class SmtpEmailSender(TimeSpan? sendTimeout = null) : IEmailSender
{
    private readonly TimeSpan totalTimeout = sendTimeout ?? TimeSpan.FromSeconds(30);

    public async Task SendAsync(EmailOptions options, EmailMessage message, CancellationToken ct)
    {
        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(options.From));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        mime.Body = new BodyBuilder { HtmlBody = message.Html, TextBody = message.Text }.ToMessageBody();

        using var client = new SmtpClient { Timeout = 10_000 };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(totalTimeout);
        var security = !options.UseSsl
            ? SecureSocketOptions.None
            : options.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        try
        {
            if (options.PublicHostsOnly)
            {
                var address = await SmtpHostGuard.ResolvePublicAsync(options.Host, timeout.Token);
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(address, options.Port, timeout.Token);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
                await client.ConnectAsync(socket, options.Host, options.Port, security, timeout.Token);
            }
            else
            {
                await client.ConnectAsync(options.Host, options.Port, security, timeout.Token);
            }
            if (!string.IsNullOrWhiteSpace(options.User))
                await client.AuthenticateAsync(options.User, options.Password ?? "", timeout.Token);
            await client.SendAsync(mime, timeout.Token);
            await client.DisconnectAsync(true, timeout.Token);
        }
        catch (OperationCanceledException exception) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("SMTP send timed out.", exception);
        }
    }
}

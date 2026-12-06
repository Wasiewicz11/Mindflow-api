using System.Net;
using System.Net.Sockets;
using Mindflow.Api.Services.Email;

namespace Mindflow.Api.Tests.Reminders;

public class SmtpEmailSenderTests
{
    [Fact]
    public async Task Unresponsive_server_surfaces_as_timeout_exception()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var smtp = new EmailOptions("127.0.0.1", port, null, null, "Mindflow <noreply@mindflow.test>", false);
        var sender = new SmtpEmailSender(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAsync<TimeoutException>(() =>
            sender.SendAsync(smtp, new EmailMessage("a@b.pl", "s", "<p>h</p>", "t"), CancellationToken.None));
    }

    [Fact]
    public async Task Caller_cancellation_still_propagates_as_cancellation()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var smtp = new EmailOptions("127.0.0.1", port, null, null, "Mindflow <noreply@mindflow.test>", false);
        var sender = new SmtpEmailSender();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.SendAsync(smtp, new EmailMessage("a@b.pl", "s", "<p>h</p>", "t"), cts.Token));
    }
}

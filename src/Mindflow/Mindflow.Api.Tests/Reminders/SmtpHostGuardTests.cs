using System.Net;
using System.Net.Sockets;
using Mindflow.Api.Services.Email;

namespace Mindflow.Api.Tests.Reminders;

public class SmtpHostGuardTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("172.18.0.2")]
    [InlineData("192.168.1.10")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    [InlineData("fd00::1")]
    [InlineData("fe80::1")]
    [InlineData("::ffff:10.0.0.1")]
    public void Refuses_non_public_addresses(string address) =>
        Assert.False(SmtpHostGuard.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("142.250.27.108")]
    [InlineData("2a00:1450:4001:82b::201a")]
    public void Accepts_public_addresses(string address) =>
        Assert.True(SmtpHostGuard.IsPublic(IPAddress.Parse(address)));

    [Theory]
    [InlineData("localhost")]
    [InlineData("10.1.2.3")]
    public async Task Resolution_of_internal_host_is_refused(string host) =>
        await Assert.ThrowsAsync<SmtpHostNotAllowedException>(() => SmtpHostGuard.ResolvePublicAsync(host, CancellationToken.None));

    [Fact]
    public async Task Public_only_sender_never_connects_to_loopback()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var smtp = new EmailOptions("127.0.0.1", port, null, null, "Mindflow <noreply@mindflow.test>", false, PublicHostsOnly: true);

        await Assert.ThrowsAsync<SmtpHostNotAllowedException>(() =>
            new SmtpEmailSender(TimeSpan.FromSeconds(2)).SendAsync(smtp, new EmailMessage("a@b.pl", "s", "<p>h</p>", "t"), CancellationToken.None));
        Assert.False(listener.Pending());
    }
}

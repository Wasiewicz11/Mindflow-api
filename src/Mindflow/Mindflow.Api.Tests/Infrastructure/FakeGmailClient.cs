using MimeKit;
using Mindflow.Api.Services.Email;

namespace Mindflow.Api.Tests.Infrastructure;

public sealed class FakeGmailClient : IGmailClient
{
    public GmailAuthorization Authorization { get; set; } = new("me@gmail.test", "refresh-token-1", true);
    public List<string> Codes { get; } = [];
    public List<string> Revoked { get; } = [];
    public List<(string RefreshToken, MimeMessage Message)> Sent { get; } = [];
    public Exception? SendFailure { get; set; }

    public string BuildConsentUrl(string state) => $"https://consent.test/?state={state}";

    public Task<GmailAuthorization> ExchangeCodeAsync(string code, CancellationToken ct)
    {
        Codes.Add(code);
        return Task.FromResult(Authorization);
    }

    public Task RevokeAsync(string refreshToken, CancellationToken ct)
    {
        Revoked.Add(refreshToken);
        return Task.CompletedTask;
    }

    public Task SendAsync(string refreshToken, MimeMessage message, CancellationToken ct)
    {
        if (SendFailure is not null) throw SendFailure;
        Sent.Add((refreshToken, message));
        return Task.CompletedTask;
    }
}

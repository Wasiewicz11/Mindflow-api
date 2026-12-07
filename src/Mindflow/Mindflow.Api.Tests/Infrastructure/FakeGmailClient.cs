using Mindflow.Api.Services.Email;

namespace Mindflow.Api.Tests.Infrastructure;

public sealed class FakeGmailClient : IGmailClient
{
    public GmailAuthorization Authorization { get; set; } = new("me@gmail.test", "refresh-token-1", true);
    public List<string> Codes { get; } = [];
    public List<string> Revoked { get; } = [];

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
}

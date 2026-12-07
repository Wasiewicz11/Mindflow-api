namespace Mindflow.Api.Services.Email;

public record GmailAuthorization(string Email, string? RefreshToken, bool CanSend);

/// <summary>All direct interaction with Google OAuth and the Gmail API lives behind this interface.</summary>
public interface IGmailClient
{
    string BuildConsentUrl(string state);

    Task<GmailAuthorization> ExchangeCodeAsync(string code, CancellationToken ct);

    Task RevokeAsync(string refreshToken, CancellationToken ct);
}

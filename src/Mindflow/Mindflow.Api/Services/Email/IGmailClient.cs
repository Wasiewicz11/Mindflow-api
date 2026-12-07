using MimeKit;

namespace Mindflow.Api.Services.Email;

public record GmailAuthorization(string Email, string? RefreshToken, bool CanSend);

/// <summary>The stored Google refresh token was revoked or expired; the user has to connect again.</summary>
public class GmailAuthorizationExpiredException() : Exception("Gmail authorization expired or was revoked.");

/// <summary>All direct interaction with Google OAuth and the Gmail API lives behind this interface.</summary>
public interface IGmailClient
{
    string BuildConsentUrl(string state);

    Task<GmailAuthorization> ExchangeCodeAsync(string code, CancellationToken ct);

    Task RevokeAsync(string refreshToken, CancellationToken ct);

    Task SendAsync(string refreshToken, MimeMessage message, CancellationToken ct);
}

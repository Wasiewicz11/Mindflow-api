using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Models;
using Mindflow.Api.Services.Ai;

namespace Mindflow.Api.Services.Email;

/// <summary>Where one user's e-mail goes and which provider sends it.</summary>
public abstract record EmailTarget(string Recipient);

public sealed record SmtpEmailTarget(EmailOptions Smtp, string Recipient, bool OwnServer) : EmailTarget(Recipient);

public sealed record GmailEmailTarget(string Address, string RefreshToken, string Recipient) : EmailTarget(Recipient)
{
    public override string ToString() => $"GmailEmailTarget {{ Address = {Address}, Recipient = {Recipient} }}";
}

/// <summary>Picks the provider and recipient for a user's e-mails: Gmail connection first, then own SMTP, then the global server.</summary>
public interface IEmailSettingsResolver
{
    bool ServerConfigured { get; }
    Task<bool> IsConfiguredAsync(Guid userId, CancellationToken ct);
    Task<EmailTarget?> ResolveAsync(Guid userId, CancellationToken ct);
}

public class EmailSettingsResolver(
    MindflowDbContext db,
    IAiKeyProtector protector,
    IConfiguration configuration,
    ILogger<EmailSettingsResolver> logger) : IEmailSettingsResolver
{
    public bool ServerConfigured => EmailOptions.IsConfigured(configuration);

    public async Task<bool> IsConfiguredAsync(Guid userId, CancellationToken ct) =>
        ServerConfigured
        || await db.EmailSettings.AnyAsync(settings => settings.UserId == userId, ct)
        || (GmailOptions.IsAvailable(configuration) && await db.GmailConnections.AnyAsync(connection => connection.UserId == userId, ct));

    public async Task<EmailTarget?> ResolveAsync(Guid userId, CancellationToken ct)
    {
        var own = await db.EmailSettings.AsNoTracking().SingleOrDefaultAsync(settings => settings.UserId == userId, ct);
        if (await GmailTargetAsync(userId, own?.Recipient, ct) is { } gmail) return gmail;

        if (own is not null && ToOptions(own) is { } ownSmtp)
        {
            var recipient = own.Recipient ?? await AccountEmailAsync(userId, ct);
            return string.IsNullOrWhiteSpace(recipient) ? null : new SmtpEmailTarget(ownSmtp, recipient, true);
        }

        if (EmailOptions.FromConfiguration(configuration) is not { } server) return null;
        var email = await AccountEmailAsync(userId, ct);
        return string.IsNullOrWhiteSpace(email) ? null : new SmtpEmailTarget(server, email, false);
    }

    private async Task<GmailEmailTarget?> GmailTargetAsync(Guid userId, string? recipient, CancellationToken ct)
    {
        if (!GmailOptions.IsAvailable(configuration)) return null;
        var connection = await db.GmailConnections.AsNoTracking().SingleOrDefaultAsync(c => c.UserId == userId, ct);
        if (connection is null) return null;
        if (!protector.IsConfigured)
        {
            logger.LogWarning("Gmail token of user {UserId} cannot be decrypted without Ai:KeyEncryptionKey; using SMTP.", userId);
            return null;
        }

        string refreshToken;
        try
        {
            refreshToken = protector.Unprotect(userId, connection.RefreshTokenEncrypted);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            logger.LogWarning(exception, "Gmail token of user {UserId} cannot be decrypted; using SMTP.", userId);
            return null;
        }

        recipient ??= await AccountEmailAsync(userId, ct);
        return string.IsNullOrWhiteSpace(recipient) ? null : new GmailEmailTarget(connection.Email, refreshToken, recipient);
    }

    private Task<string?> AccountEmailAsync(Guid userId, CancellationToken ct) =>
        db.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => (string?)user.Email)
            .SingleOrDefaultAsync(ct);

    private EmailOptions? ToOptions(EmailSettings settings)
    {
        string? password = null;
        if (settings.PasswordEncrypted is { } encrypted)
        {
            if (!protector.IsConfigured)
            {
                logger.LogWarning("SMTP password of user {UserId} cannot be decrypted without Ai:KeyEncryptionKey; using the global server.", settings.UserId);
                return null;
            }

            try
            {
                password = protector.Unprotect(settings.UserId, encrypted);
            }
            catch (Exception exception) when (exception is CryptographicException or FormatException)
            {
                logger.LogWarning(exception, "SMTP password of user {UserId} cannot be decrypted; using the global server.", settings.UserId);
                return null;
            }
        }

        return new EmailOptions(settings.Host, settings.Port, settings.Username, password, settings.FromAddress, settings.UseSsl,
            PublicHostsOnly: !configuration.GetValue<bool>("Email:AllowPrivateUserHosts"));
    }
}

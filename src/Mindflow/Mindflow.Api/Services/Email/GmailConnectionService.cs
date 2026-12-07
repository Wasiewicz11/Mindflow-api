using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Exceptions;
using Mindflow.Api.Models;
using Mindflow.Api.Services.Ai;
using Mindflow.Api.Services.GoogleCalendar;

namespace Mindflow.Api.Services.Email;

/// <summary>Connects and disconnects the Google account used to send a user's reminder e-mails.</summary>
public interface IGmailConnectionService
{
    string BeginConnect(Guid userId);
    Task<bool> CompleteConnectAsync(Guid userId, string code, CancellationToken ct);
    Task DisconnectAsync(Guid userId, CancellationToken ct);
}

public class GmailConnectionService(
    MindflowDbContext db,
    IGmailClient client,
    IOAuthStateProtector stateProtector,
    IAiKeyProtector protector,
    IConfiguration configuration,
    ILogger<GmailConnectionService> logger) : IGmailConnectionService
{
    public string BeginConnect(Guid userId)
    {
        if (!GmailOptions.IsAvailable(configuration))
            throw new ServiceUnavailableException("Połączenie z Google nie jest skonfigurowane na serwerze.");
        if (!protector.IsConfigured)
            throw new ServiceUnavailableException("Serwer nie ma skonfigurowanego szyfrowania haseł (Ai:KeyEncryptionKey).");

        return client.BuildConsentUrl(stateProtector.Create(userId));
    }

    public async Task<bool> CompleteConnectAsync(Guid userId, string code, CancellationToken ct)
    {
        if (!GmailOptions.IsAvailable(configuration) || !protector.IsConfigured)
        {
            logger.LogWarning("Gmail callback for user {UserId} arrived while Gmail or Ai:KeyEncryptionKey is not configured.", userId);
            return false;
        }

        var authorization = await client.ExchangeCodeAsync(code, ct);
        if (string.IsNullOrWhiteSpace(authorization.RefreshToken))
        {
            logger.LogWarning("Google did not return a refresh token for the Gmail connection of user {UserId}.", userId);
            return false;
        }
        if (!authorization.CanSend)
        {
            logger.LogWarning("User {UserId} did not grant the gmail.send scope.", userId);
            return false;
        }

        var now = DateTimeOffset.UtcNow;
        var connection = await db.GmailConnections.SingleOrDefaultAsync(c => c.UserId == userId, ct);
        if (connection is null)
        {
            connection = new GmailConnection { UserId = userId, Email = authorization.Email, RefreshTokenEncrypted = "" };
            db.GmailConnections.Add(connection);
        }

        connection.Email = authorization.Email;
        connection.RefreshTokenEncrypted = protector.Protect(userId, authorization.RefreshToken);
        connection.ConnectedAt = now;
        connection.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task DisconnectAsync(Guid userId, CancellationToken ct)
    {
        var connection = await db.GmailConnections.AsNoTracking().SingleOrDefaultAsync(c => c.UserId == userId, ct);
        if (connection is null) return;

        await RevokeSafelyAsync(connection, ct);
        await db.GmailConnections.Where(c => c.UserId == userId).ExecuteDeleteAsync(ct);
    }

    private async Task RevokeSafelyAsync(GmailConnection connection, CancellationToken ct)
    {
        var calendarAccounts = await db.GoogleCalendarConnections.AsNoTracking()
            .Where(c => c.UserId == connection.UserId)
            .Select(c => c.GoogleAccountEmail)
            .ToListAsync(ct);
        if (calendarAccounts.Any(email => string.Equals(email, connection.Email, StringComparison.OrdinalIgnoreCase)))
            return;
        if (!protector.IsConfigured)
            return;

        try
        {
            await client.RevokeAsync(protector.Unprotect(connection.UserId, connection.RefreshTokenEncrypted), ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Revoking the Gmail token of user {UserId} failed.", connection.UserId);
        }
    }
}

using System.Net;
using System.Net.Sockets;
using Google;
using Google.Apis.Auth.OAuth2.Responses;
using MailKit;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Mindflow.Api.Data;
using Mindflow.Api.Exceptions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services.Ai;

namespace Mindflow.Api.Services.Email;

public interface IEmailSettingsService
{
    Task<EmailSettingsResponse> GetAsync(Guid userId, CancellationToken ct);
    Task<EmailSettingsResponse> SaveAsync(Guid userId, UpdateEmailSettingsRequest request, CancellationToken ct);
    Task DeleteAsync(Guid userId, CancellationToken ct);
    Task SendTestAsync(Guid userId, CancellationToken ct);
}

public class EmailSettingsService(
    MindflowDbContext db,
    IEmailSettingsResolver resolver,
    IEmailDelivery delivery,
    IAiKeyProtector protector,
    IConfiguration configuration,
    ILogger<EmailSettingsService> logger) : IEmailSettingsService
{
    public async Task<EmailSettingsResponse> GetAsync(Guid userId, CancellationToken ct)
    {
        var settings = await db.EmailSettings.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == userId, ct);
        return await ToResponseAsync(userId, settings, ct);
    }

    public async Task<EmailSettingsResponse> SaveAsync(Guid userId, UpdateEmailSettingsRequest request, CancellationToken ct)
    {
        var host = request.Host?.Trim() ?? "";
        if (host.Length is 0 or > 255 || Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new BadRequestException("Podaj poprawny adres serwera SMTP.");
        if (request.Port is < 1 or > 65535)
            throw new BadRequestException("Port musi być liczbą od 1 do 65535.");
        var from = ParseAddress(request.From, "Podaj poprawny adres nadawcy.")
            ?? throw new BadRequestException("Podaj poprawny adres nadawcy.");
        var recipient = ParseAddress(request.Recipient, "Podaj poprawny adres odbiorcy.");
        var username = string.IsNullOrWhiteSpace(request.Username) ? null : request.Username.Trim();
        if (!string.IsNullOrEmpty(request.Password) && !protector.IsConfigured)
            throw new ServiceUnavailableException("Serwer nie ma skonfigurowanego szyfrowania haseł (Ai:KeyEncryptionKey).");

        var settings = await db.EmailSettings.SingleOrDefaultAsync(s => s.UserId == userId, ct);
        if (settings is null)
        {
            settings = new EmailSettings { UserId = userId, Host = host, FromAddress = from };
            db.EmailSettings.Add(settings);
        }

        settings.Host = host;
        settings.Port = request.Port;
        settings.UseSsl = request.UseSsl;
        settings.Username = username;
        settings.FromAddress = from;
        settings.Recipient = recipient;
        if (request.Password is not null)
            settings.PasswordEncrypted = request.Password.Length == 0 ? null : protector.Protect(userId, request.Password);
        settings.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        return await ToResponseAsync(userId, settings, ct);
    }

    public async Task DeleteAsync(Guid userId, CancellationToken ct)
    {
        await db.EmailSettings.Where(s => s.UserId == userId).ExecuteDeleteAsync(ct);
    }

    public async Task SendTestAsync(Guid userId, CancellationToken ct)
    {
        var target = await resolver.ResolveAsync(userId, ct)
            ?? throw new BadRequestException("Brak skonfigurowanego serwera SMTP.");

        try
        {
            await delivery.SendAsync(target, TestMessage(target.Recipient), ct);
        }
        catch (Exception exception) when (exception is CommandException or ProtocolException or AuthenticationException
                                              or ServiceNotConnectedException or ServiceNotAuthenticatedException
                                              or SocketException or IOException or TimeoutException
                                              or ParseException or NotSupportedException)
        {
            throw new BadRequestException(exception.Message);
        }
        catch (GmailAuthorizationExpiredException)
        {
            throw new BadRequestException("Połączenie z Google wygasło. Połącz konto ponownie.");
        }
        catch (Exception exception) when (exception is GoogleApiException or TokenResponseException or HttpRequestException)
        {
            logger.LogWarning(exception, "Gmail test message of user {UserId} failed.", userId);
            throw new BadRequestException("Nie udało się wysłać wiadomości przez Gmail.");
        }
    }

    private async Task<EmailSettingsResponse> ToResponseAsync(Guid userId, EmailSettings? settings, CancellationToken ct)
    {
        var accountEmail = await db.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => (string?)user.Email)
            .SingleOrDefaultAsync(ct);
        var gmailAvailable = GmailOptions.IsAvailable(configuration);
        var gmailAddress = await db.GmailConnections.AsNoTracking()
            .Where(connection => connection.UserId == userId)
            .Select(connection => connection.Email)
            .SingleOrDefaultAsync(ct);

        return settings is null
            ? new EmailSettingsResponse(false, null, null, null, null, false, null, null, accountEmail, resolver.ServerConfigured, gmailAvailable, gmailAddress)
            : new EmailSettingsResponse(
                true,
                settings.Host,
                settings.Port,
                settings.UseSsl,
                settings.Username,
                settings.PasswordEncrypted is not null,
                settings.FromAddress,
                settings.Recipient,
                settings.Recipient ?? accountEmail,
                resolver.ServerConfigured,
                gmailAvailable,
                gmailAddress);
    }

    private static string? ParseAddress(string? value, string error)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length > 320 || !MailboxAddress.TryParse(trimmed, out var mailbox) || !HasDomain(mailbox.Address))
            throw new BadRequestException(error);
        return trimmed;
    }

    private static bool HasDomain(string address)
    {
        var at = address.IndexOf('@');
        return at > 0 && at < address.Length - 1 && address.IndexOf('@', at + 1) < 0;
    }

    private static EmailMessage TestMessage(string to)
    {
        const string text = "To jest wiadomość testowa z Mindflow. Przypomnienia e-mail będą przychodzić na ten adres.";
        var html = $"""
            <!doctype html>
            <html lang="pl"><body style="margin:0;padding:24px;background:#f4f4f5;font-family:-apple-system,Segoe UI,Roboto,Arial,sans-serif;color:#111">
            <p style="font-size:16px">{WebUtility.HtmlEncode(text)}</p>
            </body></html>
            """;
        return new EmailMessage(to, "Mindflow: test poczty", html, text);
    }
}

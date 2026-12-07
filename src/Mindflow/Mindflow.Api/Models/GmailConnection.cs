using System.ComponentModel.DataAnnotations;

namespace Mindflow.Api.Models;

/// <summary>Google account a user connected for sending reminder e-mails through Gmail.</summary>
public class GmailConnection
{
    public Guid UserId { get; set; }

    [MaxLength(320)]
    public required string Email { get; set; }

    public required string RefreshTokenEncrypted { get; set; }

    public DateTimeOffset ConnectedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

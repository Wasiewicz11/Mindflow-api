using System.ComponentModel.DataAnnotations;

namespace Mindflow.Api.Models;

/// <summary>User's own SMTP server for reminder e-mails.</summary>
public class EmailSettings
{
    public Guid UserId { get; set; }

    [MaxLength(255)]
    public required string Host { get; set; }

    public int Port { get; set; }
    public bool UseSsl { get; set; }

    [MaxLength(255)]
    public string? Username { get; set; }

    public string? PasswordEncrypted { get; set; }

    [MaxLength(320)]
    public required string FromAddress { get; set; }

    /// <summary>Null means the account e-mail.</summary>
    [MaxLength(320)]
    public string? Recipient { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

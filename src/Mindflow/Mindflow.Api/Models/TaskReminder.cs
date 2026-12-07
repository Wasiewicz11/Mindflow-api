using Mindflow.Api.Models.Enums;

namespace Mindflow.Api.Models;

/// <summary>Reminder set by the user for a specific moment, sent once through the chosen channels.</summary>
public class TaskReminder
{
    public Guid Id { get; set; }
    public Guid TaskId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset RemindAt { get; set; }
    public ReminderChannels Channels { get; set; }
    /// <summary>Set when the reminder was sent or skipped.</summary>
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

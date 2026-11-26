using System.ComponentModel.DataAnnotations;
using Mindflow.Api.Models.Enums;

namespace Mindflow.Api.Models;

/// <summary>A progress note on a project or a task, or a project status change; belongs to exactly one of them.</summary>
public class ProgressEntry
{
    public Guid Id { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? TaskId { get; set; }
    public ProgressEntryKind Kind { get; set; }
    public string Content { get; set; } = "";
    /// <summary>Name of the new status at the time of the change; null means the status was cleared.</summary>
    [MaxLength(40)]
    public string? StatusName { get; set; }
    [MaxLength(7)]
    public string? StatusColor { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

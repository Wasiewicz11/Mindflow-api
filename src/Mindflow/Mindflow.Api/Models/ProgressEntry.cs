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
    /// <summary>The new project status of a status entry; null means it was cleared.</summary>
    public ProjectStatus? Status { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

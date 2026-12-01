using System.ComponentModel.DataAnnotations;

namespace Mindflow.Api.Models;

/// <summary>A named set of task statuses owned by a user; each status maps to a built-in category.</summary>
public class TaskStatusTemplate
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    [MaxLength(40)]
    public required string Name { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<TaskStatusOption> Statuses { get; set; } = [];
}

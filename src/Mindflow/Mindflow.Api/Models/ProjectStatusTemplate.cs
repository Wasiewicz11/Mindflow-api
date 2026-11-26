using System.ComponentModel.DataAnnotations;

namespace Mindflow.Api.Models;

/// <summary>A named set of project statuses owned by a user; every user has exactly one default template.</summary>
public class ProjectStatusTemplate
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    [MaxLength(40)]
    public required string Name { get; set; }
    public bool IsDefault { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<ProjectStatusOption> Statuses { get; set; } = [];
}

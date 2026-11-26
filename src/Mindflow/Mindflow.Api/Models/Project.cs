using System.ComponentModel.DataAnnotations;
using Mindflow.Api.Models.Enums;

namespace Mindflow.Api.Models;

public class Project
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    [MaxLength(40)]
    public required string Name { get; set; }
    [MaxLength(7)]
    public required string Color { get; set; }
    public Guid? SpaceId { get; set; }
    public ProjectStatus? Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

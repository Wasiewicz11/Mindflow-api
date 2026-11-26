using System.ComponentModel.DataAnnotations;

namespace Mindflow.Api.Models;

public class ProjectStatusOption
{
    public Guid Id { get; set; }
    public Guid TemplateId { get; set; }
    [MaxLength(40)]
    public required string Name { get; set; }
    [MaxLength(7)]
    public required string Color { get; set; }
    public int SortOrder { get; set; }
}

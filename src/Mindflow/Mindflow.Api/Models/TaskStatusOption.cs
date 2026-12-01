using System.ComponentModel.DataAnnotations;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Models;

public class TaskStatusOption
{
    public Guid Id { get; set; }
    public Guid TemplateId { get; set; }
    [MaxLength(40)]
    public required string Name { get; set; }
    [MaxLength(7)]
    public required string Color { get; set; }
    public int SortOrder { get; set; }
    public TaskStatus Category { get; set; }
}

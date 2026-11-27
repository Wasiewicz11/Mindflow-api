using System.ComponentModel.DataAnnotations;
using Mindflow.Api.Models.Enums;

namespace Mindflow.Api.Models;

/// <summary>One agent command: the proposed plan and, once applied, the results needed to undo it.</summary>
public class AiAgentRun
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public AiAgentRunStatus Status { get; set; }
    public AiAgentInputKind InputKind { get; set; }
    [MaxLength(5000)]
    public string Command { get; set; } = "";
    [MaxLength(2000)]
    public string Summary { get; set; } = "";
    public AiProvider Provider { get; set; }
    [MaxLength(100)]
    public string Model { get; set; } = "";
    public string PlanJson { get; set; } = "{}";
    public string? ResultsJson { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }
    public DateTimeOffset? UndoneAt { get; set; }
    public Guid? PreviousRunId { get; set; }
}

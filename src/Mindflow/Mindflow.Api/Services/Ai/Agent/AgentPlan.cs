using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services.Ai.Agent;

public record AgentChange(string Field, string Label, string? Before, string? After);

/// <summary>The task fields the agent may change, as they were before and as they will be after an update.</summary>
public record AgentTaskState(DateOnly? DueDate, TimeOnly? DueTime, TaskPriority Priority, Guid? ProjectId, TaskStatus Status)
{
    public static readonly string[] FieldNames = ["dueDate", "dueTime", "priority", "projectId", "status"];

    public object? Value(string field) => field switch
    {
        "dueDate" => DueDate,
        "dueTime" => DueTime,
        "priority" => Priority,
        "projectId" => ProjectId,
        "status" => Status,
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    public IReadOnlyList<string> ChangedFields(AgentTaskState other) =>
        FieldNames.Where(field => !Equals(Value(field), other.Value(field))).ToList();
}

/// <summary>One validated action with real ids and the snapshots needed to apply and undo it.</summary>
public record AgentAction
{
    public int Id { get; init; }
    public AgentActionKind Kind { get; init; }
    public string Title { get; init; } = "";
    public Guid? TaskId { get; init; }
    public Guid? ProjectId { get; init; }
    public int? DependsOn { get; init; }
    public IReadOnlyList<AgentChange> Changes { get; init; } = [];
    public string? Content { get; init; }
    public DateOnly? DueDate { get; init; }
    public TimeOnly? DueTime { get; init; }
    public TaskPriority? Priority { get; init; }
    public decimal? EstimatedHours { get; init; }
    public IReadOnlyList<string> Subtasks { get; init; } = [];
    public IReadOnlyList<string> Fields { get; init; } = [];
    public AgentTaskState? Before { get; init; }
    public AgentTaskState? After { get; init; }
    public DateTimeOffset? StartAt { get; init; }
    public int? DurationMinutes { get; init; }
    public Guid? StatusTemplateId { get; init; }
    public Guid? StatusBefore { get; init; }
    public Guid? StatusAfter { get; init; }
}

/// <summary>One finding of an analysis about a task or a project, with names resolved on the server.</summary>
public record AgentReportItem(AgentReportKind Kind, string Title, Guid? TaskId, Guid? ProjectId, string? ProjectName, string Note);

public record AgentReport(string Headline, IReadOnlyList<AgentReportItem> Items);

/// <summary>What is stored in <c>ai_agent_runs.plan_json</c>.</summary>
public record AgentPlan(IReadOnlyList<AgentAction> Actions, IReadOnlyDictionary<string, Guid> Refs, IReadOnlyList<string>? Warnings = null, AgentReport? Report = null);

public record AgentDraft(string Transcript, string Summary, IReadOnlyList<AgentAction> Actions, IReadOnlyList<string> Warnings, AgentReport? Report = null);

/// <summary>What is stored in <c>ai_agent_runs.results_json</c>.</summary>
public record AgentRunResults(IReadOnlyList<AgentActionResult> Applied, IReadOnlyList<AgentActionResult>? Undone = null);

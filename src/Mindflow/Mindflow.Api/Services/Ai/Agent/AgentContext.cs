using Mindflow.Api.Models.Enums;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services.Ai.Agent;

public record AgentStatusOption(Guid Id, string Name);

public record AgentProject(
    string Ref,
    Guid Id,
    Guid? SpaceId,
    string Name,
    Guid StatusTemplateId,
    Guid? StatusId,
    IReadOnlyList<AgentStatusOption> Statuses,
    string? SpaceName = null,
    int Open = 0,
    int Overdue = 0,
    int Done14 = 0,
    int Minutes14 = 0,
    int? LastNoteDays = null)
{
    public string? StatusName => Statuses.FirstOrDefault(s => s.Id == StatusId)?.Name;
}

public record AgentTask(
    string Ref,
    Guid Id,
    string Title,
    Guid? ProjectId,
    TaskStatus Status,
    TaskPriority Priority,
    DateOnly? DueDate,
    TimeOnly? DueTime,
    decimal? EstimatedHours,
    int Postponed = 0,
    int AgeDays = 0,
    int IdleDays = 0,
    int? OverdueDays = null);

public record AgentBusySlot(DateOnly Date, TimeOnly? Start, TimeOnly? End, string? TaskRef);

/// <summary>The pseudonymized view of the user's data sent to the model; refs map back to ids only on the server.</summary>
public record AgentContext(
    DateOnly Today,
    TimeOnly Now,
    TimeZoneInfo Zone,
    IReadOnlyList<AgentProject> Projects,
    IReadOnlyList<AgentTask> Tasks,
    IReadOnlyList<AgentBusySlot> Busy)
{
    public AgentProject? Project(string? reference) =>
        Projects.FirstOrDefault(p => string.Equals(p.Ref, reference?.Trim(), StringComparison.OrdinalIgnoreCase));

    public AgentProject? ProjectById(Guid? id) => id is null ? null : Projects.FirstOrDefault(p => p.Id == id);

    public AgentTask? Task(string? reference) =>
        Tasks.FirstOrDefault(t => string.Equals(t.Ref, reference?.Trim(), StringComparison.OrdinalIgnoreCase));

    public IReadOnlyDictionary<string, Guid> RefMap() =>
        Projects.ToDictionary(p => p.Ref, p => p.Id).Concat(Tasks.ToDictionary(t => t.Ref, t => t.Id))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
}

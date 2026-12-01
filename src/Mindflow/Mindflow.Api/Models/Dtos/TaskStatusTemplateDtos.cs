using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Models.Dtos;

public record TaskStatusOptionRequest(Guid? Id, string? Name, string? Color, TaskStatus? Category);

public record TaskStatusTemplateRequest(string? Name, IReadOnlyList<TaskStatusOptionRequest>? Statuses);

public record TaskStatusOptionResponse(Guid Id, string Name, string Color, TaskStatus Category);

public record TaskStatusTemplateResponse(
    Guid Id,
    string Name,
    bool IsOwn,
    IReadOnlyList<TaskStatusOptionResponse> Statuses);

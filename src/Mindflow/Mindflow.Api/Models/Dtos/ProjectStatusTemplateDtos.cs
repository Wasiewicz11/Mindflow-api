namespace Mindflow.Api.Models.Dtos;

public record ProjectStatusOptionRequest(Guid? Id, string? Name, string? Color);

public record ProjectStatusTemplateRequest(string? Name, IReadOnlyList<ProjectStatusOptionRequest>? Statuses);

public record ProjectStatusOptionResponse(Guid Id, string Name, string Color);

public record ProjectStatusTemplateResponse(
    Guid Id,
    string Name,
    bool IsDefault,
    bool IsOwn,
    IReadOnlyList<ProjectStatusOptionResponse> Statuses);

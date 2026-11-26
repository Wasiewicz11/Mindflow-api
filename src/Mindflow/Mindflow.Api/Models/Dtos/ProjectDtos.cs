namespace Mindflow.Api.Models.Dtos;

public record CreateProjectRequest(string Name, string? Color, Guid? StatusTemplateId = null);

public record UpdateProjectRequest(
    string? Name,
    string? Color,
    Guid? StatusTemplateId = null,
    Guid? StatusId = null,
    bool ClearStatus = false);

public record ProjectTagRequest(string Name);

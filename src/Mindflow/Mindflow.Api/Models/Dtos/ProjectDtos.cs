using Mindflow.Api.Models.Enums;

namespace Mindflow.Api.Models.Dtos;

public record CreateProjectRequest(string Name, string? Color);

public record UpdateProjectRequest(string? Name, string? Color, ProjectStatus? Status = null, bool ClearStatus = false);

public record ProjectTagRequest(string Name);

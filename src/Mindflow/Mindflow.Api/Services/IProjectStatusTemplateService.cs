using Mindflow.Api.Models.Dtos;

namespace Mindflow.Api.Services;

public interface IProjectStatusTemplateService
{
    Task<IReadOnlyList<ProjectStatusTemplateResponse>> GetAsync(CancellationToken ct = default);
    Task<ProjectStatusTemplateResponse> CreateAsync(ProjectStatusTemplateRequest request, CancellationToken ct = default);
    Task<ProjectStatusTemplateResponse> UpdateAsync(Guid id, ProjectStatusTemplateRequest request, CancellationToken ct = default);
    Task SetDefaultAsync(Guid id, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

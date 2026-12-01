using Mindflow.Api.Models.Dtos;

namespace Mindflow.Api.Services;

public interface ITaskStatusTemplateService
{
    Task<IReadOnlyList<TaskStatusTemplateResponse>> GetAsync(CancellationToken ct = default);
    Task<TaskStatusTemplateResponse> CreateAsync(TaskStatusTemplateRequest request, CancellationToken ct = default);
    Task<TaskStatusTemplateResponse> UpdateAsync(Guid id, TaskStatusTemplateRequest request, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

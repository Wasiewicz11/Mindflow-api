using Mindflow.Api.Models.Dtos;

namespace Mindflow.Api.Services;

public interface ITaskService
{
    Task<IEnumerable<TaskListResponse>> GetAllAsync();
    Task<IEnumerable<TaskListResponse>> GetAllForProjectAsync(Guid projectId);
    Task<TaskDetailResponse?> GetByIdAsync(Guid id);
    Task<TaskDetailResponse?> CreateAsync(CreateTaskRequest request, TaskExternalReference? externalReference = null);
    Task<TaskDetailResponse?> UpdateAsync(Guid id, UpdateTaskRequest request, TaskExternalReference? externalReference = null);
    Task<CompleteTaskResponse?> CompleteAsync(Guid id, CompleteTaskRequest request);
    Task<bool> DeleteAsync(Guid id);
    Task<IEnumerable<TrashedTaskResponse>> GetTrashAsync();
    /// <summary>Null when the task is not in the trash or not reachable.</summary>
    Task<TaskDetailResponse?> RestoreAsync(Guid id);
}

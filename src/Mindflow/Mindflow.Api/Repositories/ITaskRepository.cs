using Mindflow.Api.Models;

namespace Mindflow.Api.Repositories;

public interface ITaskRepository
{
    Task<IEnumerable<TaskItem>> GetAllForUserAsync(Guid userId);
    Task<(IReadOnlyList<TaskItem> Items, int Total)> GetForUserFilteredAsync(
        Guid userId,
        TaskQueryFilter filter,
        CancellationToken ct = default);
    Task<TaskItem?> GetByIdAsync(Guid id);
    Task<TaskItem?> GetByIdReadOnlyAsync(Guid id);
    Task<Guid?> FindIdByExternalReferenceAsync(Guid userId, string source, string externalId, CancellationToken ct = default);
    Task<TaskItem?> CreateAsync(TaskItem task);
    Task<TaskItem?> UpdateAsync(TaskItem task);
    /// <summary>Moves the task and the occurrences generated from it to the trash under one timestamp.</summary>
    Task MoveToTrashAsync(TaskItem task, DateTimeOffset deletedAt);
    Task<IEnumerable<TaskItem>> GetAllForProjectAsync(Guid projectId);
    Task<IEnumerable<Guid>> GetAccessibleSpaceIdsAsync(Guid userId);
    Task<Guid?> GetSpaceIdForTaskAsync(TaskItem task);
}

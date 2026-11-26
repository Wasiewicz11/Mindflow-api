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
    /// <summary>Trashed tasks the user can reach, most recently deleted first.</summary>
    Task<IReadOnlyList<TaskItem>> GetTrashForUserAsync(Guid userId);
    Task<TaskItem?> GetTrashedByIdAsync(Guid id);
    /// <summary>
    /// Restores the task with the occurrences trashed together with it and returns those occurrences; null when its external reference is taken.
    /// Tasks whose project no longer exists come back to the inbox.
    /// </summary>
    Task<IReadOnlyList<TaskItem>?> RestoreAsync(TaskItem task);
    Task<IEnumerable<TaskItem>> GetAllForProjectAsync(Guid projectId);
    Task<IEnumerable<Guid>> GetAccessibleSpaceIdsAsync(Guid userId);
    Task<Guid?> GetSpaceIdForTaskAsync(TaskItem task);
}

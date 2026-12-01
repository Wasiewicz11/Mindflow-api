using Mindflow.Api.Models;

namespace Mindflow.Api.Repositories;

public interface IProjectRepository
{
    Task<IEnumerable<Project>> GetAllInSpaceAsync(Guid spaceId);
    Task<IReadOnlyList<Project>> GetAccessibleForUserAsync(Guid userId, CancellationToken ct = default);
    Task<(IReadOnlyList<Project> Items, int Total)> GetAccessibleForUserPagedAsync(
        Guid userId,
        int limit,
        int offset,
        Guid? spaceId = null,
        CancellationToken ct = default);
    Task<Project?> GetByIdAsync(Guid id);
    Task<Project> CreateInSpaceAsync(Project project);
    Task<Project?> UpdateAsync(Guid id, string? name, string? color);
    Task<Project?> GetInSpaceAsync(Guid id, Guid spaceId);
    /// <summary>Saves a tracked project together with the entry logging its status change.</summary>
    Task SaveAsync(Project project, ProgressEntry? statusEntry = null);
    /// <summary>Tracked tasks of the project with their status options, trashed ones included.</summary>
    Task<IReadOnlyList<TaskItem>> GetTasksWithStatusOptionsAsync(Guid projectId);
    Task<bool> DeleteInSpaceAsync(Guid id, Guid spaceId);
}

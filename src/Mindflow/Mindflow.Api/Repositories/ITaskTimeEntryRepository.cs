using Mindflow.Api.Models;

namespace Mindflow.Api.Repositories;

public record ProjectLoggedMinutes(Guid ProjectId, int Minutes);

public interface ITaskTimeEntryRepository
{
    Task<IReadOnlyList<TaskTimeEntry>> GetForUserInRangeAsync(Guid userId, DateOnly from, DateOnly to);
    Task<IReadOnlyList<TaskTimeEntry>> GetForUserTaskAsync(Guid userId, Guid taskId);
    Task<(IReadOnlyList<TaskTimeEntry> Items, int Total)> GetForUserTaskPagedAsync(
        Guid userId,
        Guid taskId,
        int limit,
        int offset,
        CancellationToken ct = default);
    Task<IReadOnlyDictionary<Guid, int>> GetDurationMinutesByTaskIdsAsync(
        Guid userId,
        IReadOnlyCollection<Guid> taskIds,
        bool includeTrashedTasks = false);
    Task<int> GetDurationMinutesForTaskAsync(Guid userId, Guid taskId);
    Task<IReadOnlyDictionary<Guid, int>> GetDurationMinutesBySubtaskAsync(Guid userId, Guid taskId);
    /// <summary>Minutes logged on every project in the space by anyone, entries without a task included; projects in creation order.</summary>
    Task<IReadOnlyList<ProjectLoggedMinutes>> GetLoggedMinutesInSpaceAsync(Guid spaceId, CancellationToken ct = default);
    Task<TaskTimeEntry?> GetByIdAsync(Guid id);
    Task<TaskTimeEntry> CreateAsync(TaskTimeEntry entry);
    Task<TaskTimeEntry> UpdateAsync(TaskTimeEntry entry);
    Task<bool> DeleteAsync(TaskTimeEntry entry);
}

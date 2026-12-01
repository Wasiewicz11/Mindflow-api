using Mindflow.Api.Models;

namespace Mindflow.Api.Repositories;

public interface ITaskStatusTemplateRepository
{
    /// <summary>A template with its statuses in display order.</summary>
    Task<TaskStatusTemplate?> GetAsync(Guid id, CancellationToken ct = default);
    /// <summary>Own templates by name, then other users' templates used by projects the user can see.</summary>
    Task<IReadOnlyList<TaskStatusTemplate>> GetVisibleAsync(Guid userId, CancellationToken ct = default);
    /// <summary>A tracked template owned by the user, with its statuses.</summary>
    Task<TaskStatusTemplate?> FindOwnAsync(Guid id, Guid userId, CancellationToken ct = default);
    /// <summary>Tracked projects that use the template.</summary>
    Task<IReadOnlyList<Project>> GetProjectsUsingAsync(Guid templateId, CancellationToken ct = default);
    /// <summary>Tracked tasks holding any of the options, trashed ones included.</summary>
    Task<IReadOnlyList<TaskItem>> GetTasksUsingOptionsAsync(IReadOnlyCollection<Guid> optionIds, CancellationToken ct = default);
    Task CreateAsync(TaskStatusTemplate template, CancellationToken ct = default);
    Task SaveAsync(CancellationToken ct = default);
    Task DeleteAsync(TaskStatusTemplate template, CancellationToken ct = default);
}

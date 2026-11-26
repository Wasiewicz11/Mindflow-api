using Mindflow.Api.Models;

namespace Mindflow.Api.Repositories;

public interface IProjectStatusTemplateRepository
{
    /// <summary>The user's default template with its statuses, created on first use.</summary>
    Task<ProjectStatusTemplate> EnsureDefaultAsync(Guid userId, CancellationToken ct = default);
    /// <summary>A template with its statuses in display order.</summary>
    Task<ProjectStatusTemplate?> GetAsync(Guid id, CancellationToken ct = default);
    /// <summary>Own templates (default first, then by name), then other users' templates used by projects the user can see.</summary>
    Task<IReadOnlyList<ProjectStatusTemplate>> GetVisibleAsync(Guid userId, CancellationToken ct = default);
    /// <summary>A tracked template owned by the user, with its statuses.</summary>
    Task<ProjectStatusTemplate?> FindOwnAsync(Guid id, Guid userId, CancellationToken ct = default);
    /// <summary>Tracked projects that use the template.</summary>
    Task<IReadOnlyList<Project>> GetProjectsUsingAsync(Guid templateId, CancellationToken ct = default);
    Task CreateAsync(ProjectStatusTemplate template, CancellationToken ct = default);
    Task SaveAsync(CancellationToken ct = default);
    Task SetDefaultAsync(ProjectStatusTemplate template, CancellationToken ct = default);
    /// <summary>Removes the template and saves the tracked project changes together with their status entries.</summary>
    Task DeleteAsync(ProjectStatusTemplate template, IEnumerable<ProgressEntry> statusEntries, CancellationToken ct = default);
}

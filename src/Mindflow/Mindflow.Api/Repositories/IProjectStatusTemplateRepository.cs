using Mindflow.Api.Models;

namespace Mindflow.Api.Repositories;

public interface IProjectStatusTemplateRepository
{
    /// <summary>The user's default template with its statuses, created on first use.</summary>
    Task<ProjectStatusTemplate> EnsureDefaultAsync(Guid userId, CancellationToken ct = default);
    /// <summary>A template with its statuses in display order.</summary>
    Task<ProjectStatusTemplate?> GetAsync(Guid id, CancellationToken ct = default);
}

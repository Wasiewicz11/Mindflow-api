using Mindflow.Api.Models.Dtos;

namespace Mindflow.Api.Services;

public interface IProjectSummaryService
{
    /// <summary>One summary per project of the space, projects in creation order.</summary>
    Task<IReadOnlyList<ProjectSummaryResponse>> GetInSpaceAsync(Guid spaceId, CancellationToken ct = default);
}

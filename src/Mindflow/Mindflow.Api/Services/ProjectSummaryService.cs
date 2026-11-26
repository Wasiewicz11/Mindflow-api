using Mindflow.Api.Exceptions;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Repositories;

namespace Mindflow.Api.Services;

public class ProjectSummaryService(
    ITaskTimeEntryRepository timeEntryRepository,
    IProgressEntryRepository entryRepository,
    ICurrentUserService currentUserService,
    IAccessService accessService) : IProjectSummaryService
{
    public async Task<IReadOnlyList<ProjectSummaryResponse>> GetInSpaceAsync(Guid spaceId, CancellationToken ct = default)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        if (!await accessService.CanAccessSpaceAsync(spaceId, userId))
            throw new ForbiddenException("Brak dostępu do tej przestrzeni.");

        var logged = await timeEntryRepository.GetLoggedMinutesInSpaceAsync(spaceId, ct);
        var latest = (await entryRepository.GetLatestNotesInSpaceAsync(spaceId, ct))
            .ToDictionary(row => row.ProjectId, row => row.Row);

        return logged
            .Select(project => new ProjectSummaryResponse(
                project.ProjectId,
                project.Minutes,
                latest.TryGetValue(project.ProjectId, out var row) ? ProgressLogService.ToResponse(row) : null))
            .ToList();
    }
}

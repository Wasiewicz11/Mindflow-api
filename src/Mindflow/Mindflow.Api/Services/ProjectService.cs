using Mindflow.Api.Exceptions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Repositories;

namespace Mindflow.Api.Services;

public class ProjectService(
    IProjectRepository projectRepository,
    ISpaceRepository spaceRepository,
    ICurrentUserService currentUserService,
    ITaskActivityService taskActivityService) : IProjectService
{
    public async Task<IEnumerable<Project>> GetAllInSpaceForCurrentUserAsync(Guid spaceId)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await EnsureUserCanAccessSpaceAsync(spaceId, userId);

        return await projectRepository.GetAllInSpaceAsync(spaceId);
    }

    public async Task<Project> CreateInSpaceForCurrentUserAsync(Guid spaceId, CreateProjectRequest request)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await EnsureUserCanAccessSpaceAsync(spaceId, userId);

        var project = new Project
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = request.Name,
            Color = request.Color ?? "#9CA3AF",
            SpaceId = spaceId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        var created = await projectRepository.CreateInSpaceAsync(project);
        await taskActivityService.RecordProjectEventAsync(TaskActivityEventType.ProjectCreated, userId, created);
        return created;
    }

    public async Task<Project> UpdateInSpaceForCurrentUserAsync(Guid id, Guid spaceId, UpdateProjectRequest request)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await EnsureUserCanAccessSpaceAsync(spaceId, userId);

        var project = await projectRepository.GetInSpaceAsync(id, spaceId)
                      ?? throw new NotFoundException("Project not found.");
        if (request.Name is not null) project.Name = request.Name;
        if (request.Color is not null) project.Color = request.Color;
        var statusEntry = ApplyStatus(project, request, userId);

        await projectRepository.SaveAsync(project, statusEntry);
        await taskActivityService.RecordProjectEventAsync(TaskActivityEventType.ProjectUpdated, userId, project);
        return project;
    }

    public async Task DeleteInSpaceForCurrentUserAsync(Guid id, Guid spaceId)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await EnsureUserCanAccessSpaceAsync(spaceId, userId);

        var project = await projectRepository.GetByIdAsync(id);
        var deleted = await projectRepository.DeleteInSpaceAsync(id, spaceId);
        if (!deleted || project is null) throw new NotFoundException("Project not found.");

        await taskActivityService.RecordProjectEventAsync(TaskActivityEventType.ProjectDeleted, userId, project);
    }

    /// <summary>Returns the status entry for the project log when the status actually changes.</summary>
    private static ProgressEntry? ApplyStatus(Project project, UpdateProjectRequest request, Guid userId)
    {
        var status = request.ClearStatus ? null : request.Status ?? project.Status;
        if (status == project.Status) return null;

        project.Status = status;
        var now = DateTimeOffset.UtcNow;
        return new ProgressEntry
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            Kind = ProgressEntryKind.Status,
            Status = status,
            UserId = userId,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    private async Task EnsureUserCanAccessSpaceAsync(Guid spaceId, Guid userId)
    {
        var hasAccess = await spaceRepository.CanUserAccessAsync(spaceId, userId);
        if (!hasAccess)
            throw new ForbiddenException("You do not have access to this space.");
    }
}

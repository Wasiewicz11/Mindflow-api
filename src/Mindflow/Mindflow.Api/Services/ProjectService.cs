using Mindflow.Api.Exceptions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Repositories;

namespace Mindflow.Api.Services;

public class ProjectService(
    IProjectRepository projectRepository,
    ISpaceRepository spaceRepository,
    IProjectStatusTemplateRepository statusTemplateRepository,
    ITaskStatusTemplateRepository taskStatusTemplateRepository,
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
        var template = request.StatusTemplateId is Guid templateId
            ? await GetOwnTemplateAsync(templateId, userId)
            : await statusTemplateRepository.EnsureDefaultAsync(userId);
        if (request.TaskStatusTemplateId is Guid taskTemplateId)
            await GetUsableTaskTemplateAsync(taskTemplateId, userId, null);

        var project = new Project
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = request.Name,
            Color = request.Color ?? "#9CA3AF",
            SpaceId = spaceId,
            StatusTemplateId = template.Id,
            TaskStatusTemplateId = request.TaskStatusTemplateId,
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
        var statusEntry = await ApplyStatusAsync(project, request, userId);
        await ApplyTaskStatusTemplateAsync(project, request, userId);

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

    /// <summary>Moves the project to the requested template and status; returns the log entry when the status name changes.</summary>
    private async Task<ProgressEntry?> ApplyStatusAsync(Project project, UpdateProjectRequest request, Guid userId)
    {
        var template = await statusTemplateRepository.GetAsync(project.StatusTemplateId)
                       ?? throw new NotFoundException("Nie znaleziono szablonu statusów projektu.");
        var previous = template.Statuses.FirstOrDefault(status => status.Id == project.StatusId);
        var next = previous;

        if (request.StatusTemplateId is Guid templateId && templateId != template.Id)
        {
            template = await GetOwnTemplateAsync(templateId, userId);
            next = previous is null ? null : template.Statuses.FirstOrDefault(status => SameName(status.Name, previous.Name));
        }

        if (request.ClearStatus)
            next = null;
        else if (request.StatusId is Guid statusId)
            next = template.Statuses.FirstOrDefault(status => status.Id == statusId)
                   ?? throw new BadRequestException("Ten status nie należy do szablonu projektu.");

        project.StatusTemplateId = template.Id;
        project.StatusId = next?.Id;
        if (SameName(previous?.Name, next?.Name)) return null;

        var now = DateTimeOffset.UtcNow;
        return new ProgressEntry
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            Kind = ProgressEntryKind.Status,
            StatusName = next?.Name,
            StatusColor = next?.Color,
            UserId = userId,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    private async Task ApplyTaskStatusTemplateAsync(Project project, UpdateProjectRequest request, Guid userId)
    {
        IReadOnlyList<TaskStatusOption> options;
        if (request.ClearTaskStatusTemplate)
        {
            if (project.TaskStatusTemplateId is null) return;
            project.TaskStatusTemplateId = null;
            options = [];
        }
        else if (request.TaskStatusTemplateId is Guid templateId && templateId != project.TaskStatusTemplateId)
        {
            var template = await GetUsableTaskTemplateAsync(templateId, userId, project.TaskStatusTemplateId);
            project.TaskStatusTemplateId = template.Id;
            options = template.Statuses;
        }
        else return;

        foreach (var task in await projectRepository.GetTasksWithStatusOptionsAsync(project.Id))
            task.StatusOptionId = TaskStatusOptionResolver.Remap(task.StatusOption, task.Status, options)?.Id;
    }

    private async Task<TaskStatusTemplate> GetUsableTaskTemplateAsync(Guid templateId, Guid userId, Guid? currentTemplateId)
    {
        var template = await taskStatusTemplateRepository.GetAsync(templateId);
        return template is not null && (template.UserId == userId || template.Id == currentTemplateId)
            ? template
            : throw new BadRequestException("Nie znaleziono szablonu statusów zadań.");
    }

    private async Task<ProjectStatusTemplate> GetOwnTemplateAsync(Guid templateId, Guid userId)
    {
        var template = await statusTemplateRepository.GetAsync(templateId);
        return template is not null && template.UserId == userId
            ? template
            : throw new BadRequestException("Wybierz jeden ze swoich szablonów statusów.");
    }

    private static bool SameName(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private async Task EnsureUserCanAccessSpaceAsync(Guid spaceId, Guid userId)
    {
        var hasAccess = await spaceRepository.CanUserAccessAsync(spaceId, userId);
        if (!hasAccess)
            throw new ForbiddenException("You do not have access to this space.");
    }
}

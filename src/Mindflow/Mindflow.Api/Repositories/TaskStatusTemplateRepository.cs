using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Models;

namespace Mindflow.Api.Repositories;

public class TaskStatusTemplateRepository(MindflowDbContext db) : ITaskStatusTemplateRepository
{
    public Task<TaskStatusTemplate?> GetAsync(Guid id, CancellationToken ct = default) =>
        WithStatuses().FirstOrDefaultAsync(t => t.Id == id, ct);

    public async Task<IReadOnlyList<TaskStatusTemplate>> GetVisibleAsync(Guid userId, CancellationToken ct = default)
    {
        var spaceIds = db.Spaces.Where(space => space.UserId == userId).Select(space => space.Id)
            .Concat(db.SpaceMembers.Where(member => member.UserId == userId).Select(member => member.SpaceId));
        var usedTemplateIds = db.Projects
            .Where(project => project.UserId == userId
                || (project.SpaceId.HasValue && spaceIds.Contains(project.SpaceId.Value)))
            .Select(project => project.TaskStatusTemplateId);

        var own = await WithStatuses()
            .AsNoTracking()
            .Where(template => template.UserId == userId)
            .OrderBy(template => template.Name)
            .ToListAsync(ct);
        var shared = await WithStatuses()
            .AsNoTracking()
            .Where(template => template.UserId != userId && usedTemplateIds.Contains(template.Id))
            .OrderBy(template => template.Name)
            .ToListAsync(ct);

        return [.. own, .. shared];
    }

    public Task<TaskStatusTemplate?> FindOwnAsync(Guid id, Guid userId, CancellationToken ct = default) =>
        WithStatuses().FirstOrDefaultAsync(template => template.Id == id && template.UserId == userId, ct);

    public async Task<IReadOnlyList<Project>> GetProjectsUsingAsync(Guid templateId, CancellationToken ct = default) =>
        await db.Projects.Where(project => project.TaskStatusTemplateId == templateId).ToListAsync(ct);

    public async Task<IReadOnlyList<TaskItem>> GetTasksUsingOptionsAsync(IReadOnlyCollection<Guid> optionIds, CancellationToken ct = default) =>
        await db.Tasks
            .IgnoreQueryFilters()
            .Where(task => task.StatusOptionId != null && optionIds.Contains(task.StatusOptionId.Value))
            .ToListAsync(ct);

    public async Task CreateAsync(TaskStatusTemplate template, CancellationToken ct = default)
    {
        db.TaskStatusTemplates.Add(template);
        await db.SaveChangesAsync(ct);
    }

    public Task SaveAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);

    public async Task DeleteAsync(TaskStatusTemplate template, CancellationToken ct = default)
    {
        db.TaskStatusTemplates.Remove(template);
        await db.SaveChangesAsync(ct);
    }

    private IQueryable<TaskStatusTemplate> WithStatuses() =>
        db.TaskStatusTemplates.Include(t => t.Statuses.OrderBy(status => status.SortOrder));
}

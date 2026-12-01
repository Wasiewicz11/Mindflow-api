using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Models;

namespace Mindflow.Api.Repositories;

public class ProjectRepository(MindflowDbContext db) : IProjectRepository
{
    public async Task<Project?> GetByIdAsync(Guid id)
    {
        return await db.Projects.FirstOrDefaultAsync(p => p.Id == id);
    }

    public async Task<IEnumerable<Project>> GetAllInSpaceAsync(Guid spaceId)
    {
        return await db.Projects
            .Where(p => p.SpaceId == spaceId)
            .OrderBy(p => p.CreatedAt)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IReadOnlyList<Project>> GetAccessibleForUserAsync(Guid userId, CancellationToken ct = default)
    {
        return await AccessibleForUser(userId)
            .OrderBy(project => project.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<(IReadOnlyList<Project> Items, int Total)> GetAccessibleForUserPagedAsync(
        Guid userId,
        int limit,
        int offset,
        Guid? spaceId = null,
        CancellationToken ct = default)
    {
        var query = AccessibleForUser(userId);
        if (spaceId is Guid scopedSpaceId)
        {
            query = query.Where(project => project.SpaceId == scopedSpaceId
                && db.Spaces.Any(space => space.Id == scopedSpaceId
                    && (space.UserId == userId || db.SpaceMembers.Any(member =>
                        member.SpaceId == scopedSpaceId && member.UserId == userId))));
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderBy(project => project.CreatedAt)
            .Skip(offset)
            .Take(limit)
            .ToListAsync(ct);

        return (items, total);
    }

    private IQueryable<Project> AccessibleForUser(Guid userId)
    {
        return db.Projects
            .AsNoTracking()
            .Where(project => project.UserId == userId
                || (project.SpaceId.HasValue && db.SpaceMembers.Any(member =>
                    member.SpaceId == project.SpaceId.Value && member.UserId == userId)));
    }

    public async Task<Project> CreateInSpaceAsync(Project project)
    {
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return project;
    }

    public async Task<Project?> UpdateAsync(Guid id, string? name, string? color)
    {
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == id);
        if (project is null) return null;

        if (name is not null) project.Name = name;
        if (color is not null) project.Color = color;

        await db.SaveChangesAsync();
        return project;
    }

    public async Task<Project?> GetInSpaceAsync(Guid id, Guid spaceId)
    {
        return await db.Projects.FirstOrDefaultAsync(p => p.Id == id && p.SpaceId == spaceId);
    }

    public async Task SaveAsync(Project project, ProgressEntry? statusEntry = null)
    {
        if (statusEntry is not null) db.ProgressEntries.Add(statusEntry);
        await db.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<TaskItem>> GetTasksWithStatusOptionsAsync(Guid projectId)
    {
        return await db.Tasks
            .IgnoreQueryFilters()
            .Include(task => task.StatusOption)
            .Where(task => task.ProjectId == projectId)
            .ToListAsync();
    }

    public async Task<bool> DeleteInSpaceAsync(Guid id, Guid spaceId)
    {
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == id && p.SpaceId == spaceId);
        if (project is null) return false;

        db.Projects.Remove(project);
        await db.SaveChangesAsync();
        return true;
    }
}

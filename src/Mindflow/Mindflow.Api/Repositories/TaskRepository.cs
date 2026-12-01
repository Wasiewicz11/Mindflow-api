using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Models;
using Npgsql;

namespace Mindflow.Api.Repositories;

public class TaskRepository(MindflowDbContext db) : ITaskRepository
{
    private const string ExternalReferenceIndex = "ix_tasks_user_id_external_source_external_id";

    public async Task<IEnumerable<TaskItem>> GetAllForUserAsync(Guid userId)
    {
        var accessibleProjectIds = await GetAccessibleProjectIdsAsync(userId);

        return await db.Tasks
            .Include(t => t.Subtasks)
            .Include(t => t.Recurrence)
            .Include(t => t.StatusOption)
            .Where(t => t.UserId == userId
                        || (t.ProjectId != null && accessibleProjectIds.Contains(t.ProjectId.Value)))
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync();
    }

    public async Task<(IReadOnlyList<TaskItem> Items, int Total)> GetForUserFilteredAsync(
        Guid userId,
        TaskQueryFilter filter,
        CancellationToken ct = default)
    {
        var accessibleProjectIds = await GetAccessibleProjectIdsAsync(userId);

        var query = db.Tasks
            .AsNoTracking()
            .Include(t => t.Subtasks)
            .Include(t => t.Recurrence)
            .Include(t => t.StatusOption)
            .Where(t => t.UserId == userId
                        || (t.ProjectId != null && accessibleProjectIds.Contains(t.ProjectId.Value)));

        if (filter.SpaceId is Guid spaceId)
            query = query.Where(t => t.ProjectId != null
                                     && db.Projects.Any(p => p.Id == t.ProjectId && p.SpaceId == spaceId));

        if (filter.ProjectId is Guid projectId)
            query = query.Where(t => t.ProjectId == projectId);

        if (filter.Status is { } status)
            query = query.Where(t => t.Status == status);

        if (filter.IsCompleted is bool isCompleted)
            query = query.Where(t => t.IsCompleted == isCompleted);

        if (filter.DueBefore is DateOnly dueBefore)
            query = query.Where(t => t.DueDate != null && t.DueDate <= dueBefore);

        if (filter.CreatedAfter is DateTimeOffset createdAfter)
            query = query.Where(t => t.CreatedAt > createdAfter);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(t => t.CreatedAt)
            .Skip(filter.Offset)
            .Take(filter.Limit)
            .ToListAsync(ct);

        return (items, total);
    }

    public async Task<TaskItem?> GetByIdAsync(Guid id)
    {
        return await db.Tasks
            .Include(t => t.Subtasks)
            .Include(t => t.Recurrence)
            .Include(t => t.StatusOption)
            .FirstOrDefaultAsync(t => t.Id == id);
    }

    public async Task<TaskItem?> GetByIdReadOnlyAsync(Guid id)
    {
        return await db.Tasks
            .AsNoTracking()
            .Include(t => t.Subtasks)
            .Include(t => t.Recurrence)
            .Include(t => t.StatusOption)
            .FirstOrDefaultAsync(t => t.Id == id);
    }

    public async Task<Guid?> FindIdByExternalReferenceAsync(
        Guid userId,
        string source,
        string externalId,
        CancellationToken ct = default)
    {
        return await db.Tasks
            .AsNoTracking()
            .Where(t => t.UserId == userId && t.ExternalSource == source && t.ExternalId == externalId)
            .Select(t => (Guid?)t.Id)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<TaskItem?> CreateAsync(TaskItem task)
    {
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        return task;
    }

    public async Task<TaskItem?> UpdateAsync(TaskItem task)
    {
        try
        {
            await db.SaveChangesAsync();
            return task;
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.All(e =>
            e.Entity is TaskSubtask && (e.State == EntityState.Deleted || e.State == EntityState.Modified)))
        {
            foreach (var entry in ex.Entries)
            {
                entry.State = EntityState.Detached;
            }

            await db.SaveChangesAsync();
            return task;
        }
    }

    public async Task MoveToTrashAsync(TaskItem task, DateTimeOffset deletedAt)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Tasks
            .Where(item => item.RecurringTaskId == task.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.DeletedAt, deletedAt));
        task.DeletedAt = deletedAt;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task<IReadOnlyList<TaskItem>> GetTrashForUserAsync(Guid userId)
    {
        var accessibleProjectIds = await GetAccessibleProjectIdsAsync(userId);

        return await db.Tasks
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(t => t.Subtasks)
            .Include(t => t.Recurrence)
            .Include(t => t.StatusOption)
            .Where(t => t.DeletedAt != null
                        && (t.UserId == userId
                            || (t.ProjectId != null && accessibleProjectIds.Contains(t.ProjectId.Value))))
            .OrderByDescending(t => t.DeletedAt)
            .ThenBy(t => t.RecurringTaskId != null)
            .ThenByDescending(t => t.CreatedAt)
            .ToListAsync();
    }

    public async Task<TaskItem?> GetTrashedByIdAsync(Guid id)
    {
        return await db.Tasks
            .IgnoreQueryFilters()
            .Include(t => t.Subtasks)
            .Include(t => t.Recurrence)
            .Include(t => t.StatusOption)
            .FirstOrDefaultAsync(t => t.Id == id && t.DeletedAt != null);
    }

    public async Task<IReadOnlyList<TaskItem>?> RestoreAsync(TaskItem task)
    {
        var deletedAt = task.DeletedAt;
        var occurrences = await db.Tasks
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(item => item.Subtasks)
            .Include(item => item.StatusOption)
            .Where(item => item.RecurringTaskId == task.Id && item.DeletedAt == deletedAt)
            .ToListAsync();
        var occurrenceIds = occurrences.Select(item => item.Id).ToList();
        var removedProjectIds = await GetRemovedProjectIdsAsync(occurrences.Select(item => item.ProjectId).Append(task.ProjectId));
        var inboxOccurrenceIds = occurrences
            .Where(item => item.ProjectId is Guid projectId && removedProjectIds.Contains(projectId))
            .Select(item => item.Id)
            .ToList();

        await using var transaction = await db.Database.BeginTransactionAsync();
        var (previousProjectId, previousTags) = (task.ProjectId, task.Tags);
        var (previousStatusOptionId, previousStatusOption) = (task.StatusOptionId, task.StatusOption);
        task.DeletedAt = null;
        if (task.ProjectId is Guid taskProjectId && removedProjectIds.Contains(taskProjectId))
        {
            task.ProjectId = null;
            task.Tags = [];
            task.StatusOptionId = null;
            task.StatusOption = null;
        }

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: ExternalReferenceIndex
        })
        {
            (task.DeletedAt, task.ProjectId, task.Tags) = (deletedAt, previousProjectId, previousTags);
            (task.StatusOptionId, task.StatusOption) = (previousStatusOptionId, previousStatusOption);
            db.Entry(task).State = EntityState.Unchanged;
            return null;
        }

        await db.Tasks
            .IgnoreQueryFilters()
            .Where(item => occurrenceIds.Contains(item.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.DeletedAt, (DateTimeOffset?)null));
        if (inboxOccurrenceIds.Count > 0)
        {
            await db.Tasks
                .IgnoreQueryFilters()
                .Where(item => inboxOccurrenceIds.Contains(item.Id))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.ProjectId, (Guid?)null)
                    .SetProperty(item => item.Tags, new List<string>())
                    .SetProperty(item => item.StatusOptionId, (Guid?)null));
        }
        await transaction.CommitAsync();

        foreach (var occurrence in occurrences)
        {
            occurrence.DeletedAt = null;
            if (!inboxOccurrenceIds.Contains(occurrence.Id)) continue;
            occurrence.ProjectId = null;
            occurrence.Tags = [];
            occurrence.StatusOptionId = null;
            occurrence.StatusOption = null;
        }
        return occurrences;
    }

    private async Task<HashSet<Guid>> GetRemovedProjectIdsAsync(IEnumerable<Guid?> projectIds)
    {
        var referenced = projectIds.OfType<Guid>().Distinct().ToList();
        if (referenced.Count == 0) return [];

        var existing = await db.Projects
            .Where(project => referenced.Contains(project.Id))
            .Select(project => project.Id)
            .ToListAsync();
        return referenced.Except(existing).ToHashSet();
    }

    public async Task<IEnumerable<TaskItem>> GetAllForProjectAsync(Guid projectId)
    {
        return await db.Tasks
            .Include(t => t.Subtasks)
            .Include(t => t.Recurrence)
            .Include(t => t.StatusOption)
            .Where(t => t.ProjectId == projectId)
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync();
    }

    public async Task<IEnumerable<Guid>> GetAccessibleSpaceIdsAsync(Guid userId)
    {
        return await db.Spaces
            .Where(s => s.UserId == userId
                        || db.SpaceMembers.Any(m => m.SpaceId == s.Id && m.UserId == userId))
            .Select(s => s.Id)
            .ToListAsync();
    }

    public async Task<Guid?> GetSpaceIdForTaskAsync(TaskItem task)
    {
        if (!task.ProjectId.HasValue) return null;

        return await db.Projects
            .Where(p => p.Id == task.ProjectId.Value)
            .Select(p => p.SpaceId)
            .FirstOrDefaultAsync();
    }

    private async Task<List<Guid>> GetAccessibleProjectIdsAsync(Guid userId)
    {
        var accessibleSpaceIds = await GetAccessibleSpaceIdsAsync(userId);

        return await db.Projects
            .Where(p => p.UserId == userId
                        || (p.SpaceId != null && accessibleSpaceIds.Contains(p.SpaceId.Value)))
            .Select(p => p.Id)
            .ToListAsync();
    }
}

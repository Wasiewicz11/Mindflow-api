using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Models;
using Npgsql;

namespace Mindflow.Api.Repositories;

public class ProjectStatusTemplateRepository(MindflowDbContext db) : IProjectStatusTemplateRepository
{
    public async Task<ProjectStatusTemplate> EnsureDefaultAsync(Guid userId, CancellationToken ct = default)
    {
        var existing = await WithStatuses().FirstOrDefaultAsync(t => t.UserId == userId && t.IsDefault, ct);
        if (existing is not null) return existing;

        var template = ProjectStatusDefaults.Create(userId, DateTimeOffset.UtcNow);
        db.ProjectStatusTemplates.Add(template);
        try
        {
            await db.SaveChangesAsync(ct);
            return template;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            foreach (var status in template.Statuses.ToList()) db.Entry(status).State = EntityState.Detached;
            db.Entry(template).State = EntityState.Detached;
            return await WithStatuses().FirstAsync(t => t.UserId == userId && t.IsDefault, ct);
        }
    }

    public Task<ProjectStatusTemplate?> GetAsync(Guid id, CancellationToken ct = default) =>
        WithStatuses().FirstOrDefaultAsync(t => t.Id == id, ct);

    public async Task<IReadOnlyList<ProjectStatusTemplate>> GetVisibleAsync(Guid userId, CancellationToken ct = default)
    {
        var spaceIds = db.Spaces.Where(space => space.UserId == userId).Select(space => space.Id)
            .Concat(db.SpaceMembers.Where(member => member.UserId == userId).Select(member => member.SpaceId));
        var usedTemplateIds = db.Projects
            .Where(project => project.UserId == userId
                || (project.SpaceId.HasValue && spaceIds.Contains(project.SpaceId.Value)))
            .Select(project => project.StatusTemplateId);

        var own = await WithStatuses()
            .AsNoTracking()
            .Where(template => template.UserId == userId)
            .OrderByDescending(template => template.IsDefault)
            .ThenBy(template => template.Name)
            .ToListAsync(ct);
        var shared = await WithStatuses()
            .AsNoTracking()
            .Where(template => template.UserId != userId && usedTemplateIds.Contains(template.Id))
            .OrderBy(template => template.Name)
            .ToListAsync(ct);

        return [.. own, .. shared];
    }

    public Task<ProjectStatusTemplate?> FindOwnAsync(Guid id, Guid userId, CancellationToken ct = default) =>
        WithStatuses().FirstOrDefaultAsync(template => template.Id == id && template.UserId == userId, ct);

    public async Task<IReadOnlyList<Project>> GetProjectsUsingAsync(Guid templateId, CancellationToken ct = default) =>
        await db.Projects.Where(project => project.StatusTemplateId == templateId).ToListAsync(ct);

    public async Task CreateAsync(ProjectStatusTemplate template, CancellationToken ct = default)
    {
        db.ProjectStatusTemplates.Add(template);
        await db.SaveChangesAsync(ct);
    }

    public Task SaveAsync(CancellationToken ct = default) => db.SaveChangesAsync(ct);

    public async Task SetDefaultAsync(ProjectStatusTemplate template, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.ProjectStatusTemplates
            .Where(other => other.UserId == template.UserId && other.IsDefault)
            .ExecuteUpdateAsync(setters => setters.SetProperty(other => other.IsDefault, false), ct);
        await db.ProjectStatusTemplates
            .Where(other => other.Id == template.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(other => other.IsDefault, true), ct);
        await transaction.CommitAsync(ct);
    }

    public async Task DeleteAsync(ProjectStatusTemplate template, IEnumerable<ProgressEntry> statusEntries, CancellationToken ct = default)
    {
        db.ProgressEntries.AddRange(statusEntries);
        db.ProjectStatusTemplates.Remove(template);
        await db.SaveChangesAsync(ct);
    }

    private IQueryable<ProjectStatusTemplate> WithStatuses() =>
        db.ProjectStatusTemplates.Include(t => t.Statuses.OrderBy(status => status.SortOrder));
}

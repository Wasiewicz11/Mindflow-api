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

    private IQueryable<ProjectStatusTemplate> WithStatuses() =>
        db.ProjectStatusTemplates.Include(t => t.Statuses.OrderBy(status => status.SortOrder));
}

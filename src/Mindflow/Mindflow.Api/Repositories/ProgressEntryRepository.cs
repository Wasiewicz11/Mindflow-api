using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Models;

namespace Mindflow.Api.Repositories;

public class ProgressEntryRepository(MindflowDbContext db) : IProgressEntryRepository
{
    public async Task<IReadOnlyList<ProgressEntryRow>> GetAsync(ProgressLogTarget target, CancellationToken ct = default) =>
        await ReadRowsAsync(Shown(target).AsNoTracking(), ct);

    public async Task<ProgressEntryRow?> GetRowAsync(Guid id, CancellationToken ct = default) =>
        (await ReadRowsAsync(db.ProgressEntries.AsNoTracking().Where(e => e.Id == id), ct)).SingleOrDefault();

    public Task<ProgressEntry?> FindAsync(ProgressLogTarget target, Guid id, CancellationToken ct = default) =>
        Shown(target).FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task CreateAsync(ProgressEntry entry, CancellationToken ct = default)
    {
        db.ProgressEntries.Add(entry);
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(ProgressEntry entry, CancellationToken ct = default)
    {
        db.ProgressEntries.Update(entry);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(ProgressEntry entry, CancellationToken ct = default)
    {
        db.ProgressEntries.Remove(entry);
        await db.SaveChangesAsync(ct);
    }

    private IQueryable<ProgressEntry> Shown(ProgressLogTarget target)
    {
        if (target.TaskId is Guid taskId)
            return db.ProgressEntries.Where(e => e.TaskId == taskId);

        var projectId = target.ProjectId;
        return db.ProgressEntries.Where(e => e.ProjectId == projectId
            || db.Tasks.Any(t => t.Id == e.TaskId && t.ProjectId == projectId));
    }

    private async Task<IReadOnlyList<ProgressEntryRow>> ReadRowsAsync(IQueryable<ProgressEntry> entries, CancellationToken ct)
    {
        var rows = await (
                from entry in entries
                join author in db.Users on entry.UserId equals author.Id
                orderby entry.CreatedAt descending, entry.Id descending
                select new
                {
                    Entry = entry,
                    TaskContent = db.Tasks.Where(t => t.Id == entry.TaskId).Select(t => t.Content).FirstOrDefault(),
                    author.FirstName,
                    author.Email
                })
            .ToListAsync(ct);

        return rows
            .Select(row => new ProgressEntryRow(
                row.Entry,
                row.TaskContent,
                string.IsNullOrWhiteSpace(row.FirstName) ? row.Email : row.FirstName))
            .ToList();
    }
}

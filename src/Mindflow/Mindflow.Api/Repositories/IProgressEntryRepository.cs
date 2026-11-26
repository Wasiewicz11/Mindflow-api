using Mindflow.Api.Models;

namespace Mindflow.Api.Repositories;

public record ProgressEntryRow(ProgressEntry Entry, string? TaskContent, string AuthorName);

public record ProjectLatestEntryRow(Guid ProjectId, ProgressEntryRow Row);

public interface IProgressEntryRepository
{
    /// <summary>Entries of the target, newest first.</summary>
    Task<IReadOnlyList<ProgressEntryRow>> GetAsync(ProgressLogTarget target, CancellationToken ct = default);
    Task<ProgressEntryRow?> GetRowAsync(Guid id, CancellationToken ct = default);
    /// <summary>The newest note on the timeline of each project in the space; projects without notes are left out.</summary>
    Task<IReadOnlyList<ProjectLatestEntryRow>> GetLatestNotesInSpaceAsync(Guid spaceId, CancellationToken ct = default);
    /// <summary>A tracked entry, provided it is shown in the target.</summary>
    Task<ProgressEntry?> FindAsync(ProgressLogTarget target, Guid id, CancellationToken ct = default);
    Task CreateAsync(ProgressEntry entry, CancellationToken ct = default);
    Task UpdateAsync(ProgressEntry entry, CancellationToken ct = default);
    Task DeleteAsync(ProgressEntry entry, CancellationToken ct = default);
}

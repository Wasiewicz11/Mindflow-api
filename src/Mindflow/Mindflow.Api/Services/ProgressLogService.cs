using Mindflow.Api.Exceptions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Repositories;

namespace Mindflow.Api.Services;

/// <summary>Progress notes on projects and tasks; anyone with access reads and adds, only the author edits and deletes.</summary>
public class ProgressLogService(
    IProgressEntryRepository entryRepository,
    ICurrentUserService currentUserService,
    IAccessService accessService) : IProgressLogService
{
    public const int MaxContentLength = 10000;

    public async Task<IReadOnlyList<ProgressEntryResponse>> GetAsync(ProgressLogTarget target, CancellationToken ct = default)
    {
        await EnsureAccessAsync(target);
        var rows = await entryRepository.GetAsync(target, ct);
        return rows.Select(ToResponse).ToList();
    }

    public async Task<ProgressEntryResponse> AddAsync(ProgressLogTarget target, ProgressEntryRequest request, CancellationToken ct = default)
    {
        var userId = await EnsureAccessAsync(target);
        var now = DateTimeOffset.UtcNow;
        var entry = new ProgressEntry
        {
            Id = Guid.NewGuid(),
            ProjectId = target.ProjectId,
            TaskId = target.TaskId,
            Kind = ProgressEntryKind.Note,
            Content = NormalizeContent(request.Content),
            UserId = userId,
            CreatedAt = now,
            UpdatedAt = now
        };

        await entryRepository.CreateAsync(entry, ct);
        return await GetResponseAsync(entry.Id, ct);
    }

    public async Task<ProgressEntryResponse> UpdateAsync(
        ProgressLogTarget target,
        Guid entryId,
        ProgressEntryRequest request,
        CancellationToken ct = default)
    {
        var entry = await FindOwnEntryAsync(target, entryId, ct);
        if (entry.Kind != ProgressEntryKind.Note)
            throw new BadRequestException("Wpisów o zmianie statusu nie można edytować.");

        entry.Content = NormalizeContent(request.Content);
        entry.UpdatedAt = DateTimeOffset.UtcNow;
        await entryRepository.UpdateAsync(entry, ct);
        return await GetResponseAsync(entry.Id, ct);
    }

    public async Task DeleteAsync(ProgressLogTarget target, Guid entryId, CancellationToken ct = default)
    {
        var entry = await FindOwnEntryAsync(target, entryId, ct);
        await entryRepository.DeleteAsync(entry, ct);
    }

    private async Task<ProgressEntry> FindOwnEntryAsync(ProgressLogTarget target, Guid entryId, CancellationToken ct)
    {
        var userId = await EnsureAccessAsync(target);
        var entry = await entryRepository.FindAsync(target, entryId, ct)
                    ?? throw new NotFoundException("Nie znaleziono wpisu.");
        if (entry.UserId != userId)
            throw new ForbiddenException("Wpis może zmienić tylko jego autor.");

        return entry;
    }

    private async Task<Guid> EnsureAccessAsync(ProgressLogTarget target)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var hasAccess = target.TaskId is Guid taskId
            ? await accessService.CanAccessTaskAsync(taskId, userId)
            : await accessService.CanAccessProjectAsync(target.ProjectId!.Value, userId);
        if (!hasAccess)
            throw new NotFoundException(target.TaskId is null ? "Nie znaleziono projektu." : "Nie znaleziono zadania.");

        return userId;
    }

    private async Task<ProgressEntryResponse> GetResponseAsync(Guid entryId, CancellationToken ct)
    {
        var row = await entryRepository.GetRowAsync(entryId, ct)
                  ?? throw new NotFoundException("Nie znaleziono wpisu.");
        return ToResponse(row);
    }

    private static string NormalizeContent(string? content)
    {
        var normalized = content?.Trim() ?? "";
        if (normalized.Length == 0)
            throw new BadRequestException("Wpis nie może być pusty.");
        if (normalized.Length > MaxContentLength)
            throw new BadRequestException($"Wpis może mieć najwyżej {MaxContentLength} znaków.");

        return normalized;
    }

    internal static ProgressEntryResponse ToResponse(ProgressEntryRow row) =>
        new(
            row.Entry.Id,
            row.Entry.Kind,
            row.Entry.ProjectId,
            row.Entry.TaskId,
            row.TaskContent,
            row.Entry.Content,
            row.Entry.StatusName,
            row.Entry.StatusColor,
            row.Entry.UserId,
            row.AuthorName,
            row.Entry.CreatedAt,
            row.Entry.UpdatedAt);
}

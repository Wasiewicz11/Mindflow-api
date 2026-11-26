using System.Text.RegularExpressions;
using Mindflow.Api.Exceptions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Repositories;

namespace Mindflow.Api.Services;

/// <summary>Project status templates: each user edits their own, and sees other users' templates used in shared spaces.</summary>
public partial class ProjectStatusTemplateService(
    IProjectStatusTemplateRepository templateRepository,
    ICurrentUserService currentUserService) : IProjectStatusTemplateService
{
    public const int MaxNameLength = 40;
    public const int MaxStatuses = 12;

    public async Task<IReadOnlyList<ProjectStatusTemplateResponse>> GetAsync(CancellationToken ct = default)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await templateRepository.EnsureDefaultAsync(userId, ct);
        var templates = await templateRepository.GetVisibleAsync(userId, ct);
        return templates.Select(template => ToResponse(template, userId)).ToList();
    }

    public async Task<ProjectStatusTemplateResponse> CreateAsync(ProjectStatusTemplateRequest request, CancellationToken ct = default)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var name = NormalizeName(request.Name, "szablonu");
        var statuses = NormalizeStatuses(request.Statuses);
        await templateRepository.EnsureDefaultAsync(userId, ct);

        var id = Guid.NewGuid();
        var template = new ProjectStatusTemplate
        {
            Id = id,
            UserId = userId,
            Name = name,
            CreatedAt = DateTimeOffset.UtcNow,
            Statuses = statuses
                .Select((status, index) => new ProjectStatusOption
                {
                    Id = Guid.NewGuid(),
                    TemplateId = id,
                    Name = status.Name,
                    Color = status.Color,
                    SortOrder = index
                })
                .ToList()
        };

        await templateRepository.CreateAsync(template, ct);
        return ToResponse(template, userId);
    }

    public async Task<ProjectStatusTemplateResponse> UpdateAsync(Guid id, ProjectStatusTemplateRequest request, CancellationToken ct = default)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var template = await FindOwnAsync(id, userId, ct);
        var name = NormalizeName(request.Name, "szablonu");
        var statuses = NormalizeStatuses(request.Statuses);

        var existing = template.Statuses.ToDictionary(status => status.Id);
        var kept = new HashSet<Guid>();
        foreach (var status in statuses)
        {
            if (status.Id is Guid statusId && (!existing.ContainsKey(statusId) || !kept.Add(statusId)))
                throw new BadRequestException("Szablon nie ma takiego statusu.");
        }

        foreach (var removed in template.Statuses.Where(status => !kept.Contains(status.Id)).ToList())
            template.Statuses.Remove(removed);

        for (var index = 0; index < statuses.Count; index++)
        {
            var status = statuses[index];
            if (status.Id is Guid statusId)
            {
                var option = existing[statusId];
                (option.Name, option.Color, option.SortOrder) = (status.Name, status.Color, index);
            }
            else
            {
                template.Statuses.Add(new ProjectStatusOption
                {
                    TemplateId = template.Id,
                    Name = status.Name,
                    Color = status.Color,
                    SortOrder = index
                });
            }
        }

        template.Name = name;
        await templateRepository.SaveAsync(ct);
        return ToResponse(template, userId);
    }

    public async Task SetDefaultAsync(Guid id, CancellationToken ct = default)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var template = await FindOwnAsync(id, userId, ct);
        if (!template.IsDefault) await templateRepository.SetDefaultAsync(template, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var template = await FindOwnAsync(id, userId, ct);
        if (template.IsDefault)
            throw new ConflictException("Nie można usunąć domyślnego szablonu. Najpierw ustaw inny jako domyślny.");

        var fallback = await templateRepository.EnsureDefaultAsync(userId, ct);
        var projects = await templateRepository.GetProjectsUsingAsync(template.Id, ct);
        var now = DateTimeOffset.UtcNow;
        var statusEntries = projects
            .Where(project => project.StatusId is not null)
            .Select(project => new ProgressEntry
            {
                Id = Guid.NewGuid(),
                ProjectId = project.Id,
                Kind = ProgressEntryKind.Status,
                UserId = userId,
                CreatedAt = now,
                UpdatedAt = now
            })
            .ToList();
        foreach (var project in projects)
        {
            project.StatusTemplateId = fallback.Id;
            project.StatusId = null;
        }

        await templateRepository.DeleteAsync(template, statusEntries, ct);
    }

    private async Task<ProjectStatusTemplate> FindOwnAsync(Guid id, Guid userId, CancellationToken ct) =>
        await templateRepository.FindOwnAsync(id, userId, ct)
        ?? throw new NotFoundException("Nie znaleziono szablonu statusów.");

    private static List<(Guid? Id, string Name, string Color)> NormalizeStatuses(IReadOnlyList<ProjectStatusOptionRequest>? statuses)
    {
        if (statuses is null)
            throw new BadRequestException("Podaj listę statusów.");
        if (statuses.Count > MaxStatuses)
            throw new BadRequestException($"Szablon może mieć najwyżej {MaxStatuses} statusów.");

        var normalized = statuses
            .Select(status => (status.Id, Name: NormalizeName(status.Name, "statusu"), Color: NormalizeColor(status.Color)))
            .ToList();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var status in normalized)
        {
            if (!names.Add(status.Name))
                throw new BadRequestException($"Status „{status.Name}” jest już w szablonie.");
        }

        return normalized;
    }

    private static string NormalizeName(string? value, string subject)
    {
        var name = value?.Trim() ?? "";
        if (name.Length == 0)
            throw new BadRequestException($"Podaj nazwę {subject}.");
        if (name.Length > MaxNameLength)
            throw new BadRequestException($"Nazwa {subject} może mieć najwyżej {MaxNameLength} znaków.");

        return name;
    }

    private static string NormalizeColor(string? value) =>
        value is not null && ColorPattern().IsMatch(value)
            ? value.ToLowerInvariant()
            : throw new BadRequestException("Kolor statusu musi mieć postać #rrggbb.");

    private static ProjectStatusTemplateResponse ToResponse(ProjectStatusTemplate template, Guid userId)
    {
        var own = template.UserId == userId;
        return new ProjectStatusTemplateResponse(
            template.Id,
            template.Name,
            own && template.IsDefault,
            own,
            template.Statuses
                .OrderBy(status => status.SortOrder)
                .Select(status => new ProjectStatusOptionResponse(status.Id, status.Name, status.Color))
                .ToList());
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex ColorPattern();
}

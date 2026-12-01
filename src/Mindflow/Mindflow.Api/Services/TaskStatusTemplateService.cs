using System.Text.RegularExpressions;
using Mindflow.Api.Exceptions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Repositories;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services;

/// <summary>Task status templates: each user edits their own, and sees other users' templates used in shared spaces.</summary>
public partial class TaskStatusTemplateService(
    ITaskStatusTemplateRepository templateRepository,
    ICurrentUserService currentUserService) : ITaskStatusTemplateService
{
    public const int MaxNameLength = 40;
    public const int MaxStatuses = 12;

    public async Task<IReadOnlyList<TaskStatusTemplateResponse>> GetAsync(CancellationToken ct = default)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var templates = await templateRepository.GetVisibleAsync(userId, ct);
        return templates.Select(template => ToResponse(template, userId)).ToList();
    }

    public async Task<TaskStatusTemplateResponse> CreateAsync(TaskStatusTemplateRequest request, CancellationToken ct = default)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var name = NormalizeName(request.Name, "szablonu");
        var statuses = NormalizeStatuses(request.Statuses);

        var id = Guid.NewGuid();
        var template = new TaskStatusTemplate
        {
            Id = id,
            UserId = userId,
            Name = name,
            CreatedAt = DateTimeOffset.UtcNow,
            Statuses = statuses
                .Select((status, index) => new TaskStatusOption
                {
                    Id = Guid.NewGuid(),
                    TemplateId = id,
                    Name = status.Name,
                    Color = status.Color,
                    SortOrder = index,
                    Category = status.Category
                })
                .ToList()
        };

        await templateRepository.CreateAsync(template, ct);
        return ToResponse(template, userId);
    }

    public async Task<TaskStatusTemplateResponse> UpdateAsync(Guid id, TaskStatusTemplateRequest request, CancellationToken ct = default)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var template = await FindOwnAsync(id, userId, ct);
        var name = NormalizeName(request.Name, "szablonu");
        var statuses = NormalizeStatuses(request.Statuses);

        var existing = template.Statuses.ToDictionary(status => status.Id);
        var kept = new HashSet<Guid>();
        foreach (var status in statuses)
        {
            if (status.Id is not Guid statusId) continue;
            if (!existing.ContainsKey(statusId))
                throw new BadRequestException("Szablon nie ma takiego statusu.");
            if (!kept.Add(statusId))
                throw new BadRequestException("Status występuje na liście więcej niż raz.");
        }

        var removed = template.Statuses.Where(status => !kept.Contains(status.Id)).ToList();
        var oldCategories = template.Statuses.ToDictionary(status => status.Id, status => status.Category);
        var tasks = await templateRepository.GetTasksUsingOptionsAsync([.. existing.Keys], ct);

        foreach (var option in removed)
            template.Statuses.Remove(option);

        for (var index = 0; index < statuses.Count; index++)
        {
            var status = statuses[index];
            if (status.Id is Guid statusId)
            {
                var option = existing[statusId];
                (option.Name, option.Color, option.SortOrder, option.Category) = (status.Name, status.Color, index, status.Category);
            }
            else
            {
                template.Statuses.Add(new TaskStatusOption
                {
                    TemplateId = template.Id,
                    Name = status.Name,
                    Color = status.Color,
                    SortOrder = index,
                    Category = status.Category
                });
            }
        }

        var removedIds = removed.Select(option => option.Id).ToHashSet();
        foreach (var task in tasks)
        {
            var optionId = task.StatusOptionId!.Value;
            if (removedIds.Contains(optionId))
            {
                var replacement = TaskStatusOptionResolver.ForCategory(template.Statuses, task.Status);
                task.StatusOption = replacement;
                if (replacement is null) task.StatusOptionId = null;
            }
            else
            {
                var option = existing[optionId];
                if (option.Category != oldCategories[optionId])
                {
                    task.Status = option.Category;
                    task.IsCompleted = option.Category == TaskStatus.Completed;
                }
            }
        }

        template.Name = name;
        await templateRepository.SaveAsync(ct);
        return ToResponse(template, userId);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var template = await FindOwnAsync(id, userId, ct);

        var projects = await templateRepository.GetProjectsUsingAsync(template.Id, ct);
        foreach (var project in projects)
            project.TaskStatusTemplateId = null;

        var tasks = await templateRepository.GetTasksUsingOptionsAsync([.. template.Statuses.Select(option => option.Id)], ct);
        foreach (var task in tasks)
            task.StatusOptionId = null;

        await templateRepository.DeleteAsync(template, ct);
    }

    private async Task<TaskStatusTemplate> FindOwnAsync(Guid id, Guid userId, CancellationToken ct) =>
        await templateRepository.FindOwnAsync(id, userId, ct)
        ?? throw new NotFoundException("Nie znaleziono szablonu statusów zadań.");

    private static List<(Guid? Id, string Name, string Color, TaskStatus Category)> NormalizeStatuses(IReadOnlyList<TaskStatusOptionRequest>? statuses)
    {
        if (statuses is null)
            throw new BadRequestException("Podaj listę statusów.");
        if (statuses.Count > MaxStatuses)
            throw new BadRequestException($"Szablon może mieć najwyżej {MaxStatuses} statusów.");

        var normalized = statuses
            .Select(status => (
                status.Id,
                Name: NormalizeName(status.Name, "statusu"),
                Color: NormalizeColor(status.Color),
                Category: status.Category is { } category && Enum.IsDefined(category)
                    ? category
                    : throw new BadRequestException("Podaj kategorię statusu.")))
            .ToList();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var status in normalized)
        {
            if (!names.Add(status.Name))
                throw new BadRequestException($"Status „{status.Name}” jest już w szablonie.");
        }

        foreach (var category in Enum.GetValues<TaskStatus>())
        {
            if (normalized.All(status => status.Category != category))
                throw new BadRequestException($"Każda kategoria musi mieć co najmniej jeden status. Brakuje: {CategoryLabel(category)}.");
        }

        return normalized;
    }

    private static string CategoryLabel(TaskStatus category) => category switch
    {
        TaskStatus.NotStarted => "Do zrobienia",
        TaskStatus.InProgress => "W trakcie",
        _ => "Zrobione"
    };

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

    private static TaskStatusTemplateResponse ToResponse(TaskStatusTemplate template, Guid userId) =>
        new(
            template.Id,
            template.Name,
            template.UserId == userId,
            template.Statuses
                .OrderBy(status => status.SortOrder)
                .Select(status => new TaskStatusOptionResponse(status.Id, status.Name, status.Color, status.Category))
                .ToList());

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex ColorPattern();
}

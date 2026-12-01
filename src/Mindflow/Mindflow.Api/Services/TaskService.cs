using Mindflow.Api.Exceptions;
using Mindflow.Api.Hubs;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Repositories;
using Task = System.Threading.Tasks.Task;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services;

public class TaskService(
    ITaskRepository taskRepository,
    IProjectTagRepository projectTagRepository,
    ICurrentUserService currentUserService,
    IAccessService accessService,
    ITaskActivityService taskActivityService,
    ITaskTimeEntryRepository timeEntryRepository,
    ITaskTimeEntryService timeEntryService,
    ITaskRecurrenceService taskRecurrenceService,
    IProjectRepository projectRepository,
    ITaskStatusTemplateRepository taskStatusTemplateRepository,
    ITasksNotifier notifier,
    ILogger<TaskService> logger
    ) : ITaskService
{
    public async Task<IEnumerable<TaskListResponse>> GetAllAsync()
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await taskRecurrenceService.MaterializePastDueForUserAsync(userId);
        var tasks = await taskRepository.GetAllForUserAsync(userId);
        var taskList = tasks.ToList();
        var loggedMinutes = await timeEntryRepository.GetDurationMinutesByTaskIdsAsync(userId, taskList.Select(task => task.Id).ToArray());
        return taskList.Select(task => TaskResponseMapper.ToListResponse(task, GetLoggedMinutes(loggedMinutes, task.Id)));
    }

    public async Task<IEnumerable<TaskListResponse>> GetAllForProjectAsync(Guid projectId)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await taskRecurrenceService.MaterializePastDueForUserAsync(userId);

        if (!await accessService.CanAccessProjectAsync(projectId, userId))
            throw new UnauthorizedAccessException();

        var tasks = await taskRepository.GetAllForProjectAsync(projectId);
        var taskList = tasks.ToList();
        var loggedMinutes = await timeEntryRepository.GetDurationMinutesByTaskIdsAsync(userId, taskList.Select(task => task.Id).ToArray());
        return taskList.Select(task => TaskResponseMapper.ToListResponse(task, GetLoggedMinutes(loggedMinutes, task.Id)));
    }

    public async Task<TaskDetailResponse?> GetByIdAsync(Guid id)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();

        if (!await accessService.CanAccessTaskAsync(id, userId))
            return null;

        var task = await taskRepository.GetByIdReadOnlyAsync(id);
        if (task is null) return null;

        var loggedMinutes = await timeEntryRepository.GetDurationMinutesForTaskAsync(userId, task.Id);
        var subtaskMinutes = await timeEntryRepository.GetDurationMinutesBySubtaskAsync(userId, task.Id);
        return TaskResponseMapper.ToDetailResponse(task, loggedMinutes, subtaskMinutes);
    }

    public async Task<TaskDetailResponse?> CreateAsync(CreateTaskRequest request, TaskExternalReference? externalReference = null)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        EnsureDueTimeIsValid(request.DueDate, request.DueTime);

        if (request.ProjectId.HasValue && !await accessService.CanAccessProjectAsync(request.ProjectId.Value, userId))
            return null;

        if (!request.ProjectId.HasValue && !accessService.CanUseInbox)
            throw new BadRequestException("This key is limited to one space: pass a projectId from that space.");

        var (status, statusOption) = await ResolveStatusAsync(
            request.ProjectId, null, request.Status, null, request.StatusOptionId, request.StatusName);

        var tags = NormalizeTags(request.Tags);
        if (request.ProjectId.HasValue && tags.Count > 0)
        {
            tags = (await projectTagRepository.EnsureExistAsync(request.ProjectId.Value, tags)).ToList();
        }
        else if (!request.ProjectId.HasValue)
        {
            tags.Clear();
        }

        var task = new TaskItem
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = request.ProjectId,
            Content = request.Content,
            Description = request.Description,
            IsCompleted = status == TaskStatus.Completed,
            Priority = request.Priority ?? TaskPriority.P3,
            Status = status ?? TaskStatus.NotStarted,
            StatusOptionId = statusOption?.Id,
            StatusOption = statusOption,
            DueDate = request.DueDate,
            DueTime = request.DueTime,
            EstimatedHours = request.EstimatedHours,
            ReminderMinutesBefore = request.ReminderMinutesBefore,
            ReminderDisabled = request.ReminderDisabled ?? false,
            Tags = tags,
            Subtasks = NormalizeSubtasks(request.Subtasks, request.DueDate),
            ExternalSource = externalReference?.Source,
            ExternalId = externalReference?.ExternalId,
            ExternalUrl = externalReference?.Url,
            CreatedAt = DateTimeOffset.UtcNow
        };

        var created = await taskRepository.CreateAsync(task);
        if (created is null) return null;

        var spaceId = await taskRepository.GetSpaceIdForTaskAsync(created);
        await taskActivityService.RecordUserTaskEventAsync(
            TaskActivityEventType.TaskCreated,
            userId,
            created.Id,
            spaceId,
            created.ProjectId,
            new
            {
                title_present = !string.IsNullOrWhiteSpace(created.Content),
                description_present = !string.IsNullOrWhiteSpace(created.Description),
                due_date = created.DueDate,
                due_time = created.DueTime,
                estimated_hours = created.EstimatedHours,
                priority = created.Priority.ToString(),
                status = created.Status.ToString(),
                project_id = created.ProjectId,
                tags_count = created.Tags.Count,
                subtasks_count = created.Subtasks.Count
            });

        await NotifySafelyAsync(
            () => notifier.TaskCreatedAsync(created, spaceId),
            "TaskCreated",
            created.Id);

        return TaskResponseMapper.ToDetailResponse(created);
    }

    public async Task<TaskDetailResponse?> UpdateAsync(Guid id, UpdateTaskRequest request, TaskExternalReference? externalReference = null)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();

        if (!await accessService.CanAccessTaskAsync(id, userId))
            throw new NotFoundException($"Task with id {id} not found");

        var task = await taskRepository.GetByIdAsync(id);
        if (task is null) throw new NotFoundException($"Task with id {id} not found");

        if (request.ProjectId.HasValue && !await accessService.CanAccessProjectAsync(request.ProjectId.Value, userId))
            return null;

        if (request.ClearProject && (request.ProjectId.HasValue || !accessService.CanUseInbox))
            throw new BadRequestException("clearProject cannot be combined with projectId and needs inbox access.");

        var previousSpaceId = await taskRepository.GetSpaceIdForTaskAsync(task);
        var previousContent = task.Content;
        var previousDescription = task.Description;
        var previousPriority = task.Priority;
        var previousDueDate = task.DueDate;
        var previousDueTime = task.DueTime;
        var previousProjectId = task.ProjectId;
        var previousStatus = task.Status;
        var previousTags = task.Tags.ToList();
        var previousReminder = (task.DueDate, task.DueTime, task.ReminderMinutesBefore, task.ReminderDisabled);

        if (request.Content is not null) task.Content = request.Content;
        if (request.Description is not null) task.Description = request.Description;
        if (request.Priority.HasValue) task.Priority = request.Priority.Value;
        if (request.ClearDueDate)
        {
            task.DueDate = null;
            task.DueTime = null;
        }
        else if (request.DueDate.HasValue) task.DueDate = request.DueDate;
        if (request.ClearDueTime) task.DueTime = null;
        else if (request.DueTime.HasValue) task.DueTime = request.DueTime;
        EnsureDueTimeIsValid(task.DueDate, task.DueTime);
        if (request.ClearEstimatedHours) task.EstimatedHours = null;
        else if (request.EstimatedHours.HasValue) task.EstimatedHours = request.EstimatedHours;
        if (request.ClearReminderMinutesBefore) task.ReminderMinutesBefore = null;
        else if (request.ReminderMinutesBefore.HasValue) task.ReminderMinutesBefore = request.ReminderMinutesBefore;
        if (request.ReminderDisabled.HasValue) task.ReminderDisabled = request.ReminderDisabled.Value;
        if (previousReminder != (task.DueDate, task.DueTime, task.ReminderMinutesBefore, task.ReminderDisabled))
            task.ReminderSnoozedUntil = null;
        if (request.ProjectId.HasValue) task.ProjectId = request.ProjectId;
        else if (request.ClearProject) task.ProjectId = null;
        var (requestedStatus, statusOption) = await ResolveStatusAsync(
            task.ProjectId, task, request.Status, request.IsCompleted, request.StatusOptionId, request.StatusName);
        if (requestedStatus.HasValue)
        {
            task.Status = requestedStatus.Value;
            task.IsCompleted = task.Status == TaskStatus.Completed;
        }
        SetStatusOption(task, statusOption);
        if (request.Tags is not null) task.Tags = NormalizeTags(request.Tags);
        if (externalReference?.Url is not null) task.ExternalUrl = externalReference.Url;
        NormalizeSubtaskDueDates(task);

        if (task.ProjectId.HasValue && task.Tags.Count > 0)
        {
            task.Tags = (await projectTagRepository.EnsureExistAsync(task.ProjectId.Value, task.Tags)).ToList();
        }
        else if (!task.ProjectId.HasValue)
        {
            task.Tags.Clear();
        }

        var updated = await taskRepository.UpdateAsync(task);
        if (updated is null) return null;

        var currentSpaceId = await taskRepository.GetSpaceIdForTaskAsync(updated);
        await RecordTaskUpdateActivityAsync(
            userId,
            updated,
            previousSpaceId,
            currentSpaceId,
            previousContent,
            previousDescription,
            previousPriority,
            previousDueDate,
            previousDueTime,
            previousProjectId,
            previousStatus,
            previousTags);

        if (previousSpaceId.HasValue && previousSpaceId != currentSpaceId)
        {
            await NotifySafelyAsync(
                () => notifier.TaskRemovedFromSpaceAsync(updated.Id, previousSpaceId.Value),
                "TaskRemovedFromSpace",
                updated.Id);
        }

        await NotifySafelyAsync(
            () => notifier.TaskUpdatedAsync(updated, currentSpaceId),
            "TaskUpdated",
            updated.Id);

        var loggedMinutes = await timeEntryRepository.GetDurationMinutesForTaskAsync(userId, updated.Id);
        var updatedSubtaskMinutes = await timeEntryRepository.GetDurationMinutesBySubtaskAsync(userId, updated.Id);
        return TaskResponseMapper.ToDetailResponse(updated, loggedMinutes, updatedSubtaskMinutes);
    }

    public async Task<CompleteTaskResponse?> CompleteAsync(Guid id, CompleteTaskRequest request)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();

        if (!await accessService.CanAccessTaskAsync(id, userId))
            throw new NotFoundException($"Task with id {id} not found");

        var task = await taskRepository.GetByIdAsync(id);
        if (task is null) throw new NotFoundException($"Task with id {id} not found");

        var previousSpaceId = await taskRepository.GetSpaceIdForTaskAsync(task);
        var previousContent = task.Content;
        var previousDescription = task.Description;
        var previousPriority = task.Priority;
        var previousDueDate = task.DueDate;
        var previousDueTime = task.DueTime;
        var previousProjectId = task.ProjectId;
        var previousStatus = task.Status;
        var previousTags = task.Tags.ToList();

        if (request.ClearEstimatedHours) task.EstimatedHours = null;
        else if (request.EstimatedHours.HasValue) task.EstimatedHours = request.EstimatedHours;

        var (_, statusOption) = await ResolveStatusAsync(task.ProjectId, task, TaskStatus.Completed, null, null, null);
        task.Status = TaskStatus.Completed;
        task.IsCompleted = true;
        SetStatusOption(task, statusOption);

        TaskTimeEntry? createdEntry = null;
        if (HasTimeEntryInput(request))
        {
            var entryRequest = new CreateTaskTimeEntryRequest(
                null,
                request.WorkDate,
                request.DurationMinutes,
                request.StartAt,
                request.EndAt,
                request.EstimatedHours,
                request.ClearEstimatedHours,
                request.Notes);
            createdEntry = timeEntryService.BuildEntry(userId, task, entryRequest, DateTimeOffset.UtcNow, requireTime: true);
            createdEntry = await timeEntryRepository.CreateAsync(createdEntry);
        }
        else
        {
            task = await taskRepository.UpdateAsync(task) ?? task;
        }

        var currentSpaceId = await taskRepository.GetSpaceIdForTaskAsync(task);
        await RecordTaskUpdateActivityAsync(
            userId,
            task,
            previousSpaceId,
            currentSpaceId,
            previousContent,
            previousDescription,
            previousPriority,
            previousDueDate,
            previousDueTime,
            previousProjectId,
            previousStatus,
            previousTags);

        if (createdEntry is not null)
        {
            await taskActivityService.RecordUserTaskEventAsync(
                TaskActivityEventType.TaskTimeSet,
                userId,
                task.Id,
                currentSpaceId,
                task.ProjectId,
                new
                {
                    time_entry_id = createdEntry.Id,
                    work_date = createdEntry.WorkDate,
                    start_at = createdEntry.StartAt,
                    end_at = createdEntry.EndAt,
                    duration_minutes = createdEntry.DurationMinutes,
                    estimated_hours = createdEntry.EstimatedHours,
                    notes_present = !string.IsNullOrWhiteSpace(createdEntry.Notes)
                });
        }

        await NotifySafelyAsync(
            () => notifier.TaskUpdatedAsync(task, currentSpaceId),
            "TaskUpdated",
            task.Id);

        var loggedMinutes = await timeEntryRepository.GetDurationMinutesForTaskAsync(userId, task.Id);
        return new CompleteTaskResponse(
            TaskResponseMapper.ToDetailResponse(task, loggedMinutes),
            createdEntry is null ? null : timeEntryService.ToResponse(createdEntry));
    }

    public async Task<bool> DeleteAsync(Guid id)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();

        if (!await accessService.CanAccessTaskAsync(id, userId))
            return false;

        var task = await taskRepository.GetByIdAsync(id);
        if (task is null) return false;

        var spaceId = await taskRepository.GetSpaceIdForTaskAsync(task);

        await taskRepository.MoveToTrashAsync(task, DateTimeOffset.UtcNow);

        await taskActivityService.RecordUserTaskEventAsync(
            TaskActivityEventType.TaskDeleted,
            userId,
            task.Id,
            spaceId,
            task.ProjectId,
            new
            {
                due_date = task.DueDate,
                due_time = task.DueTime,
                priority = task.Priority.ToString(),
                status = task.Status.ToString(),
                project_id = task.ProjectId
            });

        await NotifySafelyAsync(
            () => notifier.TaskDeletedAsync(task.Id, task.UserId, spaceId),
            "TaskDeleted",
            task.Id);

        return true;
    }

    public async Task<IEnumerable<TrashedTaskResponse>> GetTrashAsync()
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var tasks = await taskRepository.GetTrashForUserAsync(userId);
        var loggedMinutes = await timeEntryRepository.GetDurationMinutesByTaskIdsAsync(
            userId,
            tasks.Select(task => task.Id).ToArray(),
            includeTrashedTasks: true);
        return tasks.Select(task => new TrashedTaskResponse(
            TaskResponseMapper.ToListResponse(task, GetLoggedMinutes(loggedMinutes, task.Id)),
            task.DeletedAt!.Value));
    }

    public async Task<TaskDetailResponse?> RestoreAsync(Guid id)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var task = await taskRepository.GetTrashedByIdAsync(id);
        if (task is null || !await accessService.CanAccessTaskAsync(task, userId))
            return null;

        if (task.ExternalSource is not null
            && task.ExternalId is not null
            && await taskRepository.FindIdByExternalReferenceAsync(task.UserId, task.ExternalSource, task.ExternalId) is not null)
            throw ExternalReferenceTaken(task);

        var occurrences = await taskRepository.RestoreAsync(task) ?? throw ExternalReferenceTaken(task);

        var spaceId = await taskRepository.GetSpaceIdForTaskAsync(task);
        await taskActivityService.RecordUserTaskEventAsync(
            TaskActivityEventType.TaskRestored,
            userId,
            task.Id,
            spaceId,
            task.ProjectId,
            new
            {
                due_date = task.DueDate,
                due_time = task.DueTime,
                priority = task.Priority.ToString(),
                status = task.Status.ToString(),
                project_id = task.ProjectId,
                restored_occurrences_count = occurrences.Count
            });

        await NotifySafelyAsync(
            () => notifier.TaskCreatedAsync(task, spaceId),
            "TaskCreated",
            task.Id);

        foreach (var projectOccurrences in occurrences.GroupBy(occurrence => occurrence.ProjectId))
        {
            var occurrenceSpaceId = projectOccurrences.Key == task.ProjectId
                ? spaceId
                : await taskRepository.GetSpaceIdForTaskAsync(projectOccurrences.First());
            foreach (var occurrence in projectOccurrences)
            {
                await NotifySafelyAsync(
                    () => notifier.TaskCreatedAsync(occurrence, occurrenceSpaceId),
                    "TaskCreated",
                    occurrence.Id);
            }
        }

        var loggedMinutes = await timeEntryRepository.GetDurationMinutesForTaskAsync(userId, task.Id);
        var subtaskMinutes = await timeEntryRepository.GetDurationMinutesBySubtaskAsync(userId, task.Id);
        return TaskResponseMapper.ToDetailResponse(task, loggedMinutes, subtaskMinutes);
    }

    private static ConflictException ExternalReferenceTaken(TaskItem task) =>
        new($"Another task is already linked to {task.ExternalSource}/{task.ExternalId}.");

    private static List<string> NormalizeTags(IReadOnlyCollection<string>? tags)
    {
        if (tags is null) return new List<string>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in tags)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var trimmed = raw.Trim();
            if (seen.Add(trimmed)) result.Add(trimmed);
        }
        return result;
    }

    private static TaskStatus? ResolveRequestedStatus(TaskStatus current, TaskStatus? status, bool? isCompleted)
    {
        if (status.HasValue && isCompleted.HasValue && (status.Value == TaskStatus.Completed) != isCompleted.Value)
            throw new BadRequestException("Status and isCompleted contradict each other.");

        if (status.HasValue) return status;
        if (isCompleted is null) return null;
        if (isCompleted.Value) return TaskStatus.Completed;

        return current == TaskStatus.Completed ? TaskStatus.NotStarted : null;
    }

    /// <summary>The category to set (null keeps it) and the custom status of a task in the given project.</summary>
    private async Task<(TaskStatus? Status, TaskStatusOption? Option)> ResolveStatusAsync(
        Guid? projectId,
        TaskItem? current,
        TaskStatus? status,
        bool? isCompleted,
        Guid? statusOptionId,
        string? statusName)
    {
        var options = await GetStatusOptionsAsync(projectId);
        if (statusOptionId.HasValue || statusName is not null)
        {
            var option = FindStatusOption(options, statusOptionId, statusName);
            if ((status.HasValue && status.Value != option.Category)
                || (isCompleted.HasValue && isCompleted.Value != (option.Category == TaskStatus.Completed)))
                throw new BadRequestException("Pola status i isCompleted są sprzeczne z wybranym statusem zadania.");
            return (option.Category, option);
        }

        var currentStatus = current?.Status ?? TaskStatus.NotStarted;
        var requested = ResolveRequestedStatus(currentStatus, status, isCompleted);
        if (options is null) return (requested, null);

        var category = requested ?? currentStatus;
        var currentOption = current?.StatusOption;
        var keepsCurrent = currentOption is not null
            && currentOption.Category == category
            && options.Any(candidate => candidate.Id == currentOption.Id);
        return (requested, keepsCurrent ? currentOption : TaskStatusOptionResolver.Remap(currentOption, category, options));
    }

    private async Task<IReadOnlyList<TaskStatusOption>?> GetStatusOptionsAsync(Guid? projectId)
    {
        if (projectId is not Guid id) return null;
        var templateId = (await projectRepository.GetByIdAsync(id))?.TaskStatusTemplateId;
        return templateId is Guid template ? (await taskStatusTemplateRepository.GetAsync(template))?.Statuses : null;
    }

    private static TaskStatusOption FindStatusOption(
        IReadOnlyList<TaskStatusOption>? options,
        Guid? statusOptionId,
        string? statusName)
    {
        if (statusOptionId.HasValue && statusName is not null)
            throw new BadRequestException("Podaj statusOptionId albo statusName, nie oba.");

        var name = statusName?.Trim();
        var option = options?.FirstOrDefault(candidate => statusOptionId.HasValue
            ? candidate.Id == statusOptionId.Value
            : string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
        return option ?? throw new BadRequestException("Projekt nie ma takiego statusu zadania.");
    }

    private static void SetStatusOption(TaskItem task, TaskStatusOption? option)
    {
        task.StatusOption = option;
        task.StatusOptionId = option?.Id;
    }

    private static void EnsureDueTimeIsValid(DateOnly? dueDate, TimeOnly? dueTime)
    {
        if (!dueTime.HasValue) return;

        if (!dueDate.HasValue)
            throw new BadRequestException("A due date is required when setting a due time.");

        if (dueTime.Value.ToTimeSpan().Ticks % TimeSpan.TicksPerMinute != 0)
            throw new BadRequestException("Due time must use whole minutes.");
    }

    private static List<TaskSubtask> NormalizeSubtasks(IReadOnlyCollection<TaskSubtaskRequest>? subtasks, DateOnly? taskDueDate)
    {
        if (subtasks is null) return new List<TaskSubtask>();

        var result = new List<TaskSubtask>();
        var index = 0;
        foreach (var raw in subtasks)
        {
            if (string.IsNullOrWhiteSpace(raw.Content))
            {
                index++;
                continue;
            }

            var id = Guid.TryParse(raw.Id, out var parsedId) ? parsedId : Guid.NewGuid();
            var status = ResolveSubtaskStatus(raw);
            EnsureSubtaskDueDateFitsTask(taskDueDate, raw.DueDate);

            result.Add(new TaskSubtask
            {
                Id = id,
                Content = raw.Content.Trim(),
                Description = string.IsNullOrWhiteSpace(raw.Description) ? null : raw.Description,
                IsCompleted = status == TaskStatus.Completed,
                Status = status,
                DueDate = raw.DueDate,
                EstimatedHours = raw.ClearEstimatedHours ? null : raw.EstimatedHours,
                SortOrder = raw.SortOrder ?? index,
                CreatedAt = DateTimeOffset.UtcNow
            });
            index++;
        }

        return result;
    }

    private static TaskStatus ResolveSubtaskStatus(TaskSubtaskRequest request) =>
        request.Status ?? (request.IsCompleted ? TaskStatus.Completed : TaskStatus.NotStarted);

    private static void EnsureSubtaskDueDateFitsTask(DateOnly? taskDueDate, DateOnly? subtaskDueDate)
    {
        if (taskDueDate.HasValue && subtaskDueDate.HasValue && subtaskDueDate.Value > taskDueDate.Value)
        {
            throw new BadRequestException("Subtask due date cannot be later than task due date.");
        }
    }

    private static void NormalizeSubtaskDueDates(TaskItem task)
    {
        if (!task.DueDate.HasValue) return;

        foreach (var subtask in task.Subtasks.Where(subtask => subtask.DueDate.HasValue && subtask.DueDate.Value > task.DueDate.Value))
        {
            subtask.DueDate = task.DueDate.Value;
        }
    }

    private async Task RecordTaskUpdateActivityAsync(
        Guid userId,
        TaskItem updated,
        Guid? previousSpaceId,
        Guid? currentSpaceId,
        string previousContent,
        string? previousDescription,
        TaskPriority previousPriority,
        DateOnly? previousDueDate,
        TimeOnly? previousDueTime,
        Guid? previousProjectId,
        TaskStatus previousStatus,
        IReadOnlyCollection<string> previousTags)
    {
        if (updated.Content != previousContent)
        {
            await taskActivityService.RecordUserTaskEventAsync(
                TaskActivityEventType.TaskTitleChanged,
                userId,
                updated.Id,
                currentSpaceId,
                updated.ProjectId,
                new
                {
                    previous_title_present = !string.IsNullOrWhiteSpace(previousContent),
                    new_title_present = !string.IsNullOrWhiteSpace(updated.Content)
                });
        }

        if (updated.Description != previousDescription)
        {
            await taskActivityService.RecordUserTaskEventAsync(
                TaskActivityEventType.TaskDescriptionChanged,
                userId,
                updated.Id,
                currentSpaceId,
                updated.ProjectId,
                new
                {
                    previous_description_present = !string.IsNullOrWhiteSpace(previousDescription),
                    new_description_present = !string.IsNullOrWhiteSpace(updated.Description)
                });
        }

        if (updated.Priority != previousPriority)
        {
            await taskActivityService.RecordUserTaskEventAsync(
                TaskActivityEventType.TaskPriorityChanged,
                userId,
                updated.Id,
                currentSpaceId,
                updated.ProjectId,
                new
                {
                    previous_priority = previousPriority.ToString(),
                    new_priority = updated.Priority.ToString()
                });
        }

        if (updated.DueDate != previousDueDate)
        {
            var eventType = (previousDueDate.HasValue, updated.DueDate.HasValue) switch
            {
                (false, true) => TaskActivityEventType.TaskDueDateSet,
                (true, false) => TaskActivityEventType.TaskDueDateRemoved,
                _ => TaskActivityEventType.TaskDueDateChanged
            };

            await taskActivityService.RecordUserTaskEventAsync(
                eventType,
                userId,
                updated.Id,
                currentSpaceId,
                updated.ProjectId,
                new
                {
                    previous_due_date = previousDueDate,
                    new_due_date = updated.DueDate
                });

            if (previousDueDate.HasValue && updated.DueDate.HasValue && updated.DueDate.Value > previousDueDate.Value)
            {
                await taskActivityService.RecordUserTaskEventAsync(
                    TaskActivityEventType.TaskPostponed,
                    userId,
                    updated.Id,
                    currentSpaceId,
                    updated.ProjectId,
                    new
                    {
                        previous_due_date = previousDueDate,
                        new_due_date = updated.DueDate,
                        postponed_by_days = updated.DueDate.Value.DayNumber - previousDueDate.Value.DayNumber
                    });
            }
        }

        if (updated.DueTime != previousDueTime)
        {
            var eventType = (previousDueTime.HasValue, updated.DueTime.HasValue) switch
            {
                (false, true) => TaskActivityEventType.TaskTimeSet,
                (true, false) => TaskActivityEventType.TaskTimeRemoved,
                _ => TaskActivityEventType.TaskTimeChanged
            };

            await taskActivityService.RecordUserTaskEventAsync(
                eventType,
                userId,
                updated.Id,
                currentSpaceId,
                updated.ProjectId,
                new
                {
                    previous_due_time = previousDueTime,
                    new_due_time = updated.DueTime,
                    due_date = updated.DueDate,
                    source = "task_due_time"
                });
        }

        if (updated.ProjectId != previousProjectId)
        {
            await taskActivityService.RecordUserTaskEventAsync(
                TaskActivityEventType.TaskProjectChanged,
                userId,
                updated.Id,
                currentSpaceId,
                updated.ProjectId,
                new
                {
                    previous_project_id = previousProjectId,
                    new_project_id = updated.ProjectId,
                    previous_space_id = previousSpaceId,
                    new_space_id = currentSpaceId
                });
        }

        if (!TagListsEqual(previousTags, updated.Tags))
        {
            var previousSet = new HashSet<string>(previousTags, StringComparer.Ordinal);
            var currentSet = new HashSet<string>(updated.Tags, StringComparer.Ordinal);
            var added = updated.Tags.Where(t => !previousSet.Contains(t)).ToArray();
            var removed = previousTags.Where(t => !currentSet.Contains(t)).ToArray();

            await taskActivityService.RecordUserTaskEventAsync(
                TaskActivityEventType.TaskTagsChanged,
                userId,
                updated.Id,
                currentSpaceId,
                updated.ProjectId,
                new
                {
                    previous_tags = previousTags,
                    new_tags = updated.Tags,
                    added_tags = added,
                    removed_tags = removed
                });
        }

        if (updated.Status != previousStatus)
        {
            if (updated.Status == TaskStatus.Completed)
            {
                await taskActivityService.RecordUserTaskEventAsync(
                    TaskActivityEventType.TaskCompleted,
                    userId,
                    updated.Id,
                    currentSpaceId,
                    updated.ProjectId,
                    new
                    {
                        previous_status = previousStatus.ToString(),
                        new_status = updated.Status.ToString(),
                        due_date = updated.DueDate,
                        was_overdue = updated.DueDate.HasValue && updated.DueDate.Value < DateOnly.FromDateTime(DateTime.UtcNow)
                    });
            }
            else if (previousStatus == TaskStatus.Completed)
            {
                await taskActivityService.RecordUserTaskEventAsync(
                    TaskActivityEventType.TaskReopened,
                    userId,
                    updated.Id,
                    currentSpaceId,
                    updated.ProjectId,
                    new
                    {
                        previous_status = previousStatus.ToString(),
                        new_status = updated.Status.ToString()
                    });
            }
        }
    }

    private static bool TagListsEqual(IReadOnlyCollection<string> a, IReadOnlyCollection<string> b)
    {
        if (a.Count != b.Count) return false;
        using var ea = a.GetEnumerator();
        using var eb = b.GetEnumerator();
        while (ea.MoveNext() && eb.MoveNext())
        {
            if (!string.Equals(ea.Current, eb.Current, StringComparison.Ordinal)) return false;
        }
        return true;
    }

    private static bool HasTimeEntryInput(CompleteTaskRequest request) =>
        request.DurationMinutes.HasValue || request.StartAt.HasValue || request.EndAt.HasValue;

    private static int GetLoggedMinutes(IReadOnlyDictionary<Guid, int> loggedMinutes, Guid taskId) =>
        loggedMinutes.TryGetValue(taskId, out var minutes) ? minutes : 0;

    private async Task NotifySafelyAsync(Func<Task> publish, string eventName, Guid taskId)
    {
        try
        {
            await publish();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SignalR publish failed for event {EventName} and task {TaskId}.", eventName, taskId);
        }
    }
}

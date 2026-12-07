using System.ComponentModel.DataAnnotations;
using Mindflow.Api.Models.Enums;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Models.Dtos;

public record CreateTaskRequest(
    [Required, MaxLength(1000)] string Content,
    [MaxLength(10000)] string? Description,
    TaskPriority? Priority,
    TaskStatus? Status,
    DateOnly? DueDate,
    TimeOnly? DueTime,
    [Range(0.01, 1000)] decimal? EstimatedHours,
    Guid? ProjectId,
    IReadOnlyCollection<string>? Tags,
    IReadOnlyCollection<TaskSubtaskRequest>? Subtasks,
    [Range(0, 10080)] int? ReminderMinutesBefore = null,
    bool? ReminderDisabled = null,
    Guid? StatusOptionId = null,
    string? StatusName = null);

public record UpdateTaskRequest(
    [MaxLength(1000)] string? Content,
    [MaxLength(10000)] string? Description,
    TaskPriority? Priority,
    TaskStatus? Status,
    DateOnly? DueDate,
    bool ClearDueDate,
    TimeOnly? DueTime,
    bool ClearDueTime,
    [Range(0.01, 1000)] decimal? EstimatedHours,
    bool ClearEstimatedHours,
    Guid? ProjectId,
    IReadOnlyCollection<string>? Tags,
    bool? IsCompleted = null,
    [Range(0, 10080)] int? ReminderMinutesBefore = null,
    bool ClearReminderMinutesBefore = false,
    bool? ReminderDisabled = null,
    bool ClearProject = false,
    Guid? StatusOptionId = null,
    string? StatusName = null);

public record TaskExternalReference(string Source, string ExternalId, string? Url);

public record TaskSubtaskRequest(
    string? Id,
    [MaxLength(1000)] string Content,
    bool IsCompleted,
    TaskStatus? Status,
    [Range(0.01, 1000)] decimal? EstimatedHours,
    bool ClearEstimatedHours,
    [MaxLength(10000)] string? Description,
    DateOnly? DueDate,
    int? SortOrder);

public record UpdateTaskRecurrenceRequest(
    bool IsEnabled,
    TaskRecurrenceFrequency Frequency,
    [Range(1, 365)] int Interval,
    DateOnly StartDate,
    DateOnly? EndDate,
    IReadOnlyCollection<int>? DaysOfWeek,
    [Range(1, 31)] int? DayOfMonth,
    [Range(1, 12)] int? MonthOfYear,
    TimeOnly? DueTime,
    bool NotificationsEnabled,
    [Range(1, 10080)] int ReminderMinutesBefore,
    TimeOnly? NotificationWindowStart,
    TimeOnly? NotificationWindowEnd,
    TimeOnly? ReminderTime = null,
    IReadOnlyCollection<string>? ReminderChannels = null);

public record TaskRecurrenceResponse(
    bool IsEnabled,
    TaskRecurrenceFrequency Frequency,
    int Interval,
    DateOnly StartDate,
    DateOnly? EndDate,
    IReadOnlyCollection<int> DaysOfWeek,
    int? DayOfMonth,
    int? MonthOfYear,
    TimeOnly? DueTime,
    bool NotificationsEnabled,
    int ReminderMinutesBefore,
    TimeOnly? NotificationWindowStart,
    TimeOnly? NotificationWindowEnd,
    TimeOnly? ReminderTime,
    IReadOnlyList<string> ReminderChannels);

public record RecurringTaskPreviewResponse(
    Guid RecurringTaskId,
    DateOnly OccurrenceDate,
    string Content,
    TaskPriority Priority,
    Guid? ProjectId,
    TimeOnly? DueTime);

public record ReorderTaskSubtasksRequest(IReadOnlyCollection<Guid> SubtaskIds);

public record TaskSubtaskResponse(
    Guid Id,
    string Content,
    bool IsCompleted,
    TaskStatus Status,
    string? Description,
    DateOnly? DueDate,
    decimal? EstimatedHours,
    int LoggedMinutes,
    int SortOrder,
    DateTimeOffset CreatedAt);

public record TaskListResponse(
    Guid Id,
    string Content,
    bool IsCompleted,
    TaskPriority Priority,
    TaskStatus Status,
    DateOnly? DueDate,
    TimeOnly? DueTime,
    decimal? EstimatedHours,
    int LoggedMinutes,
    Guid? ProjectId,
    IReadOnlyCollection<string> Tags,
    decimal? SubtasksEstimatedHours,
    int SubtasksLoggedMinutes,
    int SubtaskCompletedCount,
    int SubtaskTotalCount,
    int SubtaskDueCount,
    IReadOnlyCollection<TaskSubtaskResponse> DueSubtasks,
    IReadOnlyCollection<TaskSubtaskResponse> Subtasks,
    bool IsRecurringTemplate,
    Guid? RecurringTaskId,
    DateOnly? RecurrenceOccurrenceDate,
    TaskRecurrenceResponse? Recurrence,
    string? ExternalSource,
    string? ExternalId,
    string? ExternalUrl,
    int? ReminderMinutesBefore,
    bool ReminderDisabled,
    DateTimeOffset CreatedAt,
    Guid? StatusOptionId,
    string? StatusName,
    string? StatusColor);

/// <summary>A task list item that sits in the trash.</summary>
public record TrashedTaskResponse : TaskListResponse
{
    public TrashedTaskResponse(TaskListResponse task, DateTimeOffset deletedAt) : base(task) => DeletedAt = deletedAt;

    public DateTimeOffset DeletedAt { get; init; }
}

public record TaskDetailResponse(
    Guid Id,
    string Content,
    string? Description,
    bool IsCompleted,
    TaskPriority Priority,
    TaskStatus Status,
    DateOnly? DueDate,
    TimeOnly? DueTime,
    decimal? EstimatedHours,
    int LoggedMinutes,
    Guid? ProjectId,
    IReadOnlyCollection<string> Tags,
    decimal? SubtasksEstimatedHours,
    int SubtasksLoggedMinutes,
    int SubtaskCompletedCount,
    int SubtaskTotalCount,
    int SubtaskDueCount,
    IReadOnlyCollection<TaskSubtaskResponse> DueSubtasks,
    IReadOnlyCollection<TaskSubtaskResponse> Subtasks,
    bool IsRecurringTemplate,
    Guid? RecurringTaskId,
    DateOnly? RecurrenceOccurrenceDate,
    TaskRecurrenceResponse? Recurrence,
    string? ExternalSource,
    string? ExternalId,
    string? ExternalUrl,
    int? ReminderMinutesBefore,
    bool ReminderDisabled,
    DateTimeOffset CreatedAt,
    Guid? StatusOptionId,
    string? StatusName,
    string? StatusColor);

public record CreateTaskReminderRequest(
    [Required] DateTimeOffset? RemindAt,
    [Required] IReadOnlyList<string>? Channels);

public record TaskReminderResponse(
    Guid Id,
    DateTimeOffset RemindAt,
    IReadOnlyList<string> Channels,
    DateTimeOffset? SentAt);

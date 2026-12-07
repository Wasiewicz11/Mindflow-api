using Mindflow.Api.Models;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services.Reminders;

/// <summary>A reminder to send now; without a due time <see cref="DueAt"/> is the snoozed moment.</summary>
public record DueReminder(DateTimeOffset DueAt, DateTimeOffset RemindAt, int MinutesBefore, bool IsSnoozed, string DeliveryKey, bool HasDueTime = true);

public static class ReminderSchedule
{
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(15);

    public static int? ResolveMinutesBefore(TaskItem task, NotificationSettings settings)
    {
        if (task.ReminderDisabled) return null;
        if (task.ReminderMinutesBefore is int own) return own;
        return settings.BlockRemindersEnabled ? settings.BlockReminderMinutes : null;
    }

    public static DueReminder? FindDue(TaskItem task, NotificationSettings settings, TimeZoneInfo timeZone, DateTimeOffset now)
    {
        if (!settings.Enabled) return null;
        if (task.IsCompleted || task.Status == TaskStatus.Completed) return null;
        var dueAt = task.DueDate is DateOnly dueDate && task.DueTime is TimeOnly dueTime
            ? LocalTime.ToUtc(dueDate, dueTime, timeZone)
            : null;

        if (task.ReminderSnoozedUntil is DateTimeOffset snoozedUntil)
        {
            return IsInWindow(snoozedUntil, now)
                ? new DueReminder(dueAt ?? snoozedUntil, snoozedUntil, task.ReminderMinutesBefore ?? 0, true,
                    $"task:{task.Id:N}:snooze:{snoozedUntil.UtcTicks}", dueAt is not null)
                : null;
        }

        if (task.ReminderDisabled || dueAt is null) return null;
        var date = task.DueDate!.Value;
        var time = task.DueTime!.Value;

        var minutes = ResolveMinutesBefore(task, settings);
        if (minutes is null) return null;

        var remindAt = dueAt.Value.AddMinutes(-minutes.Value);
        return IsInWindow(remindAt, now)
            ? new DueReminder(dueAt.Value, remindAt, minutes.Value, false,
                $"task:{task.Id:N}:{date:yyyy-MM-dd}:{time:HH\\:mm}:r{minutes.Value}")
            : null;
    }

    private static bool IsInWindow(DateTimeOffset moment, DateTimeOffset now) =>
        moment <= now && now < moment + Grace;
}

using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Models;
using Npgsql;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services.Reminders;

public interface IRecurringReminderJob
{
    Task<int> SendDueAsync(DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>Sends the reminder configured on a series for each open occurrence, once, through the series' channels.</summary>
public class RecurringReminderJob(
    MindflowDbContext db,
    IReminderDispatcher dispatcher,
    IReminderActionTokens tokens,
    IConfiguration configuration,
    ILogger<RecurringReminderJob> logger) : IRecurringReminderJob
{
    private static readonly TimeSpan TokenLifetimeAfterDue = TimeSpan.FromDays(2);

    public static string DeliveryKey(Guid seriesId, DateOnly occurrenceDate) =>
        $"recurrence:{seriesId:N}:{occurrenceDate:yyyy-MM-dd}:reminder";

    public static DateTimeOffset? RemindAt(TaskRecurrence recurrence, DateOnly date, TimeOnly? dueTime, TimeZoneInfo timeZone)
    {
        if (recurrence.ReminderTime is TimeOnly at) return LocalTime.ToUtc(date, at, timeZone);
        if (dueTime is not TimeOnly time) return null;
        return LocalTime.ToUtc(date, time, timeZone)?.AddMinutes(-recurrence.ReminderMinutesBefore);
    }

    public static bool IsWithinWindow(TimeOnly localTime, TimeOnly? start, TimeOnly? end)
    {
        if (!start.HasValue || !end.HasValue) return true;
        if (start <= end) return localTime >= start && localTime <= end;
        return localTime >= start || localTime <= end;
    }

    public async Task<int> SendDueAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        now = now.ToUniversalTime();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var from = today.AddDays(-2);
        var to = today.AddDays(9);
        var occurrences = await db.Tasks
            .AsNoTracking()
            .Include(task => task.RecurringTask!)
                .ThenInclude(template => template.Recurrence)
            .Where(task => task.RecurringTaskId.HasValue
                           && !task.IsCompleted
                           && task.Status != TaskStatus.Completed
                           && task.DueDate.HasValue
                           && task.DueDate.Value >= from
                           && task.DueDate.Value <= to
                           && task.RecurringTask!.Recurrence != null
                           && task.RecurringTask.Recurrence.IsEnabled
                           && task.RecurringTask.Recurrence.NotificationsEnabled)
            .ToListAsync(ct);
        if (occurrences.Count == 0) return 0;

        var userIds = occurrences.Select(task => task.UserId).Distinct().ToArray();
        var timeZones = await db.Users.AsNoTracking()
            .Where(user => userIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.TimeZone, ct);
        var settingsByUser = await db.NotificationSettings.AsNoTracking()
            .Where(settings => userIds.Contains(settings.UserId))
            .ToDictionaryAsync(settings => settings.UserId, ct);

        var sent = 0;
        foreach (var task in occurrences)
        {
            var recurrence = task.RecurringTask!.Recurrence!;
            var settings = settingsByUser.GetValueOrDefault(task.UserId) ?? new NotificationSettings();
            if (!settings.Enabled) continue;

            var timeZone = ResolveTimeZone(timeZones.GetValueOrDefault(task.UserId));
            var date = task.DueDate!.Value;
            var remindAt = RemindAt(recurrence, date, task.DueTime, timeZone);
            if (remindAt is null || remindAt > now || now >= remindAt + ReminderSchedule.Grace) continue;
            var localRemind = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(remindAt.Value, timeZone).DateTime);
            if (!IsWithinWindow(localRemind, recurrence.NotificationWindowStart, recurrence.NotificationWindowEnd)) continue;

            var deliveryKey = DeliveryKey(task.RecurringTaskId!.Value, task.RecurrenceOccurrenceDate ?? date);
            var alreadySent = await db.PushNotificationDeliveries.AsNoTracking()
                .AnyAsync(delivery => delivery.UserId == task.UserId && delivery.DeliveryKey == deliveryKey, ct);
            if (alreadySent) continue;

            var dueAt = task.DueTime is TimeOnly dueTime ? LocalTime.ToUtc(date, dueTime, timeZone) : null;
            var text = recurrence.ReminderTime is null && dueAt is not null
                ? ReminderText.Build(task.Content, new DueReminder(dueAt.Value, remindAt.Value, recurrence.ReminderMinutesBefore, false, deliveryKey), timeZone, now)
                : ReminderText.BuildCustom(task.Content, remindAt.Value, date, dueAt, timeZone, now);
            var anchor = dueAt ?? remindAt.Value;
            var message = new ReminderMessage(
                Guid.NewGuid(),
                task.UserId,
                task.Id,
                text.Title,
                text.Body,
                text.LocalDue,
                anchor,
                ReminderLinks.TaskUrl(configuration, task.Id),
                tokens.Create(task.Id, task.UserId, (anchor > now ? anchor : now) + TokenLifetimeAfterDue));

            var delivered = await dispatcher.DispatchAsync(message, ReminderChannelNames.ToNames(recurrence.ReminderChannels), ct);
            if (delivered.Count == 0) continue;

            if (await RecordDeliveryAsync(task.UserId, deliveryKey, now, ct)) sent++;
        }

        return sent;
    }

    private async Task<bool> RecordDeliveryAsync(Guid userId, string deliveryKey, DateTimeOffset now, CancellationToken ct)
    {
        var delivery = new PushNotificationDelivery
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            DeliveryKey = deliveryKey,
            SentAt = now
        };
        db.PushNotificationDeliveries.Add(delivery);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException exception)
        {
            db.Entry(delivery).State = EntityState.Detached;
            if (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) return false;
            logger.LogWarning(exception, "Recording series reminder delivery {DeliveryKey} failed.", deliveryKey);
            return false;
        }
    }

    private TimeZoneInfo ResolveTimeZone(string? timeZone)
    {
        if (string.IsNullOrWhiteSpace(timeZone)) return TimeZoneInfo.Utc;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            logger.LogWarning("Unknown time zone {TimeZone}; using UTC for reminders.", timeZone);
            return TimeZoneInfo.Utc;
        }
    }
}

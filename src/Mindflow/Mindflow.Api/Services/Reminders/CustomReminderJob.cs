using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Models;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services.Reminders;

public interface ICustomReminderJob
{
    Task<int> SendDueAsync(DateTimeOffset now, CancellationToken ct = default);
}

/// <summary>Sends due custom reminders at most once each, through the channels chosen for them.</summary>
public class CustomReminderJob(
    MindflowDbContext db,
    IReminderDispatcher dispatcher,
    IReminderActionTokens tokens,
    IConfiguration configuration,
    ILogger<CustomReminderJob> logger) : ICustomReminderJob
{
    public static readonly TimeSpan MaxDelay = TimeSpan.FromHours(24);
    private const int BatchSize = 500;
    private static readonly TimeSpan TokenLifetimeAfterDue = TimeSpan.FromDays(2);

    public async Task<int> SendDueAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        now = now.ToUniversalTime();
        var due = await db.TaskReminders.AsNoTracking()
            .Where(reminder => reminder.SentAt == null && reminder.RemindAt <= now)
            .OrderBy(reminder => reminder.RemindAt)
            .Take(BatchSize)
            .ToListAsync(ct);
        if (due.Count == 0) return 0;

        var taskIds = due.Select(reminder => reminder.TaskId).Distinct().ToArray();
        var userIds = due.Select(reminder => reminder.UserId).Distinct().ToArray();
        var tasks = await db.Tasks.IgnoreQueryFilters().AsNoTracking()
            .Where(task => taskIds.Contains(task.Id))
            .ToDictionaryAsync(task => task.Id, ct);
        var timeZones = await db.Users.AsNoTracking()
            .Where(user => userIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.TimeZone, ct);
        var settingsByUser = await db.NotificationSettings.AsNoTracking()
            .Where(settings => userIds.Contains(settings.UserId))
            .ToDictionaryAsync(settings => settings.UserId, ct);

        var sent = 0;
        foreach (var reminder in due)
        {
            if (!await ClaimAsync(reminder.Id, now, ct)) continue;

            var task = tasks.GetValueOrDefault(reminder.TaskId);
            if (task is null || task.DeletedAt is not null || task.IsCompleted || task.Status == TaskStatus.Completed) continue;
            if (reminder.RemindAt < now - MaxDelay) continue;
            var settings = settingsByUser.GetValueOrDefault(reminder.UserId) ?? new NotificationSettings();
            if (!settings.Enabled) continue;

            var timeZone = ResolveTimeZone(timeZones.GetValueOrDefault(reminder.UserId));
            var dueAt = task.DueDate is DateOnly date && task.DueTime is TimeOnly time ? LocalTime.ToUtc(date, time, timeZone) : null;
            var text = ReminderText.BuildCustom(task.Content, reminder.RemindAt, task.DueDate, dueAt, timeZone, now);
            var anchor = dueAt ?? reminder.RemindAt;
            var message = new ReminderMessage(
                Guid.NewGuid(),
                reminder.UserId,
                task.Id,
                text.Title,
                text.Body,
                text.LocalDue,
                anchor,
                ReminderLinks.TaskUrl(configuration, task.Id),
                tokens.Create(task.Id, reminder.UserId, (anchor > now ? anchor : now) + TokenLifetimeAfterDue));

            var delivered = await dispatcher.DispatchAsync(message, ReminderChannelNames.ToNames(reminder.Channels), ct);
            if (delivered.Count > 0) sent++;
        }

        return sent;
    }

    private async Task<bool> ClaimAsync(Guid reminderId, DateTimeOffset now, CancellationToken ct) =>
        await db.TaskReminders
            .Where(reminder => reminder.Id == reminderId && reminder.SentAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(reminder => reminder.SentAt, now), ct) == 1;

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

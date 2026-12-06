using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Exceptions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;

namespace Mindflow.Api.Services.Reminders;

public interface ICustomReminderService
{
    Task<IReadOnlyList<TaskReminderResponse>?> ListAsync(Guid userId, Guid taskId, CancellationToken ct);
    Task<TaskReminderResponse?> CreateAsync(Guid userId, Guid taskId, CreateTaskReminderRequest request, CancellationToken ct);
    Task<bool> DeleteAsync(Guid userId, Guid taskId, Guid reminderId, CancellationToken ct);
}

public class CustomReminderService(MindflowDbContext db, IAccessService accessService) : ICustomReminderService
{
    private static readonly TimeSpan PastTolerance = TimeSpan.FromMinutes(1);

    public async Task<IReadOnlyList<TaskReminderResponse>?> ListAsync(Guid userId, Guid taskId, CancellationToken ct)
    {
        if (!await accessService.CanAccessTaskAsync(taskId, userId)) return null;

        var reminders = await db.TaskReminders.AsNoTracking()
            .Where(reminder => reminder.TaskId == taskId && reminder.UserId == userId)
            .OrderBy(reminder => reminder.RemindAt)
            .ThenBy(reminder => reminder.CreatedAt)
            .ToListAsync(ct);
        return reminders.Select(ToResponse).ToList();
    }

    public async Task<TaskReminderResponse?> CreateAsync(Guid userId, Guid taskId, CreateTaskReminderRequest request, CancellationToken ct)
    {
        if (!await accessService.CanAccessTaskAsync(taskId, userId)) return null;

        if (!ReminderChannelNames.TryParse(request.Channels, out var channels))
            throw new BadRequestException("Wybierz co najmniej jeden kanał: app, push, email lub telegram.");
        if (request.RemindAt is not DateTimeOffset remindAt)
            throw new BadRequestException("Podaj datę i godzinę przypomnienia.");

        var now = DateTimeOffset.UtcNow;
        if (remindAt < now - PastTolerance)
            throw new BadRequestException("Przypomnienie nie może być w przeszłości.");
        if (await db.TaskRecurrences.AnyAsync(recurrence => recurrence.TaskId == taskId && recurrence.IsEnabled, ct))
            throw new BadRequestException("Szablon serii nie ma przypomnień własnych. Ustaw je przy konkretnym wystąpieniu.");

        var reminder = new TaskReminder
        {
            Id = Guid.NewGuid(),
            TaskId = taskId,
            UserId = userId,
            RemindAt = remindAt.ToUniversalTime(),
            Channels = channels,
            CreatedAt = now
        };
        db.TaskReminders.Add(reminder);
        await db.SaveChangesAsync(ct);
        return ToResponse(reminder);
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid taskId, Guid reminderId, CancellationToken ct)
    {
        if (!await accessService.CanAccessTaskAsync(taskId, userId)) return false;

        var deleted = await db.TaskReminders
            .Where(reminder => reminder.Id == reminderId && reminder.TaskId == taskId && reminder.UserId == userId)
            .ExecuteDeleteAsync(ct);
        return deleted > 0;
    }

    private static TaskReminderResponse ToResponse(TaskReminder reminder) =>
        new(reminder.Id, reminder.RemindAt, ReminderChannelNames.ToNames(reminder.Channels), reminder.SentAt);
}

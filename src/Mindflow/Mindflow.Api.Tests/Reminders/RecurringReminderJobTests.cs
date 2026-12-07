using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Reminders;
using Mindflow.Api.Tests.Infrastructure;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Tests.Reminders;

public class RecurringReminderJobTests(CustomReminderJobFactory factory) : IClassFixture<CustomReminderJobFactory>
{
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
    private static long chatSeed = Random.Shared.NextInt64(6_000_000_000, 7_000_000_000);

    private static DateTimeOffset JobNow()
    {
        var now = DateTimeOffset.UtcNow.AddDays(3);
        return new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMinute, TimeSpan.Zero);
    }

    private static (DateOnly Date, TimeOnly Time) Local(DateTimeOffset moment)
    {
        var local = TimeZoneInfo.ConvertTime(moment, Warsaw).DateTime;
        return (DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local));
    }

    private async Task<(User User, long ChatId)> UserAsync(Action<NotificationSettings>? configure = null)
    {
        var user = await factory.CreateUserAsync();
        var chatId = Interlocked.Increment(ref chatSeed);
        var settings = new NotificationSettings
        {
            UserId = user.Id,
            MorningBriefEnabled = false,
            MiddayBriefEnabled = false,
            EveningSummaryEnabled = false,
            BlockRemindersEnabled = false,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        configure?.Invoke(settings);
        await factory.WithDbAsync(async db =>
        {
            db.NotificationSettings.Add(settings);
            db.TelegramConnections.Add(new TelegramConnection { UserId = user.Id, ChatId = chatId, ConnectedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
        return (user, chatId);
    }

    private async Task<TaskItem> OccurrenceAsync(
        Guid userId, DateOnly date, TimeOnly? dueTime, Action<TaskRecurrence> configure, Action<TaskItem>? occurrence = null)
    {
        var now = DateTimeOffset.UtcNow;
        var template = new TaskItem { Id = Guid.NewGuid(), UserId = userId, Content = "Podlej kwiaty", DueDate = date, DueTime = dueTime, CreatedAt = now };
        var recurrence = new TaskRecurrence
        {
            TaskId = template.Id,
            IsEnabled = true,
            Frequency = TaskRecurrenceFrequency.Daily,
            StartDate = date,
            DueTime = dueTime,
            NotificationsEnabled = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        configure(recurrence);
        var task = new TaskItem
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Content = "Podlej kwiaty",
            DueDate = date,
            DueTime = dueTime,
            RecurringTaskId = template.Id,
            RecurrenceOccurrenceDate = date,
            CreatedAt = now
        };
        occurrence?.Invoke(task);
        await factory.WithDbAsync(async db =>
        {
            db.Tasks.Add(template);
            db.TaskRecurrences.Add(recurrence);
            await db.SaveChangesAsync();
            db.Tasks.Add(task);
            await db.SaveChangesAsync();
        });
        return task;
    }

    private async Task<int> RunAsync(DateTimeOffset now)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IRecurringReminderJob>().SendDueAsync(now);
    }

    private Task<List<NotificationInboxItem>> InboxAsync(Guid userId) =>
        factory.WithDbAsync(db => db.NotificationInboxItems.Where(i => i.UserId == userId).ToListAsync());

    private List<string> TelegramMessages(long chatId)
    {
        lock (factory.Telegram.Requests)
            return factory.Telegram.Requests
                .Where(r => r.Method == "sendMessage" && (long?)r.Body["chat_id"] == chatId)
                .Select(r => (string)r.Body["text"]!)
                .ToList();
    }

    [LocalDatabaseFact]
    public async Task Sends_minutes_before_the_occurrence_once_through_the_series_channels()
    {
        var now = JobNow();
        var (user, chatId) = await UserAsync();
        var due = Local(now.AddMinutes(30));
        await OccurrenceAsync(user.Id, due.Date, due.Time, r =>
        {
            r.ReminderMinutesBefore = 30;
            r.ReminderChannels = ReminderChannels.App | ReminderChannels.Email;
        });

        Assert.True(await RunAsync(now) >= 1);
        await RunAsync(now.AddMinutes(5));

        var item = Assert.Single(await InboxAsync(user.Id));
        Assert.Equal("⏰ Podlej kwiaty", item.Title);
        Assert.StartsWith("Za 30 min", item.Body);
        Assert.Single(factory.Emails.To(user.Email));
        Assert.Empty(TelegramMessages(chatId));
    }

    [LocalDatabaseFact]
    public async Task Sends_at_the_fixed_time_on_the_occurrence_day_without_a_due_time()
    {
        var now = JobNow();
        var (user, chatId) = await UserAsync();
        var at = Local(now.AddMinutes(-2));
        await OccurrenceAsync(user.Id, at.Date, null, r =>
        {
            r.ReminderTime = at.Time;
            r.ReminderChannels = ReminderChannels.Telegram;
        });

        Assert.True(await RunAsync(now) >= 1);

        Assert.Empty(await InboxAsync(user.Id));
        Assert.Contains("Podlej kwiaty", Assert.Single(TelegramMessages(chatId)));
    }

    [LocalDatabaseFact]
    public async Task Skips_paused_muted_completed_future_and_out_of_window_occurrences()
    {
        var now = JobNow();
        var (user, _) = await UserAsync();
        var past = Local(now.AddMinutes(-1));
        var outside = past.Time.AddHours(2);
        await OccurrenceAsync(user.Id, past.Date, null, r => { r.ReminderTime = past.Time; r.IsEnabled = false; });
        await OccurrenceAsync(user.Id, past.Date, null, r => { r.ReminderTime = past.Time; r.NotificationsEnabled = false; });
        await OccurrenceAsync(user.Id, past.Date, null, r => r.ReminderTime = past.Time,
            t => { t.IsCompleted = true; t.Status = TaskStatus.Completed; });
        await OccurrenceAsync(user.Id, past.Date, null, r => r.ReminderTime = past.Time.AddMinutes(10));
        await OccurrenceAsync(user.Id, past.Date, null, r =>
        {
            r.ReminderTime = past.Time;
            r.NotificationWindowStart = outside;
            r.NotificationWindowEnd = outside.AddMinutes(30);
        });
        await OccurrenceAsync(user.Id, past.Date, null, r => r.ReminderMinutesBefore = 1);

        await RunAsync(now);
        Assert.Empty(await InboxAsync(user.Id));
    }

    [LocalDatabaseFact]
    public async Task Notifications_turned_off_block_series_reminders()
    {
        var now = JobNow();
        var (user, _) = await UserAsync(s => s.Enabled = false);
        var at = Local(now.AddMinutes(-1));
        await OccurrenceAsync(user.Id, at.Date, null, r => r.ReminderTime = at.Time);

        await RunAsync(now);
        Assert.Empty(await InboxAsync(user.Id));
    }
}

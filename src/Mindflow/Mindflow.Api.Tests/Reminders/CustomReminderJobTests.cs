using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services;
using Mindflow.Api.Services.Email;
using Mindflow.Api.Services.Reminders;
using Mindflow.Api.Tests.Infrastructure;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Tests.Reminders;

public class CustomReminderJobFactory : TelegramApiFactory
{
    public RecordingEmailSender Emails { get; } = new();

    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>(base.Settings)
    {
        ["Email:Smtp:Host"] = "smtp.test",
        ["Email:Smtp:From"] = "Mindflow <noreply@mindflow.test>"
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services => services.AddSingleton<IEmailSender>(Emails));
    }

    public sealed class RecordingEmailSender : IEmailSender
    {
        private readonly List<EmailMessage> sent = [];

        public IReadOnlyList<EmailMessage> To(string recipient)
        {
            lock (sent) return sent.Where(message => message.To == recipient).ToList();
        }

        public Task SendAsync(EmailOptions smtp, EmailMessage message, CancellationToken ct)
        {
            lock (sent) sent.Add(message);
            return Task.CompletedTask;
        }
    }
}

public class CustomReminderJobTests(CustomReminderJobFactory factory) : IClassFixture<CustomReminderJobFactory>
{
    private static long chatSeed = Random.Shared.NextInt64(5_000_000_000, 6_000_000_000);

    private static DateTimeOffset JobNow()
    {
        var now = DateTimeOffset.UtcNow.AddDays(3);
        return new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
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

    private async Task<TaskItem> TaskAsync(Guid userId, string content = "Odbierz paczkę", Action<TaskItem>? configure = null)
    {
        var task = new TaskItem { Id = Guid.NewGuid(), UserId = userId, Content = content, CreatedAt = DateTimeOffset.UtcNow };
        configure?.Invoke(task);
        await factory.WithDbAsync(async db =>
        {
            db.Tasks.Add(task);
            await db.SaveChangesAsync();
        });
        return task;
    }

    private async Task<Guid> ReminderAsync(Guid userId, Guid taskId, DateTimeOffset remindAt, ReminderChannels channels)
    {
        var reminder = new TaskReminder
        {
            Id = Guid.NewGuid(),
            TaskId = taskId,
            UserId = userId,
            RemindAt = remindAt.ToUniversalTime(),
            Channels = channels,
            CreatedAt = DateTimeOffset.UtcNow
        };
        await factory.WithDbAsync(async db =>
        {
            db.TaskReminders.Add(reminder);
            await db.SaveChangesAsync();
        });
        return reminder.Id;
    }

    private async Task<int> RunAsync(DateTimeOffset now)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ICustomReminderJob>().SendDueAsync(now);
    }

    private Task<List<NotificationInboxItem>> InboxAsync(Guid userId) =>
        factory.WithDbAsync(db => db.NotificationInboxItems.Where(i => i.UserId == userId).ToListAsync());

    private Task<DateTimeOffset?> SentAtAsync(Guid reminderId) =>
        factory.WithDbAsync(db => db.TaskReminders.Where(r => r.Id == reminderId).Select(r => r.SentAt).SingleAsync());

    private List<string> TelegramMessages(long chatId)
    {
        lock (factory.Telegram.Requests)
            return factory.Telegram.Requests
                .Where(r => r.Method == "sendMessage" && (long?)r.Body["chat_id"] == chatId)
                .Select(r => (string)r.Body["text"]!)
                .ToList();
    }

    [LocalDatabaseFact]
    public async Task Sends_once_and_only_through_the_selected_channels()
    {
        var now = JobNow();
        var (user, chatId) = await UserAsync();
        var task = await TaskAsync(user.Id);
        var emailOnly = await ReminderAsync(user.Id, task.Id, now.AddMinutes(-2), ReminderChannels.Email);
        var appAndTelegram = await ReminderAsync(user.Id, task.Id, now.AddMinutes(-1), ReminderChannels.App | ReminderChannels.Telegram);

        Assert.True(await RunAsync(now) >= 2);
        await RunAsync(now.AddMinutes(5));

        var item = Assert.Single(await InboxAsync(user.Id));
        Assert.Equal("⏰ Odbierz paczkę", item.Title);
        Assert.StartsWith("Przypomnienie · ", item.Body);
        Assert.Single(factory.Emails.To(user.Email));
        Assert.Contains("Odbierz paczkę", Assert.Single(TelegramMessages(chatId)));
        Assert.Equal(now, await SentAtAsync(emailOnly));
        Assert.Equal(now, await SentAtAsync(appAndTelegram));
    }

    [LocalDatabaseFact]
    public async Task Leaves_future_reminders_for_later()
    {
        var now = JobNow();
        var (user, _) = await UserAsync();
        var task = await TaskAsync(user.Id);
        var reminderId = await ReminderAsync(user.Id, task.Id, now.AddMinutes(30), ReminderChannels.App);

        await RunAsync(now);

        Assert.Null(await SentAtAsync(reminderId));
        Assert.Empty(await InboxAsync(user.Id));
    }

    [LocalDatabaseFact]
    public async Task Skips_completed_deleted_and_stale_tasks_without_sending()
    {
        var now = JobNow();
        var (user, _) = await UserAsync();
        var completed = await TaskAsync(user.Id, configure: t => { t.IsCompleted = true; t.Status = TaskStatus.Completed; });
        var deleted = await TaskAsync(user.Id, configure: t => t.DeletedAt = DateTimeOffset.UtcNow);
        var open = await TaskAsync(user.Id);
        var reminders = new[]
        {
            await ReminderAsync(user.Id, completed.Id, now.AddMinutes(-1), ReminderChannels.App | ReminderChannels.Email),
            await ReminderAsync(user.Id, deleted.Id, now.AddMinutes(-1), ReminderChannels.App | ReminderChannels.Email),
            await ReminderAsync(user.Id, open.Id, now.AddHours(-25), ReminderChannels.App | ReminderChannels.Email)
        };

        await RunAsync(now);

        Assert.Empty(await InboxAsync(user.Id));
        Assert.Empty(factory.Emails.To(user.Email));
        foreach (var reminderId in reminders)
            Assert.NotNull(await SentAtAsync(reminderId));
    }

    [LocalDatabaseFact]
    public async Task Notifications_turned_off_block_every_channel()
    {
        var now = JobNow();
        var (user, chatId) = await UserAsync(s => s.Enabled = false);
        var task = await TaskAsync(user.Id);
        var reminderId = await ReminderAsync(user.Id, task.Id, now.AddMinutes(-1), ReminderChannels.App | ReminderChannels.Email | ReminderChannels.Telegram);

        await RunAsync(now);

        Assert.Empty(await InboxAsync(user.Id));
        Assert.Empty(factory.Emails.To(user.Email));
        Assert.Empty(TelegramMessages(chatId));
        Assert.NotNull(await SentAtAsync(reminderId));
    }

    [LocalDatabaseFact]
    public async Task Global_email_and_telegram_switches_win_over_the_reminder()
    {
        var now = JobNow();
        var (user, chatId) = await UserAsync(s =>
        {
            s.EmailRemindersEnabled = false;
            s.TelegramRemindersEnabled = false;
        });
        var task = await TaskAsync(user.Id);
        await ReminderAsync(user.Id, task.Id, now.AddMinutes(-1), ReminderChannels.App | ReminderChannels.Email | ReminderChannels.Telegram);

        await RunAsync(now);

        Assert.Single(await InboxAsync(user.Id));
        Assert.Empty(factory.Emails.To(user.Email));
        Assert.Empty(TelegramMessages(chatId));
    }

    [LocalDatabaseFact]
    public async Task Body_mentions_the_due_moment_of_a_dated_task()
    {
        var now = JobNow();
        var (user, _) = await UserAsync();
        var warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
        var due = TimeZoneInfo.ConvertTime(now.AddHours(2), warsaw);
        var task = await TaskAsync(user.Id, "Wizyta", t =>
        {
            t.DueDate = DateOnly.FromDateTime(due.DateTime);
            t.DueTime = new TimeOnly(due.Hour, due.Minute);
        });
        await ReminderAsync(user.Id, task.Id, now.AddMinutes(-1), ReminderChannels.App);

        await RunAsync(now);

        var item = Assert.Single(await InboxAsync(user.Id));
        Assert.Contains(" · termin ", item.Body);
        Assert.EndsWith(due.ToString("HH:mm", CultureInfo.InvariantCulture), item.Body);
    }

    [LocalDatabaseFact]
    public async Task Notifications_job_processes_custom_reminders()
    {
        var now = new DateTimeOffset(DateTime.UtcNow.Date.AddHours(2).AddMinutes(51), TimeSpan.Zero);
        var (user, _) = await UserAsync();
        var task = await TaskAsync(user.Id);
        var reminderId = await ReminderAsync(user.Id, task.Id, now.AddMinutes(-1), ReminderChannels.App);

        using var scope = factory.Services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<INotificationService>().ProcessDueNotificationsAsync(now);

        Assert.True(result.CustomRemindersSent >= 1);
        Assert.Equal(now, await SentAtAsync(reminderId));
        Assert.Single(await InboxAsync(user.Id));
    }
}

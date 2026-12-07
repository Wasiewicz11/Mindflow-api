using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mindflow.Api.Data;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Reminders;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests.Reminders;

public class TaskReminderJobTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");

    [LocalDatabaseFact]
    public async Task Sends_default_reminder_once_to_the_inbox()
    {
        var now = DateTimeOffset.UtcNow;
        var user = await factory.CreateUserAsync();
        await SeedTaskAsync(user.Id, now.AddMinutes(10), "Telefon do księgowej");

        await RunAsync(now);
        await RunAsync(now.AddMinutes(5));

        var items = await InboxAsync(user.Id);
        var item = Assert.Single(items);
        Assert.Equal(NotificationInboxKind.TaskReminder, item.Kind);
        Assert.Equal("⏰ Telefon do księgowej", item.Title);
        Assert.StartsWith("Za 10 min", item.Body);
    }

    [LocalDatabaseFact]
    public async Task Respects_own_minutes_and_disabled_flag()
    {
        var now = DateTimeOffset.UtcNow;
        var user = await factory.CreateUserAsync();
        await SeedTaskAsync(user.Id, now.AddMinutes(60), "Za godzinę", minutes: 60);
        await SeedTaskAsync(user.Id, now.AddMinutes(10), "Wyłączone", disabled: true);

        await RunAsync(now);

        Assert.Equal(["⏰ Za godzinę"], (await InboxAsync(user.Id)).Select(i => i.Title).ToList());
    }

    [LocalDatabaseFact]
    public async Task Skips_a_task_in_the_trash()
    {
        var now = DateTimeOffset.UtcNow;
        var user = await factory.CreateUserAsync();
        var taskId = await SeedTaskAsync(user.Id, now.AddMinutes(10), "Usunięte");
        await factory.WithDbAsync(async db =>
        {
            var task = await db.Tasks.SingleAsync(t => t.Id == taskId);
            task.DeletedAt = now;
            await db.SaveChangesAsync();
        });

        await RunAsync(now);

        Assert.Empty(await InboxAsync(user.Id));
    }

    [LocalDatabaseFact]
    public async Task Sends_snoozed_reminder_again()
    {
        var now = DateTimeOffset.UtcNow;
        var user = await factory.CreateUserAsync();
        var taskId = await SeedTaskAsync(user.Id, now.AddMinutes(10), "Lek");
        await RunAsync(now);

        await factory.WithDbAsync(async db =>
        {
            var task = await db.Tasks.SingleAsync(t => t.Id == taskId);
            task.ReminderSnoozedUntil = now.AddMinutes(10);
            await db.SaveChangesAsync();
        });
        await RunAsync(now.AddMinutes(11));

        var bodies = (await InboxAsync(user.Id)).Select(i => i.Body).ToList();
        Assert.Equal(2, bodies.Count);
        Assert.Contains(bodies, body => body.StartsWith("Odłożone przypomnienie"));
    }

    [LocalDatabaseFact]
    public async Task Sends_snoozed_reminder_of_a_long_overdue_task()
    {
        var now = DateTimeOffset.UtcNow;
        var user = await factory.CreateUserAsync();
        var taskId = await SeedTaskAsync(user.Id, now.AddDays(-5), "Stare zadanie");
        await factory.WithDbAsync(async db =>
        {
            var task = await db.Tasks.SingleAsync(t => t.Id == taskId);
            task.ReminderSnoozedUntil = now.AddMinutes(-1);
            await db.SaveChangesAsync();
        });

        await RunAsync(now);

        var item = Assert.Single(await InboxAsync(user.Id));
        Assert.StartsWith("Odłożone przypomnienie", item.Body);
    }

    [LocalDatabaseFact]
    public async Task Sends_snoozed_reminder_of_a_task_without_due_time()
    {
        var now = DateTimeOffset.UtcNow;
        var user = await factory.CreateUserAsync();
        await factory.WithDbAsync(async db =>
        {
            db.Tasks.Add(new TaskItem
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                Content = "Bez terminu",
                ReminderDisabled = true,
                ReminderSnoozedUntil = now.AddMinutes(-1),
                CreatedAt = now
            });
            await db.SaveChangesAsync();
        });

        await RunAsync(now);

        var item = Assert.Single(await InboxAsync(user.Id));
        Assert.Equal("Odłożone przypomnienie", item.Body);
    }

    [LocalDatabaseFact]
    public async Task Title_ending_in_an_emoji_still_reaches_the_inbox()
    {
        var now = DateTimeOffset.UtcNow;
        var user = await factory.CreateUserAsync();
        await SeedTaskAsync(user.Id, now.AddMinutes(10), new string('a', 78) + "😀b");

        await RunAsync(now);

        var item = Assert.Single(await InboxAsync(user.Id));
        Assert.StartsWith("⏰ " + new string('a', 78), item.Title);
        Assert.EndsWith("…", item.Title);
        for (var i = 0; i < item.Title.Length; i++)
        {
            if (char.IsHighSurrogate(item.Title[i])) Assert.True(i + 1 < item.Title.Length && char.IsLowSurrogate(item.Title[i + 1]));
            if (char.IsLowSurrogate(item.Title[i])) Assert.True(i > 0 && char.IsHighSurrogate(item.Title[i - 1]));
        }
    }

    [LocalDatabaseFact]
    public async Task Failed_inbox_insert_does_not_poison_the_shared_context()
    {
        var user = await factory.CreateUserAsync();
        var notificationId = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            db.NotificationInboxItems.Add(new NotificationInboxItem
            {
                Id = notificationId,
                UserId = user.Id,
                Kind = NotificationInboxKind.TaskReminder,
                Title = "existing",
                Body = "existing",
                CreatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        });

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MindflowDbContext>();
        var channel = scope.ServiceProvider.GetServices<IReminderChannel>().Single(c => c.Name == "app");
        var message = new ReminderMessage(
            notificationId, user.Id, Guid.NewGuid(), "⏰ X", "Teraz", "dziś 14:00", DateTimeOffset.UtcNow, "https://app/zadania/1", "tok");

        await Assert.ThrowsAsync<DbUpdateException>(() => channel.SendAsync(message, CancellationToken.None));

        db.NotificationInboxItems.Add(new NotificationInboxItem
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            Kind = NotificationInboxKind.TaskReminder,
            Title = "after",
            Body = "after",
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        Assert.Contains(await InboxAsync(user.Id), item => item.Title == "after");
    }

    private async Task RunAsync(DateTimeOffset now)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ITaskReminderService>().SendDueAsync(now);
    }

    private async Task<Guid> SeedTaskAsync(Guid userId, DateTimeOffset dueAtUtc, string content, int? minutes = null, bool disabled = false)
    {
        var local = TimeZoneInfo.ConvertTime(dueAtUtc, Warsaw);
        var task = new TaskItem
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Content = content,
            DueDate = DateOnly.FromDateTime(local.DateTime),
            DueTime = new TimeOnly(local.Hour, local.Minute),
            ReminderMinutesBefore = minutes,
            ReminderDisabled = disabled,
            CreatedAt = DateTimeOffset.UtcNow
        };
        await factory.WithDbAsync(async db =>
        {
            db.Tasks.Add(task);
            await db.SaveChangesAsync();
        });
        return task.Id;
    }

    private Task<List<NotificationInboxItem>> InboxAsync(Guid userId) =>
        factory.WithDbAsync(db => db.NotificationInboxItems
            .Where(i => i.UserId == userId)
            .OrderBy(i => i.CreatedAt)
            .ToListAsync());
}

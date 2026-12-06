using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Exceptions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Ai;
using Mindflow.Api.Services.Email;
using Mindflow.Api.Services.Reminders;
using Mindflow.Api.Services.Telegram;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services;

public class NotificationService(
    MindflowDbContext db,
    IWebPushSender webPushSender,
    ITaskReminderService taskReminderService,
    ICustomReminderJob customReminderJob,
    ITelegramNotifier telegramNotifier,
    ITelegramAiPlan telegramAiPlan,
    IDayPlanWriter dayPlanWriter,
    IEmailSettingsResolver emailSettingsResolver,
    IConfiguration configuration,
    ILogger<NotificationService> logger) : INotificationService
{
    private const int ScheduleGraceMinutes = 12;
    private const int BlockReminderToleranceMinutes = 3;
    private const int MaxInboxPageSize = 100;
    private static readonly TimeSpan ScheduleGrace = TimeSpan.FromMinutes(ScheduleGraceMinutes);

    public async Task<NotificationSettingsResponse> GetSettingsAsync(Guid userId, CancellationToken ct = default)
    {
        var settings = await GetOrCreateSettingsAsync(userId, ct);
        var subscriptionCount = await db.PushNotificationSubscriptions
            .CountAsync(s => s.UserId == userId, ct);
        return ToResponse(settings, subscriptionCount, await emailSettingsResolver.IsConfiguredAsync(userId, ct));
    }

    public async Task<NotificationSettingsResponse> UpdateSettingsAsync(
        Guid userId,
        UpdateNotificationSettingsRequest request,
        CancellationToken ct = default)
    {
        var morningTime = ParseTime(request.MorningBriefTime, "morningBriefTime");
        var middayTime = ParseTime(request.MiddayBriefTime, "middayBriefTime");
        var eveningTime = ParseTime(request.EveningSummaryTime, "eveningSummaryTime");

        if (request.BlockReminderMinutes is < 1 or > 60)
            throw new BadRequestException("Block reminder must be between 1 and 60 minutes.");

        var settings = await GetOrCreateSettingsAsync(userId, ct);
        settings.Enabled = request.Enabled;
        settings.MorningBriefEnabled = request.MorningBriefEnabled;
        settings.MorningBriefTime = morningTime;
        settings.MiddayBriefEnabled = request.MiddayBriefEnabled;
        settings.MiddayBriefTime = middayTime;
        settings.EveningSummaryEnabled = request.EveningSummaryEnabled;
        settings.EveningSummaryTime = eveningTime;
        settings.BlockRemindersEnabled = request.BlockRemindersEnabled;
        settings.BlockReminderMinutes = request.BlockReminderMinutes;
        if (request.EmailRemindersEnabled.HasValue)
            settings.EmailRemindersEnabled = request.EmailRemindersEnabled.Value;
        if (request.TelegramRemindersEnabled.HasValue)
            settings.TelegramRemindersEnabled = request.TelegramRemindersEnabled.Value;
        settings.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        var subscriptionCount = await db.PushNotificationSubscriptions
            .CountAsync(s => s.UserId == userId, ct);
        return ToResponse(settings, subscriptionCount, await emailSettingsResolver.IsConfiguredAsync(userId, ct));
    }

    public async Task<IReadOnlyList<PushNotificationSubscriptionResponse>> GetSubscriptionsAsync(
        Guid userId,
        CancellationToken ct = default)
    {
        return await db.PushNotificationSubscriptions
            .AsNoTracking()
            .Where(subscription => subscription.UserId == userId)
            .OrderByDescending(subscription => subscription.UpdatedAt)
            .Select(subscription => new PushNotificationSubscriptionResponse(
                subscription.Id,
                subscription.Endpoint,
                subscription.DeviceName ?? "Przeglądarka",
                subscription.CreatedAt,
                subscription.UpdatedAt))
            .ToListAsync(ct);
    }

    public async Task SubscribeAsync(Guid userId, PushNotificationSubscriptionRequest request, CancellationToken ct = default)
    {
        var endpoint = request.Endpoint?.Trim();
        if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > 2048 || !IsTrustedPushEndpoint(endpoint))
            throw new BadRequestException("Invalid push subscription endpoint.");

        if (string.IsNullOrWhiteSpace(request.P256dh) || request.P256dh.Length > 255
            || string.IsNullOrWhiteSpace(request.Auth) || request.Auth.Length > 255)
            throw new BadRequestException("Invalid push subscription keys.");

        var timeZone = GetTimeZoneOrThrow(request.TimeZone);
        var deviceName = NormalizeDeviceName(request.DeviceName);
        var user = await db.Users.FindAsync([userId], ct)
            ?? throw new NotFoundException("User not found.");
        var now = DateTimeOffset.UtcNow;
        var subscription = await db.PushNotificationSubscriptions
            .SingleOrDefaultAsync(s => s.Endpoint == endpoint, ct);

        if (subscription is null)
        {
            subscription = new PushNotificationSubscription
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Endpoint = endpoint,
                P256dh = request.P256dh,
                Auth = request.Auth,
                DeviceName = deviceName,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.PushNotificationSubscriptions.Add(subscription);
        }
        else
        {
            subscription.UserId = userId;
            subscription.P256dh = request.P256dh;
            subscription.Auth = request.Auth;
            subscription.DeviceName = deviceName;
            subscription.UpdatedAt = now;
        }

        user.TimeZone = timeZone.Id;
        await GetOrCreateSettingsAsync(userId, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task UnsubscribeAsync(Guid userId, string endpoint, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return;

        var subscription = await db.PushNotificationSubscriptions
            .SingleOrDefaultAsync(s => s.UserId == userId && s.Endpoint == endpoint.Trim(), ct);
        if (subscription is null) return;

        db.PushNotificationSubscriptions.Remove(subscription);
        await db.SaveChangesAsync(ct);
    }

    public async Task UnsubscribeAsync(Guid userId, Guid subscriptionId, CancellationToken ct = default)
    {
        var subscription = await db.PushNotificationSubscriptions
            .SingleOrDefaultAsync(s => s.Id == subscriptionId && s.UserId == userId, ct);
        if (subscription is null) return;

        db.PushNotificationSubscriptions.Remove(subscription);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<NotificationInboxItemResponse>> GetInboxItemsAsync(
        Guid userId,
        CancellationToken ct = default)
    {
        return await ToInboxResponses(InboxOf(userId).AsNoTracking()).ToListAsync(ct);
    }

    public async Task<NotificationInboxPageResponse> GetInboxPageAsync(
        Guid userId,
        int limit,
        int offset,
        CancellationToken ct = default)
    {
        if (limit is < 1 or > MaxInboxPageSize)
            throw new BadRequestException($"Limit must be between 1 and {MaxInboxPageSize}.");
        if (offset < 0)
            throw new BadRequestException("Offset must not be negative.");

        var inbox = InboxOf(userId).AsNoTracking();
        var total = await inbox.CountAsync(ct);
        var unread = await inbox.CountAsync(item => item.ReadAt == null, ct);
        var items = await ToInboxResponses(inbox).Skip(offset).Take(limit).ToListAsync(ct);
        return new NotificationInboxPageResponse(items, total, unread);
    }

    public Task<int> CountUnreadInboxItemsAsync(Guid userId, CancellationToken ct = default) =>
        InboxOf(userId).CountAsync(item => item.ReadAt == null, ct);

    public async Task MarkInboxItemReadAsync(Guid userId, Guid notificationId, CancellationToken ct = default)
    {
        var item = await db.NotificationInboxItems
            .SingleOrDefaultAsync(item => item.Id == notificationId && item.UserId == userId, ct);
        if (item is null || item.ReadAt.HasValue) return;

        item.ReadAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task MarkInboxItemUnreadAsync(Guid userId, Guid notificationId, CancellationToken ct = default)
    {
        await InboxOf(userId)
            .Where(item => item.Id == notificationId && item.ReadAt != null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAt, (DateTimeOffset?)null), ct);
    }

    public async Task MarkAllInboxItemsReadAsync(Guid userId, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        await InboxOf(userId)
            .Where(item => item.ReadAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAt, now), ct);
    }

    public async Task MarkAllInboxItemsUnreadAsync(Guid userId, CancellationToken ct = default)
    {
        await InboxOf(userId)
            .Where(item => item.ReadAt != null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAt, (DateTimeOffset?)null), ct);
    }

    public async Task DeleteInboxItemAsync(Guid userId, Guid notificationId, CancellationToken ct = default)
    {
        await InboxOf(userId)
            .Where(item => item.Id == notificationId)
            .ExecuteDeleteAsync(ct);
    }

    public Task<int> DeleteAllInboxItemsAsync(Guid userId, CancellationToken ct = default) =>
        InboxOf(userId).ExecuteDeleteAsync(ct);

    private IQueryable<NotificationInboxItem> InboxOf(Guid userId) =>
        db.NotificationInboxItems.Where(item => item.UserId == userId);

    private static IQueryable<NotificationInboxItemResponse> ToInboxResponses(IQueryable<NotificationInboxItem> items) =>
        items
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.Id)
            .Select(item => new NotificationInboxItemResponse(
                item.Id,
                item.Kind.ToString(),
                item.Title,
                item.Body,
                item.CreatedAt,
                item.ReadAt));

    public async Task<NotificationTestResponse> SendTestAsync(Guid userId, CancellationToken ct = default)
    {
        var sent = await SendToUserAsync(
            userId,
            "Mindflow jest gotowy",
            "Powiadomienia będą tu przypominać o planie dnia i nadchodzących blokach.",
            "mindflow:test",
            "/",
            ct);

        if (!sent)
            throw new BadRequestException("No active push subscription found for this device.");

        return new NotificationTestResponse(true);
    }

    public Task<NotificationJobResponse> ProcessDueNotificationsAsync(CancellationToken ct = default) =>
        ProcessDueNotificationsAsync(DateTimeOffset.UtcNow, ct);

    public async Task<NotificationJobResponse> ProcessDueNotificationsAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var pushUserIds = (await db.PushNotificationSubscriptions
            .AsNoTracking()
            .Select(subscription => subscription.UserId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();
        var telegramConfigured = TelegramOptions.From(configuration) is not null;
        var users = await db.Users
            .AsNoTracking()
            .Where(user => pushUserIds.Contains(user.Id)
                           || (telegramConfigured
                               && db.TelegramConnections.Any(connection => connection.UserId == user.Id && connection.ChatId != null)
                               && !db.NotificationSettings.Any(settings => settings.UserId == user.Id && !settings.TelegramRemindersEnabled)))
            .ToListAsync(ct);
        var userIds = users.Select(user => user.Id).ToArray();
        var settingsByUser = await db.NotificationSettings
            .AsNoTracking()
            .Where(settings => userIds.Contains(settings.UserId))
            .ToDictionaryAsync(settings => settings.UserId, ct);

        var briefsSent = 0;
        var eveningSummariesSent = 0;
        var taskRemindersSent = 0;
        foreach (var user in users)
        {
            var settings = settingsByUser.TryGetValue(user.Id, out var existing)
                ? existing
                : new NotificationSettings();
            if (!settings.Enabled) continue;

            var localNow = TimeZoneInfo.ConvertTime(now, GetTimeZoneOrUtc(user.TimeZone));
            var localDate = DateOnly.FromDateTime(localNow.DateTime);
            var localTime = TimeOnly.FromDateTime(localNow.DateTime);

            if (settings.MorningBriefEnabled && IsWithinScheduleWindow(localTime, settings.MorningBriefTime))
            {
                if (await SendMorningBriefOnceAsync(user.Id, localDate, ct))
                    briefsSent++;
            }

            if (settings.MiddayBriefEnabled && IsWithinScheduleWindow(localTime, settings.MiddayBriefTime))
            {
                if (await SendMiddayBriefOnceAsync(user.Id, localDate, ct))
                    briefsSent++;
            }

            if (settings.EveningSummaryEnabled && IsWithinScheduleWindow(localTime, settings.EveningSummaryTime))
            {
                if (await SendEveningSummaryOnceAsync(user.Id, localDate, GetTimeZoneOrUtc(user.TimeZone), ct))
                    eveningSummariesSent++;
            }

            if (pushUserIds.Contains(user.Id))
                taskRemindersSent += await SendDueRecurringTaskRemindersAsync(
                    user.Id,
                    now,
                    GetTimeZoneOrUtc(user.TimeZone),
                    ct);
        }

        taskRemindersSent += await taskReminderService.SendDueAsync(now, ct);
        var customRemindersSent = await customReminderJob.SendDueAsync(now, ct);
        var blockRemindersSent = await SendDueBlockRemindersAsync(now, pushUserIds.ToArray(), settingsByUser, ct);
        return new NotificationJobResponse(briefsSent, blockRemindersSent, taskRemindersSent, eveningSummariesSent, customRemindersSent);
    }

    private async Task<int> SendDueRecurringTaskRemindersAsync(
        Guid userId,
        DateTimeOffset now,
        TimeZoneInfo timeZone,
        CancellationToken ct)
    {
        var localNow = TimeZoneInfo.ConvertTime(now, timeZone);
        var localDate = DateOnly.FromDateTime(localNow.DateTime);
        var localTime = TimeOnly.FromDateTime(localNow.DateTime);
        var tasks = await db.Tasks
            .AsNoTracking()
            .Include(task => task.RecurringTask!)
                .ThenInclude(template => template.Recurrence)
            .Where(task => task.UserId == userId
                           && task.RecurringTaskId.HasValue
                           && !task.IsCompleted
                           && task.Status != TaskStatus.Completed
                           && task.DueDate.HasValue
                           && task.DueTime.HasValue
                           && task.DueDate.Value >= localDate.AddDays(-1)
                           && task.DueDate.Value <= localDate.AddDays(1))
            .ToListAsync(ct);

        var sent = 0;
        foreach (var task in tasks)
        {
            var recurrence = task.RecurringTask?.Recurrence;
            if (recurrence is null || !recurrence.IsEnabled || !recurrence.NotificationsEnabled)
                continue;
            if (!IsWithinNotificationWindow(localTime, recurrence.NotificationWindowStart, recurrence.NotificationWindowEnd))
                continue;

            var dueAt = ToUtc(task.DueDate!.Value, task.DueTime!.Value, timeZone);
            if (!dueAt.HasValue || dueAt.Value <= now) continue;
            var minutesUntilDue = (int)Math.Round((dueAt.Value - now).TotalMinutes);
            if (Math.Abs(minutesUntilDue - recurrence.ReminderMinutesBefore) > BlockReminderToleranceMinutes)
                continue;

            var exactMinutes = Math.Max(1, minutesUntilDue);
            var deliveryKey = $"recurrence:{task.RecurringTaskId:N}:{task.RecurrenceOccurrenceDate:yyyy-MM-dd}:reminder";
            if (await SendOnceAsync(
                    userId,
                    deliveryKey,
                    "Cykliczne zadanie",
                    $"Za {exactMinutes} min: „{Truncate(task.Content, 120)}”",
                    deliveryKey,
                    null,
                    false,
                    ct))
                sent++;
        }

        return sent;
    }

    private async Task<int> SendDueBlockRemindersAsync(
        DateTimeOffset now,
        IReadOnlyCollection<Guid> userIds,
        IReadOnlyDictionary<Guid, NotificationSettings> settingsByUser,
        CancellationToken ct)
    {
        if (userIds.Count == 0) return 0;

        var earliestReminder = settingsByUser.Values
            .Where(settings => settings.Enabled && settings.BlockRemindersEnabled)
            .Select(settings => settings.BlockReminderMinutes)
            .DefaultIfEmpty(10)
            .Min();
        var latestReminder = settingsByUser.Values
            .Where(settings => settings.Enabled && settings.BlockRemindersEnabled)
            .Select(settings => settings.BlockReminderMinutes)
            .DefaultIfEmpty(10)
            .Max();
        var rangeStart = now.AddMinutes(earliestReminder - BlockReminderToleranceMinutes);
        var rangeEnd = now.AddMinutes(latestReminder + BlockReminderToleranceMinutes);

        var blocks = await db.CalendarBlocks
            .AsNoTracking()
            .Where(block => userIds.Contains(block.UserId)
                            && block.StartAt >= rangeStart
                            && block.StartAt < rangeEnd)
            .WithoutTrashedTasks(db)
            .ToListAsync(ct);
        var taskIds = blocks.Where(block => block.TaskId.HasValue)
            .Select(block => block.TaskId!.Value)
            .Distinct()
            .ToArray();
        var tasksById = await db.Tasks
            .AsNoTracking()
            .Where(task => taskIds.Contains(task.Id))
            .ToDictionaryAsync(task => task.Id, ct);

        var sent = 0;
        foreach (var block in blocks)
        {
            if (!settingsByUser.TryGetValue(block.UserId, out var settings)
                || !settings.Enabled
                || !settings.BlockRemindersEnabled)
                continue;

            if (block.StartAt <= now)
                continue;

            var minutesUntilStart = (int)Math.Round((block.StartAt - now).TotalMinutes);
            if (Math.Abs(minutesUntilStart - settings.BlockReminderMinutes) > BlockReminderToleranceMinutes)
                continue;

            if (block.TaskId is Guid taskId
                && tasksById.TryGetValue(taskId, out var task)
                && (task.IsCompleted || task.Status == TaskStatus.Completed))
                continue;

            var title = block.TaskId is Guid assignedTaskId && tasksById.TryGetValue(assignedTaskId, out var assignedTask)
                ? assignedTask.Content
                : block.Title ?? "Blok czasu";
            var exactMinutes = Math.Max(1, minutesUntilStart);
            var deliveryKey = $"block:{block.Id:N}:{block.StartAt.UtcDateTime.Ticks}:reminder";

            if (await SendOnceAsync(
                    block.UserId,
                    deliveryKey,
                    "Nadchodzący blok",
                    $"Za {exactMinutes} min zaczyna się „{Truncate(title, 120)}”",
                    deliveryKey,
                    null,
                    false,
                    ct))
                sent++;
        }

        return sent;
    }

    private async Task<bool> SendMorningBriefOnceAsync(Guid userId, DateOnly localDate, CancellationToken ct)
    {
        var deliveryKey = $"brief:morning:{localDate:yyyy-MM-dd}";
        if (await IsDeliveredAsync(userId, deliveryKey, ct)) return false;

        var tasks = await GetOpenTasksAsync(userId, ct);
        var todayTasks = tasks.Where(task => task.DueDate == localDate)
            .OrderBy(task => task.DueTime ?? TimeOnly.MaxValue)
            .ThenBy(task => task.Priority)
            .ThenBy(task => task.CreatedAt)
            .ToArray();
        var overdueTasks = tasks.Where(task => task.DueDate.HasValue && task.DueDate.Value < localDate)
            .OrderBy(task => task.DueDate)
            .ThenBy(task => task.Priority)
            .ToArray();
        var projectNames = await GetProjectNamesAsync(todayTasks.Concat(overdueTasks), ct);

        var plan = await TryWriteDayPlanAsync(userId, localDate, ct);
        string body;
        string channelBody;
        if (plan is null)
        {
            body = channelBody = BuildBriefBody(todayTasks, overdueTasks, projectNames);
        }
        else
        {
            body = MorningBrief.Body(plan, ToBriefTasks(todayTasks, projectNames), ToBriefTasks(overdueTasks, projectNames));
            channelBody = MorningBrief.Short(plan, todayTasks.Length, overdueTasks.Length);
        }

        if (!await SendOnceAsync(
                userId,
                deliveryKey,
                "Poranny brief",
                body,
                "mindflow:brief:morning",
                NotificationInboxKind.MorningBrief,
                true,
                ct,
                channelBody))
            return false;

        await telegramAiPlan.SendAsync(userId, localDate, plan, ct);
        return true;
    }

    private async Task<DayPlan?> TryWriteDayPlanAsync(Guid userId, DateOnly localDate, CancellationToken ct)
    {
        try
        {
            return await dayPlanWriter.WriteAsync(userId, localDate, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Day plan for the morning brief failed for user {UserId}.", userId);
            return null;
        }
    }

    private static List<MorningBriefTask> ToBriefTasks(
        IEnumerable<TaskItem> tasks,
        IReadOnlyDictionary<Guid, string> projectNames) =>
        tasks.Select(task => new MorningBriefTask(
                task.Content,
                task.DueDate,
                task.DueTime,
                task.ProjectId is { } projectId && projectNames.TryGetValue(projectId, out var name) ? name : null))
            .ToList();

    private async Task<bool> SendMiddayBriefOnceAsync(Guid userId, DateOnly localDate, CancellationToken ct)
    {
        var tasks = await GetOpenTasksAsync(userId, ct);
        var todayTasks = tasks.Where(task => task.DueDate == localDate).ToArray();
        var overdueTasks = tasks.Where(task => task.DueDate.HasValue && task.DueDate.Value < localDate).ToArray();
        var projectNames = await GetProjectNamesAsync(todayTasks, ct);
        var body = BuildBriefBody(todayTasks, overdueTasks, projectNames);

        return await SendOnceAsync(
            userId,
            $"brief:midday:{localDate:yyyy-MM-dd}",
            "Brief na popołudnie",
            body,
            "mindflow:brief:midday",
            NotificationInboxKind.MiddayBrief,
            true,
            ct);
    }

    private Task<bool> IsDeliveredAsync(Guid userId, string deliveryKey, CancellationToken ct) =>
        db.PushNotificationDeliveries
            .AsNoTracking()
            .AnyAsync(delivery => delivery.UserId == userId && delivery.DeliveryKey == deliveryKey, ct);

    private async Task<bool> SendEveningSummaryOnceAsync(
        Guid userId,
        DateOnly localDate,
        TimeZoneInfo timeZone,
        CancellationToken ct)
    {
        var dayStartUtc = ToUtc(localDate, timeZone);
        var dayEndUtc = ToUtc(localDate.AddDays(1), timeZone);
        var completedCount = await db.TaskActivityEvents
            .AsNoTracking()
            .Where(eventItem => eventItem.UserId == userId
                                && eventItem.EventType == TaskActivityEventType.TaskCompleted
                                && eventItem.TaskId.HasValue
                                && eventItem.OccurredAt >= dayStartUtc
                                && eventItem.OccurredAt < dayEndUtc)
            .Select(eventItem => eventItem.TaskId)
            .Distinct()
            .CountAsync(ct);
        var incompleteTasks = (await GetOpenTasksAsync(userId, ct))
            .Where(task => task.DueDate.HasValue && task.DueDate.Value <= localDate)
            .OrderBy(task => task.DueDate)
            .ThenBy(task => task.CreatedAt)
            .ToArray();
        var body = incompleteTasks.Length == 0
            ? $"Ukończone dziś: {completedCount}. Nie ma już zadań z terminem na dziś ani zaległych."
            : $"Ukończone dziś: {completedCount}. Do zrobienia: {FormatTaskTitles(incompleteTasks)}.";

        return await SendOnceAsync(
            userId,
            $"summary:evening:{localDate:yyyy-MM-dd}",
            "Podsumowanie dnia",
            body,
            "mindflow:summary:evening",
            NotificationInboxKind.EveningSummary,
            true,
            ct);
    }

    private async Task<IReadOnlyList<TaskItem>> GetOpenTasksAsync(Guid userId, CancellationToken ct)
    {
        return await db.Tasks
            .AsNoTracking()
            .Where(task => task.UserId == userId && !task.IsCompleted && task.Status != TaskStatus.Completed)
            .ToListAsync(ct);
    }

    private async Task<IReadOnlyDictionary<Guid, string>> GetProjectNamesAsync(
        IEnumerable<TaskItem> tasks,
        CancellationToken ct)
    {
        var projectIds = tasks.Where(task => task.ProjectId.HasValue)
            .Select(task => task.ProjectId!.Value)
            .Distinct()
            .ToArray();
        if (projectIds.Length == 0) return new Dictionary<Guid, string>();

        return await db.Projects
            .AsNoTracking()
            .Where(project => projectIds.Contains(project.Id))
            .ToDictionaryAsync(project => project.Id, project => project.Name, ct);
    }

    private async Task<bool> SendOnceAsync(
        Guid userId,
        string deliveryKey,
        string title,
        string body,
        string tag,
        NotificationInboxKind? inboxKind,
        bool viaTelegram,
        CancellationToken ct,
        string? channelBody = null)
    {
        if (await IsDeliveredAsync(userId, deliveryKey, ct)) return false;
        channelBody ??= body;

        var now = DateTimeOffset.UtcNow;
        var inboxItem = inboxKind is NotificationInboxKind kind
            ? new NotificationInboxItem
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Kind = kind,
                Title = title,
                Body = body,
                CreatedAt = now
            }
            : null;
        var targetUrl = inboxItem is null ? "/" : $"/?notification={inboxItem.Id:N}";

        if (inboxItem is not null)
        {
            db.NotificationInboxItems.Add(inboxItem);
            await db.SaveChangesAsync(ct);
        }

        bool sent;
        try
        {
            var pushed = await TrySendAsync(
                "push",
                userId,
                () => SendToUserAsync(userId, title, channelBody, tag, targetUrl, ct),
                ct);
            var telegramSent = viaTelegram && await TrySendAsync(
                "telegram",
                userId,
                () => telegramNotifier.SendNotificationAsync(userId, title, channelBody, targetUrl, ct),
                ct);
            sent = pushed || telegramSent;
        }
        catch
        {
            if (inboxItem is not null)
            {
                db.NotificationInboxItems.Remove(inboxItem);
                await db.SaveChangesAsync(ct);
            }

            throw;
        }

        if (!sent)
        {
            if (inboxItem is not null)
            {
                db.NotificationInboxItems.Remove(inboxItem);
                await db.SaveChangesAsync(ct);
            }

            return false;
        }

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
        catch (DbUpdateException)
        {
            db.Entry(delivery).State = EntityState.Detached;
            if (inboxItem is not null)
            {
                db.NotificationInboxItems.Remove(inboxItem);
                await db.SaveChangesAsync(ct);
            }

            return false;
        }
    }

    private async Task<bool> TrySendAsync(string channel, Guid userId, Func<Task<bool>> send, CancellationToken ct)
    {
        try
        {
            return await send();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Notification channel {Channel} failed for user {UserId}: {ExceptionType}", channel, userId, ex.GetType().Name);
            return false;
        }
    }

    private Task<bool> SendToUserAsync(
        Guid userId,
        string title,
        string body,
        string tag,
        string targetUrl,
        CancellationToken ct) =>
        webPushSender.SendAsync(userId, new { title, body, tag, url = targetUrl }, ct);

    private async Task<NotificationSettings> GetOrCreateSettingsAsync(Guid userId, CancellationToken ct)
    {
        var settings = await db.NotificationSettings.FindAsync([userId], ct);
        if (settings is not null) return settings;

        settings = new NotificationSettings
        {
            UserId = userId,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.NotificationSettings.Add(settings);
        return settings;
    }

    private TimeZoneInfo GetTimeZoneOrUtc(string? timeZone)
    {
        if (string.IsNullOrWhiteSpace(timeZone)) return TimeZoneInfo.Utc;

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        }
        catch (TimeZoneNotFoundException)
        {
            logger.LogWarning("Unknown time zone {TimeZone}; using UTC for notifications.", timeZone);
            return TimeZoneInfo.Utc;
        }
        catch (InvalidTimeZoneException)
        {
            logger.LogWarning("Invalid time zone {TimeZone}; using UTC for notifications.", timeZone);
            return TimeZoneInfo.Utc;
        }
    }

    private static TimeZoneInfo GetTimeZoneOrThrow(string? timeZone)
    {
        if (string.IsNullOrWhiteSpace(timeZone))
            throw new BadRequestException("Time zone is required.");

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZone.Trim());
        }
        catch (TimeZoneNotFoundException)
        {
            throw new BadRequestException("Unsupported time zone.");
        }
        catch (InvalidTimeZoneException)
        {
            throw new BadRequestException("Unsupported time zone.");
        }
    }

    private static TimeOnly ParseTime(string value, string fieldName)
    {
        if (TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return time;

        throw new BadRequestException($"{fieldName} must use HH:mm format.");
    }

    private static bool IsTrustedPushEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return false;

        var host = uri.Host;
        return host.Equals("fcm.googleapis.com", StringComparison.OrdinalIgnoreCase)
               || host.Equals("updates.push.services.mozilla.com", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".push.apple.com", StringComparison.OrdinalIgnoreCase)
               || host.EndsWith(".notify.windows.com", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDeviceName(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName)) return "Przeglądarka";

        var normalized = deviceName.Trim();
        if (normalized.Length > 120)
            throw new BadRequestException("Device name is too long.");

        return normalized;
    }

    private static bool IsWithinScheduleWindow(TimeOnly currentTime, TimeOnly scheduledTime)
    {
        var elapsed = currentTime.ToTimeSpan() - scheduledTime.ToTimeSpan();
        return elapsed >= TimeSpan.Zero && elapsed < ScheduleGrace;
    }

    private static bool IsWithinNotificationWindow(TimeOnly currentTime, TimeOnly? start, TimeOnly? end)
    {
        if (!start.HasValue || !end.HasValue) return true;
        if (start <= end) return currentTime >= start && currentTime <= end;
        // A window may legitimately cross midnight, e.g. 22:00–06:00.
        return currentTime >= start || currentTime <= end;
    }

    private static DateTimeOffset ToUtc(DateOnly date, TimeZoneInfo timeZone)
    {
        var localMidnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localMidnight, timeZone));
    }

    private static DateTimeOffset? ToUtc(DateOnly date, TimeOnly time, TimeZoneInfo timeZone)
    {
        var localDateTime = date.ToDateTime(time, DateTimeKind.Unspecified);
        if (timeZone.IsInvalidTime(localDateTime)) return null;

        if (timeZone.IsAmbiguousTime(localDateTime))
        {
            var offset = timeZone.GetAmbiguousTimeOffsets(localDateTime).Max();
            return new DateTimeOffset(localDateTime, offset).ToUniversalTime();
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localDateTime, timeZone));
    }

    private static NotificationSettingsResponse ToResponse(NotificationSettings settings, int subscriptionCount, bool emailConfigured) => new(
        settings.Enabled,
        settings.MorningBriefEnabled,
        settings.MorningBriefTime.ToString("HH:mm", CultureInfo.InvariantCulture),
        settings.MiddayBriefEnabled,
        settings.MiddayBriefTime.ToString("HH:mm", CultureInfo.InvariantCulture),
        settings.EveningSummaryEnabled,
        settings.EveningSummaryTime.ToString("HH:mm", CultureInfo.InvariantCulture),
        settings.BlockRemindersEnabled,
        settings.BlockReminderMinutes,
        subscriptionCount,
        settings.EmailRemindersEnabled,
        emailConfigured,
        settings.TelegramRemindersEnabled);

    private static string BuildBriefBody(
        IReadOnlyCollection<TaskItem> todayTasks,
        IReadOnlyCollection<TaskItem> overdueTasks,
        IReadOnlyDictionary<Guid, string> projectNames)
    {
        var groupedToday = todayTasks
            .GroupBy(task => task.ProjectId)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key.HasValue && projectNames.TryGetValue(group.Key.Value, out var name) ? name : "Bez projektu")
            .ToArray();
        var projectParts = groupedToday.Take(5)
            .Select(group => $"{(group.Key.HasValue && projectNames.TryGetValue(group.Key.Value, out var name) ? name : "Bez projektu")} - {group.Count()}")
            .ToList();
        if (groupedToday.Length > projectParts.Count)
            projectParts.Add($"+{groupedToday.Length - projectParts.Count} projektów");

        var todayText = projectParts.Count == 0
            ? "Dziś bez zadań z terminem"
            : $"Dziś: {string.Join(", ", projectParts)}";
        return overdueTasks.Count == 0
            ? $"{todayText}."
            : $"{todayText}. Zaległe ({overdueTasks.Count}): {FormatTaskTitles(overdueTasks)}.";
    }

    private static string FormatTaskTitles(IReadOnlyCollection<TaskItem> tasks)
    {
        var titles = tasks.Take(3).Select(task => Truncate(task.Content, 60)).ToList();
        if (tasks.Count > titles.Count) titles.Add($"+{tasks.Count - titles.Count} więcej");
        return string.Join(", ", titles);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : $"{value[..Math.Max(0, maxLength - 1)]}…";
}

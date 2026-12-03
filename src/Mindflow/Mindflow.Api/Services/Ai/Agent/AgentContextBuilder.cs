using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Repositories;
using Mindflow.Api.Services.Ai.Dictation;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services.Ai.Agent;

/// <summary>Collects only what the agent may show the model: open task titles in a time window, project names, busy slots and numbers counted here.</summary>
public class AgentContextBuilder(MindflowDbContext db, IProjectRepository projectRepository)
{
    public const int MaxTasks = 200;
    public const int MaxTitle = 200;
    private const int MaxBusySlots = 150;
    public const int MaxOldOverdue = 40;
    private const int PastDays = 14;
    private const int FutureDays = 28;
    private const int BusyDays = 7;
    private const int PaceDays = 14;

    /// <param name="allOverdue">Analysis also sees open tasks overdue for longer than the usual window.</param>
    public async Task<AgentContext> BuildAsync(Guid userId, CancellationToken ct, bool allOverdue = false)
    {
        var timeZoneId = await db.Users.Where(u => u.Id == userId).Select(u => u.TimeZone).FirstOrDefaultAsync(ct);
        var zone = DictationContextBuilder.ResolveZone(timeZoneId);
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone);
        var today = DateOnly.FromDateTime(local.DateTime);

        var projects = await projectRepository.GetAccessibleForUserAsync(userId, ct);
        var projectIds = projects.Select(p => p.Id).ToList();
        var templateIds = projects.Select(p => p.StatusTemplateId).Distinct().ToList();
        var options = await db.ProjectStatusOptions.AsNoTracking()
            .Where(o => templateIds.Contains(o.TemplateId))
            .OrderBy(o => o.SortOrder)
            .ToListAsync(ct);
        var spaceIds = projects.Where(p => p.SpaceId != null).Select(p => p.SpaceId!.Value).Distinct().ToList();
        var spaceNames = await db.Spaces.AsNoTracking()
            .Where(s => spaceIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var pace = await ProjectPaceAsync(projectIds, today, zone, ct);
        var agentProjects = projects
            .Select((p, i) =>
            {
                var numbers = pace.GetValueOrDefault(p.Id) ?? new ProjectPace(0, 0, 0, 0, null);
                return new AgentProject(
                    $"P{i + 1}",
                    p.Id,
                    p.SpaceId,
                    p.Name,
                    p.StatusTemplateId,
                    p.StatusId,
                    options.Where(o => o.TemplateId == p.StatusTemplateId).Select(o => new AgentStatusOption(o.Id, o.Name)).ToList(),
                    p.SpaceId is Guid spaceId ? spaceNames.GetValueOrDefault(spaceId) : null,
                    numbers.Open,
                    numbers.Overdue,
                    numbers.Done14,
                    numbers.Minutes14,
                    numbers.LastNoteDays);
            })
            .ToList();

        var open = db.Tasks.AsNoTracking()
            .Where(t => t.UserId == userId || (t.ProjectId != null && projectIds.Contains(t.ProjectId.Value)))
            .Where(t => !t.IsCompleted && (t.Status == TaskStatus.NotStarted || t.Status == TaskStatus.InProgress))
            .Where(t => t.Recurrence == null || !t.Recurrence.IsEnabled);
        var from = today.AddDays(-PastDays);
        var to = today.AddDays(FutureDays);
        var old = allOverdue
            ? await open
                .Where(t => t.DueDate < from)
                .OrderBy(t => t.Priority).ThenBy(t => t.DueDate)
                .Take(MaxOldOverdue)
                .Select(t => new { t.Id, t.Content, t.ProjectId, t.Status, t.Priority, t.DueDate, t.DueTime, t.EstimatedHours, t.CreatedAt })
                .ToListAsync(ct)
            : [];
        var dated = old.OrderBy(t => t.DueDate).ThenBy(t => t.CreatedAt).Concat(await open
            .Where(t => t.DueDate >= from && t.DueDate <= to)
            .OrderBy(t => t.DueDate).ThenBy(t => t.DueTime == null).ThenBy(t => t.DueTime).ThenBy(t => t.CreatedAt)
            .Take(MaxTasks - old.Count)
            .Select(t => new { t.Id, t.Content, t.ProjectId, t.Status, t.Priority, t.DueDate, t.DueTime, t.EstimatedHours, t.CreatedAt })
            .ToListAsync(ct)).ToList();
        var undated = await open
            .Where(t => t.DueDate == null)
            .OrderByDescending(t => db.TaskActivityEvents.Where(e => e.TaskId == t.Id).Max(e => (DateTimeOffset?)e.OccurredAt) ?? t.CreatedAt)
            .Take(MaxTasks - dated.Count)
            .Select(t => new { t.Id, t.Content, t.ProjectId, t.Status, t.Priority, t.DueDate, t.DueTime, t.EstimatedHours, t.CreatedAt })
            .ToListAsync(ct);
        var picked = dated.Concat(undated).ToList();
        var taskIds = picked.Select(t => t.Id).ToList();
        var history = await db.TaskActivityEvents.AsNoTracking()
            .Where(e => e.TaskId != null && taskIds.Contains(e.TaskId.Value))
            .GroupBy(e => e.TaskId!.Value)
            .Select(g => new
            {
                TaskId = g.Key,
                Postponed = g.Count(e => e.EventType == TaskActivityEventType.TaskPostponed),
                Last = g.Max(e => e.OccurredAt)
            })
            .ToDictionaryAsync(row => row.TaskId, ct);
        var tasks = picked
            .Select((t, i) =>
            {
                var events = history.GetValueOrDefault(t.Id);
                var lastChange = events is not null && events.Last > t.CreatedAt ? events.Last : t.CreatedAt;
                return new AgentTask(
                    $"T{i + 1}", t.Id, CleanTitle(t.Content), t.ProjectId, t.Status, t.Priority, t.DueDate, t.DueTime, t.EstimatedHours,
                    events?.Postponed ?? 0,
                    DaysSince(t.CreatedAt, today, zone),
                    DaysSince(lastChange, today, zone),
                    t.DueDate < today ? today.DayNumber - t.DueDate.Value.DayNumber : null);
            })
            .ToList();

        return new AgentContext(today, TimeOnly.FromDateTime(local.DateTime), zone, agentProjects, tasks, await BusyAsync(userId, today, zone, tasks, ct));
    }

    private async Task<IReadOnlyList<AgentBusySlot>> BusyAsync(Guid userId, DateOnly today, TimeZoneInfo zone, IReadOnlyList<AgentTask> tasks, CancellationToken ct)
    {
        var start = StartOfDay(today, zone);
        var end = StartOfDay(today.AddDays(BusyDays), zone);
        var blocks = await db.CalendarBlocks.AsNoTracking()
            .Where(b => b.UserId == userId && b.StartAt < end && b.StartAt.AddMinutes(b.DurationMinutes) > start)
            .WithoutTrashedTasks(db)
            .OrderBy(b => b.StartAt)
            .Take(MaxBusySlots)
            .Select(b => new { b.StartAt, b.DurationMinutes, b.IsAllDay, b.TaskId })
            .ToListAsync(ct);

        var slots = new List<AgentBusySlot>();
        foreach (var block in blocks)
        {
            var taskRef = tasks.FirstOrDefault(t => t.Id == block.TaskId)?.Ref;
            if (block.IsAllDay)
            {
                var first = DateOnly.FromDateTime(block.StartAt.UtcDateTime);
                for (var day = 0; day < Math.Max(1, block.DurationMinutes / 1440); day++)
                {
                    var date = first.AddDays(day);
                    if (date >= today && date < today.AddDays(BusyDays)) slots.Add(new AgentBusySlot(date, null, null, taskRef));
                }
                continue;
            }

            var localStart = TimeZoneInfo.ConvertTime(block.StartAt, zone);
            var localEnd = localStart.AddMinutes(block.DurationMinutes);
            var startDate = DateOnly.FromDateTime(localStart.DateTime);
            var endTime = DateOnly.FromDateTime(localEnd.DateTime) > startDate ? new TimeOnly(23, 59) : TimeOnly.FromDateTime(localEnd.DateTime);
            slots.Add(new AgentBusySlot(startDate, TimeOnly.FromDateTime(localStart.DateTime), endTime, taskRef));
        }

        return slots;
    }

    private sealed record ProjectPace(int Open, int Overdue, int Done14, int Minutes14, int? LastNoteDays);

    /// <summary>Counts per project: open and overdue tasks, tasks completed and minutes logged in the last 14 days, days since the last log note.</summary>
    private async Task<Dictionary<Guid, ProjectPace>> ProjectPaceAsync(List<Guid> projectIds, DateOnly today, TimeZoneInfo zone, CancellationToken ct)
    {
        var firstDay = today.AddDays(1 - PaceDays);
        var since = StartOfDay(firstDay, zone);

        var open = await db.Tasks.AsNoTracking()
            .Where(t => t.ProjectId != null && projectIds.Contains(t.ProjectId.Value))
            .Where(t => !t.IsCompleted && (t.Status == TaskStatus.NotStarted || t.Status == TaskStatus.InProgress))
            .Where(t => t.Recurrence == null || !t.Recurrence.IsEnabled)
            .GroupBy(t => t.ProjectId!.Value)
            .Select(g => new { ProjectId = g.Key, Open = g.Count(), Overdue = g.Count(t => t.DueDate < today) })
            .ToDictionaryAsync(row => row.ProjectId, ct);
        var done = await db.TaskActivityEvents.AsNoTracking()
            .Where(e => e.ProjectId != null && projectIds.Contains(e.ProjectId.Value))
            .Where(e => e.EventType == TaskActivityEventType.TaskCompleted && e.OccurredAt >= since)
            .GroupBy(e => e.ProjectId!.Value)
            .Select(g => new { ProjectId = g.Key, Done = g.Select(e => e.TaskId).Distinct().Count() })
            .ToDictionaryAsync(row => row.ProjectId, row => row.Done, ct);
        var minutes = await db.TaskTimeEntries.AsNoTracking()
            .Where(e => e.ProjectId != null && projectIds.Contains(e.ProjectId.Value) && e.WorkDate >= firstDay)
            .GroupBy(e => e.ProjectId!.Value)
            .Select(g => new { ProjectId = g.Key, Minutes = g.Sum(e => e.DurationMinutes) })
            .ToDictionaryAsync(row => row.ProjectId, row => row.Minutes, ct);
        var nullableIds = projectIds.Select(id => (Guid?)id).ToList();
        var notes = await (
                from entry in db.ProgressEntries.AsNoTracking()
                where entry.Kind == ProgressEntryKind.Note
                from task in db.Tasks.Where(t => t.Id == entry.TaskId).DefaultIfEmpty()
                let projectId = entry.ProjectId ?? (task == null ? null : task.ProjectId)
                where nullableIds.Contains(projectId)
                group entry.CreatedAt by projectId into g
                select new { ProjectId = g.Key!.Value, Last = g.Max() })
            .ToDictionaryAsync(row => row.ProjectId, row => row.Last, ct);

        return projectIds.ToDictionary(id => id, id => new ProjectPace(
            open.GetValueOrDefault(id)?.Open ?? 0,
            open.GetValueOrDefault(id)?.Overdue ?? 0,
            done.GetValueOrDefault(id),
            minutes.GetValueOrDefault(id),
            notes.TryGetValue(id, out var last) ? DaysSince(last, today, zone) : null));
    }

    private static int DaysSince(DateTimeOffset at, DateOnly today, TimeZoneInfo zone) =>
        Math.Max(0, today.DayNumber - DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime).DayNumber);

    private static DateTimeOffset StartOfDay(DateOnly date, TimeZoneInfo zone)
    {
        var midnight = date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
    }

    private static string CleanTitle(string content)
    {
        var title = string.Join(' ', content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return title.Length <= MaxTitle ? title : title[..MaxTitle];
    }
}

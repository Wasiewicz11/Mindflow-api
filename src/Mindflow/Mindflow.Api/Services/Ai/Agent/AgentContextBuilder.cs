using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Repositories;
using Mindflow.Api.Services.Ai.Dictation;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Services.Ai.Agent;

/// <summary>Collects only what the agent may show the model: open task titles in a time window, project names and busy slots.</summary>
public class AgentContextBuilder(MindflowDbContext db, IProjectRepository projectRepository)
{
    public const int MaxTasks = 200;
    public const int MaxTitle = 200;
    private const int MaxBusySlots = 150;
    private const int PastDays = 14;
    private const int FutureDays = 28;
    private const int BusyDays = 7;

    public async Task<AgentContext> BuildAsync(Guid userId, CancellationToken ct)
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
        var agentProjects = projects
            .Select((p, i) => new AgentProject(
                $"P{i + 1}",
                p.Id,
                p.SpaceId,
                p.Name,
                p.StatusTemplateId,
                p.StatusId,
                options.Where(o => o.TemplateId == p.StatusTemplateId).Select(o => new AgentStatusOption(o.Id, o.Name)).ToList(),
                p.SpaceId is Guid spaceId ? spaceNames.GetValueOrDefault(spaceId) : null))
            .ToList();

        var open = db.Tasks.AsNoTracking()
            .Where(t => t.UserId == userId || (t.ProjectId != null && projectIds.Contains(t.ProjectId.Value)))
            .Where(t => !t.IsCompleted && (t.Status == TaskStatus.NotStarted || t.Status == TaskStatus.InProgress))
            .Where(t => t.Recurrence == null || !t.Recurrence.IsEnabled);
        var from = today.AddDays(-PastDays);
        var to = today.AddDays(FutureDays);
        var dated = await open
            .Where(t => t.DueDate >= from && t.DueDate <= to)
            .OrderBy(t => t.DueDate).ThenBy(t => t.DueTime == null).ThenBy(t => t.DueTime).ThenBy(t => t.CreatedAt)
            .Take(MaxTasks)
            .Select(t => new { t.Id, t.Content, t.ProjectId, t.Status, t.Priority, t.DueDate, t.DueTime, t.EstimatedHours })
            .ToListAsync(ct);
        var undated = await open
            .Where(t => t.DueDate == null)
            .OrderByDescending(t => db.TaskActivityEvents.Where(e => e.TaskId == t.Id).Max(e => (DateTimeOffset?)e.OccurredAt) ?? t.CreatedAt)
            .Take(MaxTasks - dated.Count)
            .Select(t => new { t.Id, t.Content, t.ProjectId, t.Status, t.Priority, t.DueDate, t.DueTime, t.EstimatedHours })
            .ToListAsync(ct);
        var tasks = dated.Concat(undated)
            .Select((t, i) => new AgentTask($"T{i + 1}", t.Id, CleanTitle(t.Content), t.ProjectId, t.Status, t.Priority, t.DueDate, t.DueTime, t.EstimatedHours))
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

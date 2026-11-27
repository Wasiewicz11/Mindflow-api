using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Data;
using Mindflow.Api.Exceptions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;

namespace Mindflow.Api.Services.Ai.Agent;

/// <summary>Applies and undoes agent actions through the regular services, so access checks, activity log, SignalR and Google sync stay in place.</summary>
public class AgentPlanExecutor(
    MindflowDbContext db,
    ITaskService taskService,
    ICalendarBlockService calendarBlockService,
    IProgressLogService progressLogService,
    IProjectService projectService,
    ILogger<AgentPlanExecutor> logger)
{
    private const string TaskChanged = "Zadanie zmieniło się od czasu propozycji.";
    private const string ProjectChanged = "Projekt zmienił się od czasu propozycji.";

    public async Task<IReadOnlyList<AgentActionResult>> ApplyAsync(AgentPlan plan, IReadOnlySet<int> selected, CancellationToken ct)
    {
        var createdTasks = new Dictionary<int, Guid>();
        var results = new List<AgentActionResult>();
        foreach (var action in plan.Actions.Where(a => selected.Contains(a.Id)))
        {
            Guid? parentTaskId = null;
            if (action.DependsOn is int parent)
            {
                if (!createdTasks.TryGetValue(parent, out var created))
                {
                    results.Add(Skipped(action, "Pominąłem, bo nowe zadanie nie zostało dodane."));
                    continue;
                }
                parentTaskId = created;
            }

            var result = await RunAsync(action, () => action.Kind switch
            {
                AgentActionKind.CreateTask => CreateTaskAsync(action),
                AgentActionKind.UpdateTask => UpdateTaskAsync(action, ct),
                AgentActionKind.ScheduleTask => ScheduleTaskAsync(action, parentTaskId ?? action.TaskId!.Value),
                AgentActionKind.AddProjectNote => AddProjectNoteAsync(action, ct),
                _ => SetProjectStatusAsync(action, action.StatusBefore, action.StatusAfter, ProjectChanged, ct)
            });
            if (action.Kind == AgentActionKind.CreateTask && result is { Status: AgentActionResultStatus.Applied, TaskId: Guid taskId })
                createdTasks[action.Id] = taskId;
            results.Add(result);
        }
        return results;
    }

    public async Task<IReadOnlyList<AgentActionResult>> UndoAsync(AgentPlan plan, IReadOnlyList<AgentActionResult> applied, CancellationToken ct)
    {
        var results = new List<AgentActionResult>();
        foreach (var done in applied.Where(r => r.Status == AgentActionResultStatus.Applied).Reverse())
        {
            if (plan.Actions.FirstOrDefault(a => a.Id == done.Id) is not { } action) continue;
            results.Add(await RunAsync(action, () => action.Kind switch
            {
                AgentActionKind.CreateTask => UndoCreateTaskAsync(action, done.TaskId!.Value),
                AgentActionKind.UpdateTask => UndoUpdateTaskAsync(action, ct),
                AgentActionKind.ScheduleTask => UndoScheduleTaskAsync(action, done),
                AgentActionKind.AddProjectNote => UndoProjectNoteAsync(action, done.EntryId!.Value, ct),
                _ => SetProjectStatusAsync(action, action.StatusAfter, action.StatusBefore, "Status projektu zmienił się od czasu zastosowania.", ct)
            }));
        }
        return results;
    }

    private async Task<AgentActionResult> CreateTaskAsync(AgentAction action)
    {
        var subtasks = action.Subtasks
            .Select((content, index) => new TaskSubtaskRequest(null, content, false, null, null, false, null, null, index))
            .ToList();
        var created = await taskService.CreateAsync(new CreateTaskRequest(
            action.Content!, null, action.Priority, null, action.DueDate, action.DueTime, action.EstimatedHours, action.ProjectId, null, subtasks));
        return created is null
            ? Failed(action, "Nie masz dostępu do tego projektu.")
            : Applied(action, taskId: created.Id, projectId: created.ProjectId);
    }

    private async Task<AgentActionResult> UpdateTaskAsync(AgentAction action, CancellationToken ct)
    {
        var current = await TaskStateAsync(action.TaskId!.Value, ct);
        if (current is null) return Skipped(action, "Zadanie zostało usunięte.");
        if (!Same(action.Fields, current, action.Before!)) return Skipped(action, TaskChanged);

        var updated = await taskService.UpdateAsync(action.TaskId.Value, Request(action.Fields, action.After!));
        return updated is null ? Failed(action, "Nie masz dostępu do tego projektu.") : Applied(action);
    }

    private async Task<AgentActionResult> ScheduleTaskAsync(AgentAction action, Guid taskId)
    {
        var block = await calendarBlockService.CreateAsync(new CreateCalendarBlockRequest(taskId, null, action.StartAt!.Value, action.DurationMinutes!.Value));
        return block is null
            ? Failed(action, "Nie masz dostępu do tego zadania.")
            : Applied(action, taskId: taskId, blockId: block.Id);
    }

    private async Task<AgentActionResult> AddProjectNoteAsync(AgentAction action, CancellationToken ct)
    {
        var entry = await progressLogService.AddAsync(ProgressLogTarget.ForProject(action.ProjectId!.Value), new ProgressEntryRequest(action.Content), ct);
        return Applied(action, entryId: entry.Id);
    }

    private async Task<AgentActionResult> SetProjectStatusAsync(AgentAction action, Guid? expected, Guid? target, string changed, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == action.ProjectId, ct);
        if (project?.SpaceId is not Guid spaceId) return Skipped(action, "Projekt został usunięty.");
        if (project.StatusId != expected || project.StatusTemplateId != action.StatusTemplateId) return Skipped(action, changed);

        await projectService.UpdateInSpaceForCurrentUserAsync(project.Id, spaceId, new UpdateProjectRequest(null, null, null, target, target is null));
        return Applied(action);
    }

    private async Task<AgentActionResult> UndoCreateTaskAsync(AgentAction action, Guid taskId) =>
        await taskService.DeleteAsync(taskId)
            ? Applied(action, taskId: taskId)
            : Skipped(action, "Zadanie zostało już usunięte.", taskId);

    private async Task<AgentActionResult> UndoUpdateTaskAsync(AgentAction action, CancellationToken ct)
    {
        var current = await TaskStateAsync(action.TaskId!.Value, ct);
        if (current is null) return Skipped(action, "Zadanie zostało usunięte.");
        if (!Same(action.Fields, current, action.After!)) return Skipped(action, "Zadanie zmieniło się od czasu zastosowania.");

        var updated = await taskService.UpdateAsync(action.TaskId.Value, Request(action.Fields, action.Before!));
        return updated is null ? Failed(action, "Nie masz dostępu do tego projektu.") : Applied(action);
    }

    private async Task<AgentActionResult> UndoScheduleTaskAsync(AgentAction action, AgentActionResult done) =>
        await calendarBlockService.DeleteAsync(done.BlockId!.Value)
            ? Applied(action, taskId: done.TaskId, blockId: done.BlockId)
            : Skipped(action, "Blok został już usunięty.", done.TaskId);

    private async Task<AgentActionResult> UndoProjectNoteAsync(AgentAction action, Guid entryId, CancellationToken ct)
    {
        try
        {
            await progressLogService.DeleteAsync(ProgressLogTarget.ForProject(action.ProjectId!.Value), entryId, ct);
            return Applied(action, entryId: entryId);
        }
        catch (NotFoundException)
        {
            return Skipped(action, "Wpis został już usunięty.");
        }
    }

    private async Task<AgentActionResult> RunAsync(AgentAction action, Func<Task<AgentActionResult>> run)
    {
        try
        {
            return await run();
        }
        catch (Exception ex) when (ex is ApiException or UnauthorizedAccessException)
        {
            db.ChangeTracker.Clear();
            return Failed(action, ex switch
            {
                NotFoundException => "Nie znaleziono: mogło zostać usunięte albo nie masz już dostępu.",
                ForbiddenException or UnauthorizedAccessException => "Nie masz do tego dostępu.",
                _ => ex.Message
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            logger.LogWarning("Agent action {Kind} #{ActionId} failed with {Error}.", action.Kind, action.Id, ex.GetType().Name);
            return Failed(action, "Nie udało się wykonać tej zmiany.");
        }
    }

    private Task<AgentTaskState?> TaskStateAsync(Guid taskId, CancellationToken ct) =>
        db.Tasks.AsNoTracking()
            .Where(t => t.Id == taskId)
            .Select(t => new AgentTaskState(t.DueDate, t.DueTime, t.Priority, t.ProjectId, t.Status))
            .FirstOrDefaultAsync(ct);

    private static bool Same(IReadOnlyList<string> fields, AgentTaskState current, AgentTaskState expected) =>
        fields.All(field => Equals(current.Value(field), expected.Value(field)));

    private static UpdateTaskRequest Request(IReadOnlyList<string> fields, AgentTaskState state) => new(
        null,
        null,
        fields.Contains("priority") ? state.Priority : null,
        fields.Contains("status") ? state.Status : null,
        fields.Contains("dueDate") ? state.DueDate : null,
        fields.Contains("dueDate") && state.DueDate is null,
        fields.Contains("dueTime") ? state.DueTime : null,
        fields.Contains("dueTime") && state.DueTime is null,
        null,
        false,
        fields.Contains("projectId") ? state.ProjectId : null,
        null,
        ClearProject: fields.Contains("projectId") && state.ProjectId is null);

    private static AgentActionResult Applied(AgentAction action, Guid? taskId = null, Guid? projectId = null, Guid? blockId = null, Guid? entryId = null) =>
        new(action.Id, AgentActionResultStatus.Applied, null, taskId ?? action.TaskId, projectId ?? action.ProjectId, blockId, entryId);

    private static AgentActionResult Skipped(AgentAction action, string message, Guid? taskId = null) =>
        new(action.Id, AgentActionResultStatus.Skipped, message, taskId ?? action.TaskId, action.ProjectId, null, null);

    private static AgentActionResult Failed(AgentAction action, string message) =>
        new(action.Id, AgentActionResultStatus.Failed, message, action.TaskId, action.ProjectId, null, null);
}

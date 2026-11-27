using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests.Ai;

public class AgentApplyApiTests(AgentApiFactory factory) : IClassFixture<AgentApiFactory>
{
    private const string Expired = "Propozycja wygasła, wyślij polecenie jeszcze raz";

    [LocalDatabaseFact]
    public async Task Apply_goes_through_the_services_and_undo_puts_everything_back()
    {
        var setup = await SetupAsync();
        var plan = await PlanAsync(setup, """
            {"summary":"ok","actions":[
              {"kind":"CreateTask","ref":"N1","content":"Przygotować makietę","projectRef":"P1","dueDate":"+1"},
              {"kind":"ScheduleTask","taskRef":"N1","date":"+1","start":"09:00","end":"11:00"},
              {"kind":"UpdateTask","taskRef":"T1","dueDate":"+1","priority":"P1"},
              {"kind":"UpdateTask","taskRef":"T2","projectRef":"P1"},
              {"kind":"AddProjectNote","projectRef":"P1","content":"Czekamy na klienta."},
              {"kind":"SetProjectStatus","projectRef":"P1","status":"Wstrzymany"}]}
            """);

        var applied = await ApplyAsync(setup.Client, plan.RunId, 0, 1, 2, 3, 4, 5);

        Assert.True(applied.CanUndo);
        Assert.All(applied.Results, r => Assert.Equal(AgentActionResultStatus.Applied, r.Status));
        var newTaskId = applied.Results[0].TaskId!.Value;
        var (newTask, block, call, invoice, entry, project) = await StateAsync(setup, newTaskId, applied.Results[1].BlockId, applied.Results[4].EntryId);
        Assert.Equal((setup.ProjectId, setup.Today.AddDays(1)), (newTask!.ProjectId, newTask.DueDate));
        Assert.Equal((newTaskId, 120), (block!.TaskId, block.DurationMinutes));
        Assert.Equal((setup.Today.AddDays(1), TaskPriority.P1), (call.DueDate, call.Priority));
        Assert.Equal(setup.ProjectId, invoice.ProjectId);
        Assert.Equal("Czekamy na klienta.", entry!.Content);
        Assert.Equal(setup.Paused, project.StatusId);
        var run = await factory.GetRunAsync(plan.RunId);
        Assert.Equal(AiAgentRunStatus.Applied, run.Status);
        Assert.NotNull(run.AppliedAt);

        var undo = await setup.Client.PostAsync($"/ai/agent/runs/{plan.RunId}/undo", null);
        var undone = await undo.Content.ReadFromJsonAsync<AgentUndoResponse>(MindflowApiFactory.Json);
        var again = await setup.Client.PostAsync($"/ai/agent/runs/{plan.RunId}/undo", null);

        Assert.Equal(HttpStatusCode.OK, undo.StatusCode);
        Assert.Equal([5, 4, 3, 2, 1, 0], undone!.Results.Select(r => r.Id));
        Assert.All(undone.Results, r => Assert.Equal(AgentActionResultStatus.Applied, r.Status));
        (newTask, block, call, invoice, entry, project) = await StateAsync(setup, newTaskId, applied.Results[1].BlockId, applied.Results[4].EntryId);
        Assert.NotNull(newTask!.DeletedAt);
        Assert.Null(block);
        Assert.Equal((setup.Today, TaskPriority.P3), (call.DueDate, call.Priority));
        Assert.Null(invoice.ProjectId);
        Assert.Null(entry);
        Assert.Equal(setup.Active, project.StatusId);
        Assert.Equal(AiAgentRunStatus.Undone, (await factory.GetRunAsync(plan.RunId)).Status);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [LocalDatabaseFact]
    public async Task Apply_skips_what_changed_meanwhile_and_actions_whose_new_task_was_not_added()
    {
        var setup = await SetupAsync();
        var plan = await PlanAsync(setup, """
            {"summary":"ok","actions":[
              {"kind":"UpdateTask","taskRef":"T1","dueDate":"+1"},
              {"kind":"UpdateTask","taskRef":"T2","dueDate":"+1"},
              {"kind":"CreateTask","content":"Przygotować makietę"},
              {"kind":"ScheduleTask","taskRef":"N1","date":"+1","start":"09:00","end":"10:00"},
              {"kind":"SetProjectStatus","projectRef":"P1","status":"Wstrzymany"},
              {"kind":"AddProjectNote","projectRef":"P1","content":"Czekamy na klienta."}]}
            """);
        await UpdateTaskAsync(setup.Client, setup.CallId, new { dueDate = setup.Today.AddDays(2) });
        await UpdateTaskAsync(setup.Client, setup.InvoiceId, new { priority = "P1" });
        await SetProjectStatusAsync(setup.ProjectId, setup.Done);

        var applied = await ApplyAsync(setup.Client, plan.RunId, 0, 1, 3, 4, 5);

        Assert.Equal(
            [
                (0, AgentActionResultStatus.Skipped, "Zadanie zmieniło się od czasu propozycji."),
                (1, AgentActionResultStatus.Applied, null),
                (3, AgentActionResultStatus.Skipped, "Pominąłem, bo nowe zadanie nie zostało dodane."),
                (4, AgentActionResultStatus.Skipped, "Projekt zmienił się od czasu propozycji."),
                (5, AgentActionResultStatus.Applied, null)
            ],
            applied.Results.Select(r => (r.Id, r.Status, r.Message)));
        var (_, _, call, invoice, _, project) = await StateAsync(setup, null, null, null);
        Assert.Equal(setup.Today.AddDays(2), call.DueDate);
        Assert.Equal((setup.Today.AddDays(1), TaskPriority.P1), (invoice.DueDate, invoice.Priority));
        Assert.Equal(setup.Done, project.StatusId);
        Assert.Equal(0, await factory.WithDbAsync(db => db.CalendarBlocks.CountAsync(b => b.UserId == setup.UserId)));
    }

    [LocalDatabaseFact]
    public async Task Service_errors_fail_one_action_without_stopping_the_rest()
    {
        var setup = await SetupAsync();
        var plan = await PlanAsync(setup, """
            {"summary":"ok","actions":[
              {"kind":"SetProjectStatus","projectRef":"P1","status":"Wstrzymany"},
              {"kind":"AddProjectNote","projectRef":"P1","content":"Wstrzymane do odwołania."}]}
            """);
        await factory.WithDbAsync(db => db.ProjectStatusOptions.Where(o => o.Id == setup.Paused).ExecuteDeleteAsync());

        var applied = await ApplyAsync(setup.Client, plan.RunId, 0, 1);

        Assert.Equal((AgentActionResultStatus.Failed, "Ten status nie należy do szablonu projektu."), (applied.Results[0].Status, applied.Results[0].Message));
        Assert.Equal(AgentActionResultStatus.Applied, applied.Results[1].Status);
    }

    [LocalDatabaseFact]
    public async Task Undo_leaves_a_task_that_changed_after_apply()
    {
        var setup = await SetupAsync();
        var plan = await PlanAsync(setup, """{"summary":"ok","actions":[{"kind":"UpdateTask","taskRef":"T1","dueDate":"+1"}]}""");
        await ApplyAsync(setup.Client, plan.RunId, 0);
        await UpdateTaskAsync(setup.Client, setup.CallId, new { dueDate = setup.Today.AddDays(3) });

        var undone = await (await setup.Client.PostAsync($"/ai/agent/runs/{plan.RunId}/undo", null)).Content.ReadFromJsonAsync<AgentUndoResponse>(MindflowApiFactory.Json);

        Assert.Equal((AgentActionResultStatus.Skipped, "Zadanie zmieniło się od czasu zastosowania."), (undone!.Results[0].Status, undone.Results[0].Message));
        Assert.Equal(setup.Today.AddDays(3), (await StateAsync(setup, null, null, null)).Call.DueDate);
    }

    [LocalDatabaseFact]
    public async Task Only_a_fresh_proposal_can_be_applied_and_only_once_undone_within_a_day()
    {
        var setup = await SetupAsync();
        const string json = """{"summary":"ok","actions":[{"kind":"AddProjectNote","projectRef":"P1","content":"Wpis."}]}""";
        var applied = await PlanAsync(setup, json);
        var expired = await PlanAsync(setup, json);
        var discarded = await PlanAsync(setup, json);
        var proposed = await PlanAsync(setup, json);
        await ApplyAsync(setup.Client, applied.RunId, 0);
        await setup.Client.PostAsync($"/ai/agent/runs/{discarded.RunId}/discard", null);
        await factory.WithDbAsync(db => db.AiAgentRuns.Where(r => r.Id == expired.RunId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, DateTimeOffset.UtcNow.AddHours(-2))));

        foreach (var runId in new[] { applied.RunId, expired.RunId, discarded.RunId })
        {
            var response = await setup.Client.PostAsJsonAsync($"/ai/agent/runs/{runId}/apply", new AgentApplyRequest([0]), MindflowApiFactory.Json);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(Expired, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.PostAsJsonAsync($"/ai/agent/runs/{proposed.RunId}/apply", new AgentApplyRequest([]), MindflowApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.PostAsync($"/ai/agent/runs/{proposed.RunId}/undo", null)).StatusCode);

        await factory.WithDbAsync(db => db.AiAgentRuns.Where(r => r.Id == applied.RunId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.AppliedAt, DateTimeOffset.UtcNow.AddHours(-25))));
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.PostAsync($"/ai/agent/runs/{applied.RunId}/undo", null)).StatusCode);
        Assert.Equal(1, await factory.WithDbAsync(db => db.ProgressEntries.CountAsync(e => e.ProjectId == setup.ProjectId)));
    }

    [LocalDatabaseFact]
    public async Task Apply_and_undo_need_the_agent_and_the_owner()
    {
        var setup = await SetupAsync();
        var plan = await PlanAsync(setup, """{"summary":"ok","actions":[{"kind":"AddProjectNote","projectRef":"P1","content":"Wpis."}]}""");
        var stranger = await factory.CreateAgentUserAsync();
        using var strangerClient = factory.CreateUserClient(stranger.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await strangerClient.PostAsJsonAsync($"/ai/agent/runs/{plan.RunId}/apply", new AgentApplyRequest([0]), MindflowApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await strangerClient.PostAsync($"/ai/agent/runs/{plan.RunId}/undo", null)).StatusCode);

        await factory.WithDbAsync(db => db.UserAiSettings.Where(s => s.UserId == setup.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.AgentEnabled, false)));
        Assert.Equal(HttpStatusCode.Forbidden, (await setup.Client.PostAsJsonAsync($"/ai/agent/runs/{plan.RunId}/apply", new AgentApplyRequest([0]), MindflowApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await setup.Client.PostAsync($"/ai/agent/runs/{plan.RunId}/undo", null)).StatusCode);
        Assert.Equal(AiAgentRunStatus.Proposed, (await factory.GetRunAsync(plan.RunId)).Status);
    }

    private sealed record Setup(HttpClient Client, Guid UserId, Guid ProjectId, Guid CallId, Guid InvoiceId, Guid Active, Guid Paused, Guid Done, DateOnly Today);

    private async Task<Setup> SetupAsync()
    {
        var user = await factory.CreateAgentUserAsync();
        var client = factory.CreateUserClient(user.Id);
        var space = await factory.CreateSpaceAsync(user.Id);
        var project = await factory.CreateProjectAsync(user.Id, "Rendmark", space.Id);
        var statuses = await factory.WithDbAsync(db => db.ProjectStatusOptions.Where(o => o.TemplateId == project.StatusTemplateId).ToDictionaryAsync(o => o.Name, o => o.Id));
        await SetProjectStatusAsync(project.Id, statuses["W toku"]);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw")).DateTime);
        var call = await CreateTaskAsync(client, new CreateTaskRequest("Telefon do klienta", null, TaskPriority.P3, null, today, null, null, project.Id, null, null));
        var invoice = await CreateTaskAsync(client, new CreateTaskRequest("Faktura", null, TaskPriority.P3, null, today, null, null, null, null, null));
        return new Setup(client, user.Id, project.Id, call.Id, invoice.Id, statuses["W toku"], statuses["Wstrzymany"], statuses["Zakończony"], today);
    }

    private async Task<AgentPlanResponse> PlanAsync(Setup setup, string json)
    {
        factory.Engine.Respond(json
            .Replace("\"+1\"", $"\"{setup.Today.AddDays(1):yyyy-MM-dd}\""));
        var response = await setup.Client.PostAsJsonAsync("/ai/agent/plan", new AgentPlanRequest("polecenie", null), MindflowApiFactory.Json);
        response.EnsureSuccessStatusCode();
        var plan = (await response.Content.ReadFromJsonAsync<AgentPlanResponse>(MindflowApiFactory.Json))!;
        Assert.Empty(plan.Warnings);
        return plan;
    }

    private static async Task<AgentApplyResponse> ApplyAsync(HttpClient client, Guid runId, params int[] actionIds)
    {
        var response = await client.PostAsJsonAsync($"/ai/agent/runs/{runId}/apply", new AgentApplyRequest(actionIds), MindflowApiFactory.Json);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AgentApplyResponse>(MindflowApiFactory.Json))!;
    }

    private async Task<(TaskItem? NewTask, CalendarBlock? Block, TaskItem Call, TaskItem Invoice, ProgressEntry? Entry, Project Project)> StateAsync(
        Setup setup, Guid? newTaskId, Guid? blockId, Guid? entryId) =>
        await factory.WithDbAsync(async db => (
            await db.Tasks.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(t => t.Id == newTaskId),
            await db.CalendarBlocks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == blockId),
            await db.Tasks.AsNoTracking().SingleAsync(t => t.Id == setup.CallId),
            await db.Tasks.AsNoTracking().SingleAsync(t => t.Id == setup.InvoiceId),
            await db.ProgressEntries.AsNoTracking().FirstOrDefaultAsync(e => e.Id == entryId),
            await db.Projects.AsNoTracking().SingleAsync(p => p.Id == setup.ProjectId)));

    private Task SetProjectStatusAsync(Guid projectId, Guid statusId) =>
        factory.WithDbAsync(db => db.Projects.Where(p => p.Id == projectId).ExecuteUpdateAsync(s => s.SetProperty(p => p.StatusId, statusId)));

    private static async Task UpdateTaskAsync(HttpClient client, Guid taskId, object changes)
    {
        var response = await client.PutAsJsonAsync($"/tasks/{taskId}", changes);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<TaskDetailResponse> CreateTaskAsync(HttpClient client, CreateTaskRequest request)
    {
        var response = await client.PostAsJsonAsync("/tasks", request, MindflowApiFactory.Json);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json))!;
    }
}

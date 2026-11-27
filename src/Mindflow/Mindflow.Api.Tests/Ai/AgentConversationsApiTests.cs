using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests.Ai;

public class AgentConversationsApiTests(AgentApiFactory factory) : IClassFixture<AgentApiFactory>
{
    private const string Conversations = "/ai/agent/conversations";

    [LocalDatabaseFact]
    public async Task List_shows_recent_conversations_newest_first_with_title_and_counts()
    {
        var setup = await SetupAsync();
        var first = await PlanAsync(setup.Client, "zapisz w Rendmarku dwa wpisy", null, Notes(2));
        await ApplyAsync(setup.Client, first, 0, 1);
        var second = await PlanAsync(setup.Client, "dopisz trzeci", first, Notes(1));
        await ApplyAsync(setup.Client, second, 0);
        var third = await PlanAsync(setup.Client, "i czwarty", second, Notes(1));
        var undone = await PlanAsync(setup.Client, "zapisz wpis", null, Notes(2));
        await ApplyAsync(setup.Client, undone, 0, 1);
        (await setup.Client.PostAsync($"/ai/agent/runs/{undone}/undo", null)).EnsureSuccessStatusCode();
        var longCommand = "przesuń   wszystkie zadania\nz dzisiaj na jutro, " + new string('x', 100);
        var latest = await PlanAsync(setup.Client, longCommand, null, Notes(0));
        var old = await PlanAsync(setup.Client, "stare polecenie", null, Notes(0));
        await factory.WithDbAsync(db => db.AiAgentRuns.Where(r => r.Id == old)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, DateTimeOffset.UtcNow.AddDays(-91))));
        var stranger = await factory.CreateAgentUserAsync();
        using var strangerClient = factory.CreateUserClient(stranger.Id);
        await PlanAsync(strangerClient, "cudze polecenie", null, Notes(0));

        var response = await setup.Client.GetAsync(Conversations);
        var list = await response.Content.ReadFromJsonAsync<List<AgentConversationResponse>>(MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([latest, undone, first], list!.Select(c => c.Id));
        Assert.Equal(("zapisz w Rendmarku dwa wpisy", third, 3, 3), (list[2].Title, list[2].LastRunId, list[2].Turns, list[2].AppliedChanges));
        Assert.Equal(("zapisz wpis", undone, 1, 0), (list[1].Title, list[1].LastRunId, list[1].Turns, list[1].AppliedChanges));
        Assert.Equal(("przesuń wszystkie zadania z dzisiaj na jutro, " + new string('x', 100))[..79] + "…", list[0].Title);
        Assert.Equal(80, list[0].Title.Length);
        Assert.True(list[0].UpdatedAt > list[1].UpdatedAt && list[1].UpdatedAt > list[2].UpdatedAt);

        using var json = JsonDocument.Parse(await (await setup.Client.GetAsync($"{Conversations}?limit=1")).Content.ReadAsStringAsync());
        Assert.Equal([latest], json.RootElement.EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));
        Assert.Equal(
            ["id", "title", "updatedAt", "lastRunId", "turns", "appliedChanges"],
            json.RootElement[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.GetAsync($"{Conversations}?limit=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Client.GetAsync($"{Conversations}?limit=101")).StatusCode);
    }

    [LocalDatabaseFact]
    public async Task Conversation_rebuilds_every_turn_with_actions_and_results()
    {
        var setup = await SetupAsync();
        factory.Engine.Respond("""
            {"transcript":"","summary":"Przesunę telefon na jutro.","actions":[
              {"kind":"UpdateTask","taskRef":"T1","dueDate":"TOMORROW"},
              {"kind":"UpdateTask","taskRef":"T9","priority":"P1"}]}
            """.Replace("TOMORROW", setup.Today.AddDays(1).ToString("yyyy-MM-dd")));
        var moved = await PlanResponseAsync(setup.Client, "przesuń telefon na jutro", null);
        await ApplyAsync(setup.Client, moved.RunId, 0);
        (await setup.Client.PostAsync($"/ai/agent/runs/{moved.RunId}/undo", null)).EnsureSuccessStatusCode();
        var noted = await PlanAsync(setup.Client, "zapisz w Rendmarku wpis", moved.RunId, Notes(1));
        await ApplyAsync(setup.Client, noted, 0);
        var proposed = await PlanAsync(setup.Client, "i jeszcze jeden", noted, Notes(1));
        await factory.WithDbAsync(db => db.Database.ExecuteSqlAsync($"update ai_agent_runs set plan_json = plan_json - 'warnings' where id = {proposed}"));

        var response = await setup.Client.GetAsync($"{Conversations}/{moved.RunId}");
        var body = await response.Content.ReadAsStringAsync();
        var conversation = JsonSerializer.Deserialize<AgentConversationDetailResponse>(body, MindflowApiFactory.Json)!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(moved.RunId, conversation.Id);
        Assert.Equal([moved.RunId, noted, proposed], conversation.Turns.Select(t => t.RunId));

        var undone = conversation.Turns[0];
        Assert.Equal(
            ("przesuń telefon na jutro", AiAgentInputKind.Text, "Przesunę telefon na jutro.", AiAgentRunStatus.Undone, false, false),
            (undone.Command, undone.InputKind, undone.Summary, undone.Status, undone.CanApply, undone.CanUndo));
        Assert.Equal(JsonSerializer.Serialize(moved.Actions, MindflowApiFactory.Json), JsonSerializer.Serialize(undone.Actions, MindflowApiFactory.Json));
        Assert.Equal(moved.Warnings, undone.Warnings);
        Assert.Equal([(0, AgentActionResultStatus.Applied, setup.CallId)], undone.Results!.Select(r => (r.Id, r.Status, r.TaskId!.Value)));
        Assert.Equal([(0, AgentActionResultStatus.Applied)], undone.UndoResults!.Select(r => (r.Id, r.Status)));

        var applied = conversation.Turns[1];
        Assert.Equal((AiAgentRunStatus.Applied, false, true), (applied.Status, applied.CanApply, applied.CanUndo));
        Assert.Equal((AgentActionKind.AddProjectNote, setup.ProjectId), (applied.Actions[0].Kind, applied.Actions[0].ProjectId));
        Assert.NotNull(Assert.Single(applied.Results!).EntryId);
        Assert.Null(applied.UndoResults);

        var open = conversation.Turns[2];
        Assert.Equal((AiAgentRunStatus.Proposed, true, false), (open.Status, open.CanApply, open.CanUndo));
        Assert.Null(open.Results);
        Assert.Empty(open.Warnings);

        using var json = JsonDocument.Parse(body);
        var turns = json.RootElement.GetProperty("turns");
        Assert.Equal(["id", "turns"], json.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(
            ["runId", "createdAt", "command", "inputKind", "summary", "status", "actions", "warnings", "results", "undoResults", "canApply", "canUndo"],
            turns[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(
            ["runId", "createdAt", "command", "inputKind", "summary", "status", "actions", "warnings", "results", "canApply", "canUndo"],
            turns[2].EnumerateObject().Select(p => p.Name));
        Assert.Equal(("Undone", "Text", JsonValueKind.Null), (turns[0].GetProperty("status").GetString(), turns[0].GetProperty("inputKind").GetString(), turns[2].GetProperty("results").ValueKind));
        Assert.Equal(["id", "kind", "title", "taskId", "projectId", "dependsOn", "changes"], turns[0].GetProperty("actions")[0].EnumerateObject().Select(p => p.Name));
    }

    [LocalDatabaseFact]
    public async Task Apply_and_undo_are_offered_only_within_their_windows()
    {
        var setup = await SetupAsync();
        var stale = await PlanAsync(setup.Client, "stara propozycja", null, Notes(1));
        await factory.WithDbAsync(db => db.AiAgentRuns.Where(r => r.Id == stale)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.CreatedAt, DateTimeOffset.UtcNow.AddHours(-2))));
        var late = await PlanAsync(setup.Client, "dawno zatwierdzone", null, Notes(1));
        await ApplyAsync(setup.Client, late, 0);
        await factory.WithDbAsync(db => db.AiAgentRuns.Where(r => r.Id == late)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.AppliedAt, DateTimeOffset.UtcNow.AddHours(-25))));
        var discarded = await PlanAsync(setup.Client, "odrzucone", null, Notes(1));
        (await setup.Client.PostAsync($"/ai/agent/runs/{discarded}/discard", null)).EnsureSuccessStatusCode();
        factory.Engine.Respond("""{"transcript":"","summary":"Wstrzymam.","actions":[{"kind":"SetProjectStatus","projectRef":"P1","status":"Wstrzymany"}]}""");
        var failed = (await PlanResponseAsync(setup.Client, "wstrzymaj Rendmark", null)).RunId;
        await factory.WithDbAsync(db => db.ProjectStatusOptions.Where(o => o.Id == setup.Paused).ExecuteDeleteAsync());
        await ApplyAsync(setup.Client, failed, 0);

        Assert.Equal((AiAgentRunStatus.Proposed, false, false), Flags(await TurnAsync(setup.Client, stale)));
        Assert.Equal((AiAgentRunStatus.Applied, false, false), Flags(await TurnAsync(setup.Client, late)));
        Assert.Equal((AiAgentRunStatus.Discarded, false, false), Flags(await TurnAsync(setup.Client, discarded)));
        var nothingApplied = await TurnAsync(setup.Client, failed);
        Assert.Equal((AiAgentRunStatus.Applied, false, false), Flags(nothingApplied));
        Assert.Equal(AgentActionResultStatus.Failed, Assert.Single(nothingApplied.Results!).Status);
    }

    [LocalDatabaseFact]
    public async Task Delete_removes_every_run_of_the_conversation_and_only_for_its_owner()
    {
        var setup = await SetupAsync();
        var first = await PlanAsync(setup.Client, "zapisz wpis", null, Notes(1));
        await ApplyAsync(setup.Client, first, 0);
        var second = await PlanAsync(setup.Client, "i drugi", first, Notes(1));
        var other = await PlanAsync(setup.Client, "inna rozmowa", null, Notes(0));
        var stranger = await factory.CreateAgentUserAsync();
        using var strangerClient = factory.CreateUserClient(stranger.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await strangerClient.GetAsync($"{Conversations}/{first}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await strangerClient.DeleteAsync($"{Conversations}/{first}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Client.GetAsync($"{Conversations}/{second}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Client.GetAsync($"{Conversations}/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(2, await factory.WithDbAsync(db => db.AiAgentRuns.CountAsync(r => r.Id == first || r.Id == second)));

        var deleted = await setup.Client.DeleteAsync($"{Conversations}/{first}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(0, await factory.WithDbAsync(db => db.AiAgentRuns.CountAsync(r => r.Id == first || r.Id == second)));
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Client.GetAsync($"{Conversations}/{first}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Client.DeleteAsync($"{Conversations}/{first}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Client.PostAsync($"/ai/agent/runs/{first}/undo", null)).StatusCode);
        Assert.Equal([other], (await setup.Client.GetFromJsonAsync<List<AgentConversationResponse>>(Conversations, MindflowApiFactory.Json))!.Select(c => c.Id));
        Assert.Equal(1, await factory.WithDbAsync(db => db.ProgressEntries.CountAsync(e => e.ProjectId == setup.ProjectId)));
    }

    [LocalDatabaseFact]
    public async Task Conversations_need_the_agent()
    {
        var setup = await SetupAsync();
        var run = await PlanAsync(setup.Client, "zapisz wpis", null, Notes(0));
        await factory.WithDbAsync(db => db.UserAiSettings.Where(s => s.UserId == setup.UserId).ExecuteUpdateAsync(s => s.SetProperty(x => x.AgentEnabled, false)));

        Assert.Equal(HttpStatusCode.Forbidden, (await setup.Client.GetAsync(Conversations)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await setup.Client.GetAsync($"{Conversations}/{run}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await setup.Client.DeleteAsync($"{Conversations}/{run}")).StatusCode);
        Assert.Equal(1, await factory.WithDbAsync(db => db.AiAgentRuns.CountAsync(r => r.Id == run)));
    }

    private sealed record Setup(HttpClient Client, Guid UserId, Guid ProjectId, Guid CallId, Guid Paused, DateOnly Today);

    private async Task<Setup> SetupAsync()
    {
        var user = await factory.CreateAgentUserAsync();
        var client = factory.CreateUserClient(user.Id);
        var space = await factory.CreateSpaceAsync(user.Id);
        var project = await factory.CreateProjectAsync(user.Id, "Rendmark", space.Id);
        var statuses = await factory.WithDbAsync(db => db.ProjectStatusOptions.Where(o => o.TemplateId == project.StatusTemplateId).ToDictionaryAsync(o => o.Name, o => o.Id));
        await factory.WithDbAsync(db => db.Projects.Where(p => p.Id == project.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.StatusId, statuses["W toku"])));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw")).DateTime);
        var response = await client.PostAsJsonAsync("/tasks", new CreateTaskRequest("Telefon do klienta", null, TaskPriority.P3, null, today, null, null, project.Id, null, null), MindflowApiFactory.Json);
        response.EnsureSuccessStatusCode();
        var call = (await response.Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json))!;
        return new Setup(client, user.Id, project.Id, call.Id, statuses["Wstrzymany"], today);
    }

    private static string Notes(int count) =>
        "{\"transcript\":\"\",\"summary\":\"Zapiszę wpisy.\",\"actions\":["
        + string.Join(',', Enumerable.Range(1, count).Select(i => $"{{\"kind\":\"AddProjectNote\",\"projectRef\":\"P1\",\"content\":\"Wpis {i}.\"}}"))
        + "]}";

    private async Task<Guid> PlanAsync(HttpClient client, string command, Guid? previousRunId, string json)
    {
        factory.Engine.Respond(json);
        return (await PlanResponseAsync(client, command, previousRunId)).RunId;
    }

    private static async Task<AgentPlanResponse> PlanResponseAsync(HttpClient client, string command, Guid? previousRunId)
    {
        var response = await client.PostAsJsonAsync("/ai/agent/plan", new AgentPlanRequest(command, previousRunId), MindflowApiFactory.Json);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AgentPlanResponse>(MindflowApiFactory.Json))!;
    }

    private static async Task ApplyAsync(HttpClient client, Guid runId, params int[] actionIds)
    {
        var response = await client.PostAsJsonAsync($"/ai/agent/runs/{runId}/apply", new AgentApplyRequest(actionIds), MindflowApiFactory.Json);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<AgentConversationTurnResponse> TurnAsync(HttpClient client, Guid conversationId)
    {
        var conversation = await client.GetFromJsonAsync<AgentConversationDetailResponse>($"{Conversations}/{conversationId}", MindflowApiFactory.Json);
        return Assert.Single(conversation!.Turns);
    }

    private static (AiAgentRunStatus, bool, bool) Flags(AgentConversationTurnResponse turn) => (turn.Status, turn.CanApply, turn.CanUndo);
}

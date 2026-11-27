using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests.Ai;

public class AgentPlanApiTests(AgentApiFactory factory) : IClassFixture<AgentApiFactory>
{
    private const string Plan = "/ai/agent/plan";
    private static readonly Regex Guids = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

    [LocalDatabaseFact]
    public async Task Plan_maps_refs_back_to_ids_and_changes_nothing_but_the_run()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        var space = await factory.CreateSpaceAsync(user.Id);
        var project = await factory.CreateProjectAsync(user.Id, "Rendmark", space.Id);
        var today = Today();
        var task = await CreateTaskAsync(client, new CreateTaskRequest("Telefon do klienta", "Numer: 600 100 200", null, null, today, null, null, project.Id, null, null));
        factory.Engine.Respond("""
            {"transcript":"","summary":"Przesuwam telefon na jutro.","actions":[
              {"kind":"UpdateTask","taskRef":"T1","dueDate":"TOMORROW"},
              {"kind":"AddProjectNote","projectRef":"P1","content":"Czekamy na klienta."},
              {"kind":"UpdateTask","taskRef":"T9","priority":"P1"}]}
            """.Replace("TOMORROW", today.AddDays(1).ToString("yyyy-MM-dd")));

        var response = await client.PostAsJsonAsync(Plan, new AgentPlanRequest("przesuń telefon na jutro i zapisz w Rendmarku, że czekamy na klienta", null), MindflowApiFactory.Json);
        var plan = await response.Content.ReadFromJsonAsync<AgentPlanResponse>(MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("przesuń telefon na jutro i zapisz w Rendmarku, że czekamy na klienta", plan!.Transcript);
        Assert.Equal("Przesuwam telefon na jutro.", plan.Summary);
        Assert.Equal((AgentActionKind.UpdateTask, task.Id, project.Id, "Telefon do klienta"), (plan.Actions[0].Kind, plan.Actions[0].TaskId, plan.Actions[0].ProjectId, plan.Actions[0].Title));
        Assert.Equal(("Termin", "dziś"), (plan.Actions[0].Changes[0].Label, plan.Actions[0].Changes[0].Before));
        Assert.StartsWith("jutro (", plan.Actions[0].Changes[0].After);
        Assert.Equal((AgentActionKind.AddProjectNote, project.Id, "Rendmark"), (plan.Actions[1].Kind, plan.Actions[1].ProjectId, plan.Actions[1].Title));
        Assert.Equal(["Pominąłem zmianę: nie znam zadania T9."], plan.Warnings);
        Assert.Equal((AiProvider.Gemini, "server", 1), (plan.Provider, plan.Source, plan.Usage.Used));

        Assert.DoesNotMatch(Guids, factory.Engine.LastPrompt);
        Assert.DoesNotContain("600 100 200", factory.Engine.LastPrompt);
        Assert.Contains("\"title\":\"Telefon do klienta\"", factory.Engine.LastPrompt);

        var run = await factory.GetRunAsync(plan.RunId);
        Assert.Equal((AiAgentRunStatus.Proposed, AiAgentInputKind.Text, user.Id), (run.Status, run.InputKind, run.UserId));
        Assert.Contains(task.Id.ToString(), run.PlanJson);
        var stored = await client.GetFromJsonAsync<TaskDetailResponse>($"/tasks/{task.Id}", MindflowApiFactory.Json);
        Assert.Equal(today, stored!.DueDate);
        Assert.Empty(await client.GetFromJsonAsync<List<ProgressEntryResponse>>($"/projects/{project.Id}/log", MindflowApiFactory.Json) ?? []);
    }

    [LocalDatabaseFact]
    public async Task Response_follows_the_agreed_json_shape()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        factory.Engine.Respond("""{"transcript":"","summary":"Dodaję.","actions":[{"kind":"CreateTask","content":"Kupić mleko","priority":"P2"}]}""");

        var response = await client.PostAsJsonAsync(Plan, new { text = "dodaj kupić mleko" });
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        var action = root.GetProperty("actions")[0];

        Assert.Equal(
            ["runId", "transcript", "summary", "actions", "warnings", "provider", "model", "source", "usage", "lite"],
            root.EnumerateObject().Select(p => p.Name));
        Assert.Equal(["id", "kind", "title", "taskId", "projectId", "dependsOn", "changes"], action.EnumerateObject().Select(p => p.Name));
        Assert.Equal("CreateTask", action.GetProperty("kind").GetString());
        Assert.Equal(0, action.GetProperty("id").GetInt32());
        Assert.Equal(JsonValueKind.Null, action.GetProperty("dependsOn").ValueKind);
        Assert.Equal("""{"field":"priority","label":"Priorytet","before":null,"after":"P2"}""", action.GetProperty("changes")[0].GetRawText());
        Assert.Equal("Gemini", root.GetProperty("provider").GetString());
        Assert.Equal(["used", "limit"], root.GetProperty("usage").EnumerateObject().Select(p => p.Name));
    }

    [LocalDatabaseFact]
    public async Task Correction_discards_the_previous_proposal_and_shows_it_to_the_model()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        factory.Engine.Respond("""{"transcript":"","summary":"Przesuwam 3 zadania.","actions":[]}""");
        var first = await PlanAsync(client, new AgentPlanRequest("przesuń wszystko na jutro", null));

        factory.Engine.Respond("""{"transcript":"","summary":"Przesuwam 2 zadania.","actions":[]}""");
        var second = await PlanAsync(client, new AgentPlanRequest("bez faktury", first.RunId));

        Assert.Contains("<<<przesuń wszystko na jutro>>>", factory.Engine.LastPrompt);
        Assert.Contains("<<<Przesuwam 3 zadania.>>>", factory.Engine.LastPrompt);
        Assert.Contains("nowe polecenie ją poprawia", factory.Engine.LastPrompt);
        Assert.Equal(AiAgentRunStatus.Discarded, (await factory.GetRunAsync(first.RunId)).Status);
        Assert.Equal(first.RunId, (await factory.GetRunAsync(second.RunId)).PreviousRunId);
    }

    [LocalDatabaseFact]
    public async Task Continuation_after_an_applied_run_keeps_it_and_its_undo()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        var space = await factory.CreateSpaceAsync(user.Id);
        await factory.CreateProjectAsync(user.Id, "Rendmark", space.Id);
        factory.Engine.Respond("""{"transcript":"","summary":"Zapiszę wpis.","actions":[{"kind":"AddProjectNote","projectRef":"P1","content":"Czekamy na klienta."}]}""");
        var first = await PlanAsync(client, new AgentPlanRequest("zapisz w Rendmarku, że czekamy na klienta", null));
        await ApplyAsync(client, first.RunId, 0);

        factory.Engine.Respond("""{"transcript":"","summary":"Dopiszę termin.","actions":[]}""");
        var second = await PlanAsync(client, new AgentPlanRequest("dopisz jeszcze, że do piątku", first.RunId));

        Assert.Contains("1. Polecenie: <<<zapisz w Rendmarku, że czekamy na klienta>>>", factory.Engine.LastPrompt);
        Assert.Contains("Wynik: zatwierdzono 1 z 1 zmiany.", factory.Engine.LastPrompt);
        Assert.Contains("To kolejne polecenie w tej rozmowie.", factory.Engine.LastPrompt);
        Assert.DoesNotContain("nowe polecenie ją poprawia", factory.Engine.LastPrompt);
        Assert.Equal(AiAgentRunStatus.Applied, (await factory.GetRunAsync(first.RunId)).Status);
        Assert.Equal(first.RunId, (await factory.GetRunAsync(second.RunId)).PreviousRunId);

        var undo = await client.PostAsync($"/ai/agent/runs/{first.RunId}/undo", null);

        Assert.Equal(HttpStatusCode.OK, undo.StatusCode);
        Assert.Equal(AiAgentRunStatus.Undone, (await factory.GetRunAsync(first.RunId)).Status);
        Assert.Equal(AiAgentRunStatus.Proposed, (await factory.GetRunAsync(second.RunId)).Status);
    }

    [LocalDatabaseFact]
    public async Task Prompt_brings_the_last_six_turns_of_the_conversation_without_ids()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        var space = await factory.CreateSpaceAsync(user.Id);
        await factory.CreateProjectAsync(user.Id, "Rendmark", space.Id);
        const string note = """{"kind":"AddProjectNote","projectRef":"P1","content":"Wpis."}""";
        Guid? previous = null;

        async Task<Guid> TurnAsync(int step, params string[] actions)
        {
            factory.Engine.Respond($$"""{"transcript":"","summary":"podsumowanie {{step}}","actions":[{{string.Join(',', actions)}}]}""");
            previous = (await PlanAsync(client, new AgentPlanRequest($"krok {step}", previous))).RunId;
            return previous.Value;
        }

        await TurnAsync(1, note);
        await ApplyAsync(client, await TurnAsync(2, note), 0);
        await ApplyAsync(client, await TurnAsync(3, note, note), 1);
        var undone = await TurnAsync(4, note);
        await ApplyAsync(client, undone, 0);
        (await client.PostAsync($"/ai/agent/runs/{undone}/undo", null)).EnsureSuccessStatusCode();
        (await client.PostAsync($"/ai/agent/runs/{await TurnAsync(5, note)}/discard", null)).EnsureSuccessStatusCode();
        await TurnAsync(6);
        await TurnAsync(7, note);
        await TurnAsync(8);

        var prompt = factory.Engine.LastPrompt!;
        var turns = Regex.Matches(prompt, @"\d\. Polecenie: <<<(krok \d)>>>\s+Twoje podsumowanie: <<<(podsumowanie \d)>>>\s+Wynik: ([^.\n]+)\.")
            .Select(m => $"{m.Groups[1].Value} | {m.Groups[2].Value} | {m.Groups[3].Value}");

        Assert.Equal(
            [
                "krok 2 | podsumowanie 2 | zatwierdzono 1 z 1 zmiany",
                "krok 3 | podsumowanie 3 | zatwierdzono 1 z 2 zmian",
                "krok 4 | podsumowanie 4 | cofnięto",
                "krok 5 | podsumowanie 5 | odrzucono",
                "krok 6 | podsumowanie 6 | bez propozycji zmian",
                "krok 7 | podsumowanie 7 | czeka na zatwierdzenie"
            ],
            turns);
        Assert.DoesNotContain("krok 1", prompt);
        Assert.Contains("nowe polecenie ją poprawia", prompt);
        Assert.DoesNotMatch(Guids, prompt);
    }

    [LocalDatabaseFact]
    public async Task Discard_marks_the_proposal_and_is_safe_to_repeat()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        var plan = await PlanAsync(client, new AgentPlanRequest("zrób porządek", null));

        var first = await client.PostAsync($"/ai/agent/runs/{plan.RunId}/discard", null);
        var again = await client.PostAsync($"/ai/agent/runs/{plan.RunId}/discard", null);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(AiAgentRunStatus.Discarded, (await factory.GetRunAsync(plan.RunId)).Status);
    }

    [LocalDatabaseFact]
    public async Task Disabled_agent_is_forbidden_before_any_model_call()
    {
        var off = await factory.CreateAgentUserAsync(agentEnabled: false);
        var fresh = await factory.CreateUserAsync();
        var calls = factory.Engine.Calls;

        foreach (var userId in new[] { off.Id, fresh.Id })
        {
            using var client = factory.CreateUserClient(userId);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Plan, new AgentPlanRequest("zrób porządek", null), MindflowApiFactory.Json)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/ai/agent/runs/{Guid.NewGuid()}/discard", null)).StatusCode);
        }
        Assert.Equal(calls, factory.Engine.Calls);
    }

    [LocalDatabaseFact]
    public async Task Someone_elses_or_a_missing_run_is_not_found()
    {
        var owner = await factory.CreateAgentUserAsync();
        var stranger = await factory.CreateAgentUserAsync();
        using var ownerClient = factory.CreateUserClient(owner.Id);
        using var strangerClient = factory.CreateUserClient(stranger.Id);
        var plan = await PlanAsync(ownerClient, new AgentPlanRequest("zrób porządek", null));

        Assert.Equal(HttpStatusCode.NotFound, (await strangerClient.PostAsync($"/ai/agent/runs/{plan.RunId}/discard", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await strangerClient.PostAsJsonAsync(Plan, new AgentPlanRequest("popraw", plan.RunId), MindflowApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerClient.PostAsync($"/ai/agent/runs/{Guid.NewGuid()}/discard", null)).StatusCode);
        Assert.Equal(AiAgentRunStatus.Proposed, (await factory.GetRunAsync(plan.RunId)).Status);
    }

    [LocalDatabaseFact]
    public async Task Audio_command_is_transcribed_and_only_the_transcript_is_kept()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        factory.Engine.Transcript = "Dodaj zadanie kupić mleko.";
        factory.Engine.Respond("""{"transcript":"","summary":"Dodaję.","actions":[{"kind":"CreateTask","content":"Kupić mleko"}]}""");
        var audio = new ByteArrayContent([1, 2, 3, 4]);
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/webm");
        using var form = new MultipartFormDataContent { { audio, "audio", "agent.webm" } };

        var response = await client.PostAsync(Plan, form);
        var plan = await response.Content.ReadFromJsonAsync<AgentPlanResponse>(MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Dodaj zadanie kupić mleko.", plan!.Transcript);
        var run = await factory.GetRunAsync(plan.RunId);
        Assert.Equal((AiAgentInputKind.Audio, "Dodaj zadanie kupić mleko."), (run.InputKind, run.Command));
    }

    [LocalDatabaseFact]
    public async Task Too_long_command_is_rejected()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);

        var response = await client.PostAsJsonAsync(Plan, new AgentPlanRequest(new string('a', 5001), null), MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<AgentPlanResponse> PlanAsync(HttpClient client, AgentPlanRequest request)
    {
        var response = await client.PostAsJsonAsync(Plan, request, MindflowApiFactory.Json);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AgentPlanResponse>(MindflowApiFactory.Json))!;
    }

    private static async Task ApplyAsync(HttpClient client, Guid runId, params int[] actionIds)
    {
        var response = await client.PostAsJsonAsync($"/ai/agent/runs/{runId}/apply", new AgentApplyRequest(actionIds), MindflowApiFactory.Json);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<TaskDetailResponse> CreateTaskAsync(HttpClient client, CreateTaskRequest request)
    {
        var response = await client.PostAsJsonAsync("/tasks", request, MindflowApiFactory.Json);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json))!;
    }

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw")).DateTime);
}

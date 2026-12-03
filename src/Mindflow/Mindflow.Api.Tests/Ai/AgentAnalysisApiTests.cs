using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Ai.Agent;
using Mindflow.Api.Tests.Infrastructure;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Tests.Ai;

public class AgentAnalysisApiTests(AgentApiFactory factory) : IClassFixture<AgentApiFactory>
{
    private const string Plan = "/ai/agent/plan";
    private static readonly Regex Guids = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

    [LocalDatabaseFact]
    public async Task Analysis_returns_a_report_with_names_and_proposes_only_task_changes()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        var space = await factory.CreateSpaceAsync(user.Id);
        var project = await factory.CreateProjectAsync(user.Id, "Rendmark", space.Id);
        var today = Today();
        var report = await AddTaskAsync(user.Id, "Raport kwartalny", today.AddDays(-20), project.Id);
        await AddTaskAsync(user.Id, "Telefon do klienta", today, project.Id);
        factory.Engine.Respond("""
            {"transcript":"","summary":"Podniosę priorytet raportu.",
             "report":{"headline":"Najważniejszy jest T1 w Rendmark, priorytet P1.","items":[
               {"kind":"Focus","ref":"T1","note":"Przesuwany, 20 dni po terminie."},
               {"kind":"Stale","ref":"p1","note":"Bez wpisów od czasu T2."},
               {"kind":"AtRisk","ref":"T9","note":"Nie istnieje."},
               {"kind":"Unknown","ref":"T1","note":"Zły rodzaj."}]},
             "actions":[
               {"kind":"UpdateTask","taskRef":"T1","priority":"P1","projectRef":"P1"},
               {"kind":"AddProjectNote","projectRef":"P1","content":"Wpis."},
               {"kind":"SetProjectStatus","projectRef":"P1","status":null},
               {"kind":"CreateTask","content":"Nowe zadanie"}]}
            """);

        var response = await client.PostAsJsonAsync(Plan, new { text = "przeanalizuj moje zadania", mode = "Analysis" });
        var plan = await response.Content.ReadFromJsonAsync<AgentPlanResponse>(MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(plan!.Report);
        Assert.Equal("Najważniejszy jest „Raport kwartalny” w Rendmark, priorytet P1.", plan.Report!.Headline);
        Assert.Equal(2, plan.Report.Items.Count);
        var focus = plan.Report.Items[0];
        Assert.Equal((AgentReportKind.Focus, "Raport kwartalny", report.Id, project.Id, "Rendmark", "Przesuwany, 20 dni po terminie."),
            (focus.Kind, focus.Title, focus.TaskId, focus.ProjectId, focus.ProjectName, focus.Note));
        var stale = plan.Report.Items[1];
        Assert.Equal((AgentReportKind.Stale, "Rendmark", (Guid?)null, project.Id, "Bez wpisów od czasu „Telefon do klienta”."),
            (stale.Kind, stale.Title, stale.TaskId, stale.ProjectId, stale.Note));
        Assert.Equal([AgentActionKind.UpdateTask], plan.Actions.Select(a => a.Kind));
        Assert.Equal(["priority"], plan.Actions[0].Changes.Select(c => c.Field));
        Assert.Contains("Pominąłem pozycję analizy: nie znam T9.", plan.Warnings);
        Assert.Contains("Pominąłem pozycję analizy o nieznanym rodzaju.", plan.Warnings);
        Assert.Contains("W analizie nie proponuję wpisów w dzienniku, pominąłem jeden.", plan.Warnings);
        Assert.Contains("W analizie nie proponuję nowych zadań, pominąłem jedno.", plan.Warnings);
        Assert.Contains("W analizie nie zmieniam statusów projektów, pominąłem jeden.", plan.Warnings);
        Assert.Contains("W analizie nie przenoszę zadań między projektami, pominąłem przeniesienie „Raport kwartalny”.", plan.Warnings);

        var prompt = factory.Engine.LastPrompt;
        Assert.Contains("\"title\":\"Raport kwartalny\"", prompt);
        Assert.Contains("\"overdueDays\":20", prompt);
        Assert.Contains("Postponed", prompt);
        Assert.Contains("[\"UpdateTask\",\"ScheduleTask\"]", prompt);
        Assert.DoesNotContain("\"CreateTask\"", prompt);
        Assert.DoesNotMatch(Guids, prompt);

        var conversation = await client.GetFromJsonAsync<AgentConversationDetailResponse>($"/ai/agent/conversations/{plan.RunId}", MindflowApiFactory.Json);
        Assert.Equal(plan.Report.Headline, conversation!.Turns[0].Report?.Headline);
        Assert.Equal(2, conversation.Turns[0].Report?.Items.Count);
    }

    [LocalDatabaseFact]
    public async Task Plain_command_has_no_report_and_keeps_the_usual_window()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        await AddTaskAsync(user.Id, "Dawno zaległe", Today().AddDays(-40));
        factory.Engine.Respond("""{"transcript":"","summary":"Nic.","report":{"headline":"Ignoruj.","items":[]},"actions":[]}""");

        var response = await client.PostAsJsonAsync(Plan, new { text = "co mam dziś" });
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(json.RootElement.TryGetProperty("report", out _));
        Assert.DoesNotContain("Dawno zaległe", factory.Engine.LastPrompt);
        Assert.DoesNotContain("Postponed", factory.Engine.LastPrompt);
    }

    [LocalDatabaseFact]
    public async Task Analysis_without_a_report_from_the_model_still_answers()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        factory.Engine.Respond("""{"transcript":"","summary":"Nie ma czego analizować.","actions":[]}""");

        var response = await client.PostAsJsonAsync(Plan, new { text = "przeanalizuj", mode = "Analysis" });
        var plan = await response.Content.ReadFromJsonAsync<AgentPlanResponse>(MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Nie ma czego analizować.", plan!.Summary);
        Assert.Null(plan.Report);
    }

    [LocalDatabaseFact]
    public async Task Recorded_analysis_takes_the_mode_from_the_form()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        factory.Engine.Transcript = "Co jest najważniejsze?";
        factory.Engine.Respond("""{"transcript":"","summary":"Nic.","report":{"headline":"Wszystko w porządku.","items":[]},"actions":[]}""");
        var audio = new ByteArrayContent([1, 2, 3, 4]);
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/webm");
        using var form = new MultipartFormDataContent { { audio, "audio", "agent.webm" }, { new StringContent("Analysis"), "mode" } };

        var response = await client.PostAsync(Plan, form);
        var plan = await response.Content.ReadFromJsonAsync<AgentPlanResponse>(MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Wszystko w porządku.", plan!.Report?.Headline);
    }

    [LocalDatabaseFact]
    public async Task Old_overdue_tasks_do_not_push_out_current_ones()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        var today = Today();
        await factory.WithDbAsync(async db =>
        {
            for (var i = 0; i < AgentContextBuilder.MaxOldOverdue + 5; i++)
            {
                db.Tasks.Add(new TaskItem
                {
                    Id = Guid.NewGuid(), UserId = user.Id, Content = $"Stare {i}", Priority = TaskPriority.P3,
                    Status = TaskStatus.NotStarted, DueDate = today.AddDays(-30 - i), CreatedAt = DateTimeOffset.UtcNow
                });
            }
            await db.SaveChangesAsync();
        });
        await AddTaskAsync(user.Id, "Dzisiejsze", today);
        await AddTaskAsync(user.Id, "Bez terminu", null);
        factory.Engine.Respond("""{"transcript":"","summary":"Nic.","report":{"headline":"Dużo zaległych.","items":[]},"actions":[]}""");

        var response = await client.PostAsJsonAsync(Plan, new { text = "przeanalizuj", mode = "Analysis" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var prompt = factory.Engine.LastPrompt;
        Assert.Contains("Dzisiejsze", prompt);
        Assert.Contains("Bez terminu", prompt);
        Assert.Equal(AgentContextBuilder.MaxOldOverdue, Regex.Matches(prompt, "\"Stare \\d+\"").Count);
    }

    [LocalDatabaseFact]
    public async Task Report_texts_are_clipped_and_items_capped()
    {
        var user = await factory.CreateAgentUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        await AddTaskAsync(user.Id, "Raport kwartalny", Today());
        var items = string.Join(",", Enumerable.Range(0, 25).Select(_ => $$"""{"kind":"Focus","ref":"T1","note":"{{new string('a', 400)}}"}"""));
        factory.Engine.Respond($$"""{"transcript":"","summary":"Nic.","report":{"headline":"{{new string('b', 900)}}","items":[{{items}}]},"actions":[]}""");

        var response = await client.PostAsJsonAsync(Plan, new { text = "przeanalizuj", mode = "Analysis" });
        var plan = await response.Content.ReadFromJsonAsync<AgentPlanResponse>(MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(600, plan!.Report!.Headline.Length);
        Assert.Equal(20, plan.Report.Items.Count);
        Assert.All(plan.Report.Items, item => Assert.Equal(300, item.Note.Length));
        Assert.Contains("Pokazuję tylko pierwsze 20 pozycji analizy.", plan.Warnings);
    }

    private async Task<TaskItem> AddTaskAsync(Guid userId, string content, DateOnly? dueDate, Guid? projectId = null)
    {
        var task = new TaskItem
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ProjectId = projectId,
            Content = content,
            Priority = TaskPriority.P3,
            Status = TaskStatus.NotStarted,
            DueDate = dueDate,
            CreatedAt = DateTimeOffset.UtcNow
        };
        await factory.WithDbAsync(async db =>
        {
            db.Tasks.Add(task);
            await db.SaveChangesAsync();
        });
        return task;
    }

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw")).DateTime);
}

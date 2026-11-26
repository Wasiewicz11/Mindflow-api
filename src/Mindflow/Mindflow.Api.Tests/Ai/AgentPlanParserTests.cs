using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Ai.Agent;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Tests.Ai;

public class AgentPlanParserTests
{
    private static readonly DateOnly Today = new(2026, 11, 26);
    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");
    private static readonly AgentStatusOption Active = new(Guid.NewGuid(), "W toku");
    private static readonly AgentStatusOption Paused = new(Guid.NewGuid(), "Wstrzymany");
    private static readonly AgentProject Rendmark = new("P1", Guid.NewGuid(), Guid.NewGuid(), "Rendmark", Guid.NewGuid(), Active.Id, [Active, Paused]);
    private static readonly AgentProject Home = new("P2", Guid.NewGuid(), null, "Dom", Guid.NewGuid(), null, [Active]);
    private static readonly AgentTask Call = new("T1", Guid.NewGuid(), "Telefon do klienta", Rendmark.Id, TaskStatus.NotStarted, TaskPriority.P3, Today, new TimeOnly(9, 0), null);
    private static readonly AgentTask Invoice = new("T2", Guid.NewGuid(), "Faktura", null, TaskStatus.InProgress, TaskPriority.P2, Today, null, 2m);

    private static readonly AgentContext Context = new(
        Today,
        new TimeOnly(8, 0),
        Warsaw,
        [Rendmark, Home],
        [Call, Invoice],
        [new AgentBusySlot(Today.AddDays(1), new TimeOnly(10, 0), new TimeOnly(11, 0), null)]);

    [Fact]
    public void Update_maps_the_ref_to_the_task_and_describes_the_change()
    {
        var draft = Parse("""{"summary":"Przesuwam telefon.","actions":[{"kind":"UpdateTask","taskRef":"T1","dueDate":"2026-11-27"}]}""");

        var action = Assert.Single(draft.Actions);
        Assert.Equal("Przesuwam telefon.", draft.Summary);
        Assert.Equal((0, AgentActionKind.UpdateTask, Call.Id, Rendmark.Id), (action.Id, action.Kind, action.TaskId, action.ProjectId));
        Assert.Equal(["dueDate"], action.Fields);
        Assert.Equal(new AgentChange("dueDate", "Termin", "dziś", "jutro (pt 27.11)"), Assert.Single(action.Changes));
        Assert.Empty(draft.Warnings);
    }

    [Fact]
    public void Clearing_the_due_date_also_clears_the_time_and_two_updates_of_one_task_merge()
    {
        var draft = Parse("""
            {"summary":"","actions":[
              {"kind":"UpdateTask","taskRef":"T1","clearDueDate":true},
              {"kind":"UpdateTask","taskRef":"t1","priority":"P1","projectRef":"P2","status":"Completed"}]}
            """);

        var action = Assert.Single(draft.Actions);
        Assert.Equal(["dueDate", "dueTime", "priority", "projectId", "status"], action.Fields);
        Assert.Equal(
            [
                new AgentChange("dueDate", "Termin", "dziś", "brak"),
                new AgentChange("dueTime", "Godzina", "9:00", "brak"),
                new AgentChange("priority", "Priorytet", "P3", "P1"),
                new AgentChange("project", "Projekt", "Rendmark", "Dom"),
                new AgentChange("status", "Status", "Do zrobienia", "Zrobione")
            ],
            action.Changes);
        Assert.Equal(new AgentTaskState(null, null, TaskPriority.P1, Home.Id, TaskStatus.Completed), action.After);
        Assert.Equal("Proponuję 1 zmianę.", draft.Summary);
    }

    [Fact]
    public void New_task_can_be_scheduled_in_the_same_plan()
    {
        var draft = Parse("""
            {"summary":"Dodaję i planuję.","actions":[
              {"kind":"CreateTask","ref":"N1","content":"  przygotować   makietę ","projectRef":"P1","dueDate":"2026-11-27","priority":"P2","estimatedHours":1.5,"subtasks":["szkic","szkic","kolory"]},
              {"kind":"ScheduleTask","taskRef":"N1","date":"2026-11-27","start":"10:30","end":"12:00"}]}
            """);

        Assert.Equal(2, draft.Actions.Count);
        var create = draft.Actions[0];
        var schedule = draft.Actions[1];
        Assert.Equal(("Przygotować makietę", Rendmark.Id, TaskPriority.P2, 1.5m), (create.Title, create.ProjectId, create.Priority, create.EstimatedHours));
        Assert.Equal(["Szkic", "Kolory"], create.Subtasks);
        Assert.All(create.Changes, change => Assert.Null(change.Before));
        Assert.Contains(new AgentChange("estimatedHours", "Estymata", null, "1,5 h"), create.Changes);
        Assert.Equal((0, (Guid?)null, "Przygotować makietę"), (schedule.DependsOn, schedule.TaskId, schedule.Title));
        Assert.Equal(new DateTimeOffset(2026, 11, 27, 9, 30, 0, TimeSpan.Zero), schedule.StartAt);
        Assert.Equal(90, schedule.DurationMinutes);
        Assert.Equal(new AgentChange("block", "Kalendarz", null, "jutro (pt 27.11), 10:30–12:00"), Assert.Single(schedule.Changes));
        Assert.Equal(["Blok „Przygotować makietę” nakłada się na zajęty termin."], draft.Warnings);
    }

    [Fact]
    public void Notes_and_project_status_use_names_from_the_context()
    {
        var draft = Parse("""
            {"summary":"ok","actions":[
              {"kind":"AddProjectNote","projectRef":"P1","content":" Czekamy na klienta. "},
              {"kind":"SetProjectStatus","projectRef":"P1","status":"wstrzymany"}]}
            """);

        Assert.Equal(new AgentChange("note", "Wpis w dzienniku", null, "Czekamy na klienta."), Assert.Single(draft.Actions[0].Changes));
        var status = draft.Actions[1];
        Assert.Equal((Active.Id, Paused.Id, Rendmark.StatusTemplateId), (status.StatusBefore, status.StatusAfter, status.StatusTemplateId));
        Assert.Equal(new AgentChange("status", "Status", "W toku", "Wstrzymany"), Assert.Single(status.Changes));
    }

    [Fact]
    public void Unknown_references_kinds_and_no_op_changes_end_up_in_warnings()
    {
        var draft = Parse("""
            {"summary":"x","actions":[
              {"kind":"DeleteTask","taskRef":"T1"},
              {"kind":"Rename","taskRef":"T1"},
              {"kind":"1","taskRef":"T1"},
              {"kind":"UpdateTask","taskRef":"T99","priority":"P1"},
              {"kind":"UpdateTask","taskRef":"T2","priority":"P2"},
              {"kind":"UpdateTask","taskRef":"T2","dueDate":"jutro"},
              {"kind":"UpdateTask","taskRef":"T2","dueTime":"10:00","clearDueDate":true},
              {"kind":"CreateTask","content":"Nowe","projectRef":"P9"},
              {"kind":"CreateTask","content":"  "},
              {"kind":"ScheduleTask","taskRef":"N1","date":"2026-11-27","start":"10:00","end":"11:00"},
              {"kind":"ScheduleTask","taskRef":"T2","date":"2026-11-27","start":"12:00","end":"11:00"},
              {"kind":"AddProjectNote","projectRef":"P1","content":""},
              {"kind":"SetProjectStatus","projectRef":"P1","status":"Archiwum"},
              {"kind":"SetProjectStatus","projectRef":"P1","status":"W toku"},
              {"kind":"SetProjectStatus","projectRef":"P2","status":"W toku"},
              {"kind":"UpdateTask","taskRef":"T2","priority":"P4"}]}
            """);

        var action = Assert.Single(draft.Actions);
        Assert.Equal((Invoice.Id, TaskPriority.P4), (action.TaskId, action.After!.Priority));
        Assert.Equal(
            [
                "Agent niczego nie usuwa, pominąłem usuwanie.",
                "Pominąłem nieznany rodzaj zmiany „Rename”.",
                "Pominąłem nieznany rodzaj zmiany „1”.",
                "Pominąłem zmianę: nie znam zadania T99.",
                "„Faktura” już ma te ustawienia, pominąłem.",
                "Pominąłem zmianę „Faktura”: nieprawidłowy termin.",
                "Pominąłem zmianę „Faktura”: godzina wymaga terminu.",
                "Pominąłem nowe zadanie „Nowe”: nie znam projektu P9.",
                "Pominąłem nowe zadanie bez tytułu.",
                "Pominąłem blok w kalendarzu: nie znam zadania N1.",
                "Pominąłem blok „Faktura”: koniec musi być po początku.",
                "Pominąłem pusty wpis w dzienniku „Rendmark”.",
                "Pominąłem status projektu „Rendmark”: nie ma statusu „Archiwum”.",
                "Projekt „Rendmark” już ma ten status, pominąłem.",
                "Pominąłem status projektu „Dom”: projekt nie należy do przestrzeni."
            ],
            draft.Warnings);
    }

    [Fact]
    public void Plan_is_capped_and_an_empty_plan_explains_itself()
    {
        var notes = string.Join(',', Enumerable.Range(1, 5).Select(i => $$"""{"kind":"AddProjectNote","projectRef":"P1","content":"Wpis {{i}}"}"""));

        var capped = AgentPlanParser.Parse($$"""{"summary":"","actions":[{{notes}}]}""", Context, 3);
        var broken = Parse("nie json");
        var empty = Parse("""{"transcript":"","summary":"","actions":[]}""");

        Assert.Equal(3, capped.Actions.Count);
        Assert.Equal("Proponuję 3 zmiany.", capped.Summary);
        Assert.Equal(["Pokazuję tylko pierwsze 3 zmian."], capped.Warnings);
        Assert.Empty(broken.Actions);
        Assert.StartsWith("Nie udało się odczytać", broken.Summary);
        Assert.Equal("Nie mam zmian do zaproponowania.", empty.Summary);
    }

    private static AgentDraft Parse(string json) => AgentPlanParser.Parse(json, Context, 30);
}

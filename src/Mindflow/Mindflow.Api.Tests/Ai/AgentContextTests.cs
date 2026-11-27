using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Ai.Agent;
using Mindflow.Api.Services.Ai.Dictation;
using Mindflow.Api.Tests.Infrastructure;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Tests.Ai;

public class AgentContextTests(AiApiFactory factory) : IClassFixture<AiApiFactory>
{
    private static readonly Regex Guids = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

    [LocalDatabaseFact]
    public async Task Prompt_carries_only_open_task_titles_project_names_and_busy_slots()
    {
        var user = await factory.CreateUserAsync();
        var other = await factory.CreateUserAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        var project = await factory.CreateProjectAsync(user.Id, "Rendmark", space.Id);
        var today = Today();
        var call = await AddTaskAsync(user.Id, "Telefon do klienta", today, project.Id, task =>
        {
            task.Description = "SEKRETNY OPIS";
            task.Subtasks.Add(new TaskSubtask { Id = Guid.NewGuid(), Content = "Tajne podzadanie", CreatedAt = DateTimeOffset.UtcNow });
        });
        await AddTaskAsync(user.Id, "Bez terminu", null);
        await AddTaskAsync(user.Id, "Stare zadanie", today.AddDays(-20));
        await AddTaskAsync(user.Id, "Odległe zadanie", today.AddDays(40));
        await AddTaskAsync(user.Id, "Zrobione zadanie", today, configure: task => { task.Status = TaskStatus.Completed; task.IsCompleted = true; });
        await AddTaskAsync(user.Id, "Zadanie w koszu", today, configure: task => task.DeletedAt = DateTimeOffset.UtcNow);
        await AddTaskAsync(other.Id, "Cudze zadanie", today);
        await factory.WithDbAsync(async db =>
        {
            var start = new DateTimeOffset(today.ToDateTime(new TimeOnly(10, 0)), TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw").GetUtcOffset(today.ToDateTime(new TimeOnly(10, 0))));
            db.CalendarBlocks.Add(Block(user.Id, call.Id, "Prywatne spotkanie z Anną", start, 60));
            db.CalendarBlocks.Add(Block(user.Id, null, "Wizyta u lekarza", start.AddHours(3), 30));
            db.ProgressEntries.Add(new ProgressEntry { Id = Guid.NewGuid(), ProjectId = project.Id, Content = "Wpis z dziennika", UserId = user.Id, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });

        var context = await BuildAsync(user.Id);
        var prompt = Prompt(context);

        Assert.Equal(["Telefon do klienta", "Bez terminu"], context.Tasks.Select(t => t.Title));
        Assert.Contains("{\"ref\":\"T1\",\"title\":\"Telefon do klienta\",\"project\":\"P1\",\"status\":\"NotStarted\",\"priority\":\"P3\"", prompt);
        Assert.Contains($"{{\"ref\":\"P1\",\"name\":\"Rendmark\",\"space\":\"{space.Name}\",\"statuses\":[\"W toku\",\"Wstrzymany\",\"Zakończony\"]}}", prompt);
        Assert.Contains($"{{\"date\":\"{today:yyyy-MM-dd}\",\"start\":\"10:00\",\"end\":\"11:00\",\"task\":\"T1\"}}", prompt);
        Assert.Contains($"{{\"date\":\"{today:yyyy-MM-dd}\",\"start\":\"13:00\",\"end\":\"13:30\"}}", prompt);
        foreach (var hidden in new[] { "SEKRETNY OPIS", "Tajne podzadanie", "Prywatne spotkanie", "Wizyta u lekarza", "Wpis z dziennika", "Stare zadanie", "Odległe zadanie", "Zrobione zadanie", "Zadanie w koszu", "Cudze zadanie", user.Email, "Test User" })
            Assert.DoesNotContain(hidden, prompt);
        Assert.DoesNotMatch(Guids, prompt);
    }

    [LocalDatabaseFact]
    public async Task Task_titles_are_clipped_and_the_list_is_capped()
    {
        var user = await factory.CreateUserAsync();
        var today = Today();
        await factory.WithDbAsync(async db =>
        {
            db.Tasks.Add(NewTask(user.Id, new string('x', 300), today));
            db.Tasks.Add(NewTask(user.Id, "Bez terminu", null));
            for (var i = 0; i < AgentContextBuilder.MaxTasks + 5; i++)
                db.Tasks.Add(NewTask(user.Id, $"Zadanie {i}", today.AddDays(i % 20)));
            await db.SaveChangesAsync();
        });

        var context = await BuildAsync(user.Id);

        Assert.Equal(AgentContextBuilder.MaxTasks, context.Tasks.Count);
        Assert.All(context.Tasks, task => Assert.NotNull(task.DueDate));
        Assert.Equal(new string('x', AgentContextBuilder.MaxTitle), context.Tasks[0].Title);
        Assert.DoesNotContain(new string('x', AgentContextBuilder.MaxTitle + 1), Prompt(context));
    }

    [Fact]
    public void Correction_brings_the_previous_command_and_summary()
    {
        var context = new AgentContext(new DateOnly(2026, 11, 26), new TimeOnly(9, 0), TimeZoneInfo.Utc, [], [], []);
        var prompts = new AgentPrompts(context, new AgentHistory(
            [new AgentTurn("przesuń wszystko na jutro", "Przesuwam 3 zadania.", "czeka na zatwierdzenie")], Correction: true));

        var prompt = prompts.SystemInstruction(Dictation(context), audio: false);

        Assert.Contains("czwartek 2026-11-26 (dziś)", prompt);
        Assert.Contains("piątek 2026-11-27 (jutro)", prompt);
        Assert.Contains("<<<przesuń wszystko na jutro>>>", prompt);
        Assert.Contains("<<<Przesuwam 3 zadania.>>>", prompt);
        Assert.Contains("nowe polecenie ją poprawia", prompt);
    }

    [Fact]
    public void Continuation_lists_earlier_turns_with_their_outcome()
    {
        var context = new AgentContext(new DateOnly(2026, 11, 26), new TimeOnly(9, 0), TimeZoneInfo.Utc, [], [], []);
        var prompts = new AgentPrompts(context, new AgentHistory(
            [
                new AgentTurn("dodaj kupić mleko", "Dodam zadanie.", "zatwierdzono 1 z 1 zmiany"),
                new AgentTurn("przesuń je na jutro", "Przesunę mleko na jutro.", "cofnięto")
            ],
            Correction: false));

        var prompt = prompts.SystemInstruction(Dictation(context), audio: false);

        Assert.Contains("1. Polecenie: <<<dodaj kupić mleko>>>", prompt);
        Assert.Contains("Wynik: zatwierdzono 1 z 1 zmiany.", prompt);
        Assert.Contains("2. Polecenie: <<<przesuń je na jutro>>>", prompt);
        Assert.Contains("Twoje podsumowanie: <<<Przesunę mleko na jutro.>>>", prompt);
        Assert.Contains("Wynik: cofnięto.", prompt);
        Assert.Contains("To kolejne polecenie w tej rozmowie.", prompt);
        Assert.DoesNotContain("nowe polecenie ją poprawia", prompt);
    }

    private async Task<AgentContext> BuildAsync(Guid userId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AgentContextBuilder>().BuildAsync(userId, CancellationToken.None);
    }

    private static string Prompt(AgentContext context)
    {
        var prompts = new AgentPrompts(context, null);
        var dictation = Dictation(context);
        return string.Join('\n',
            prompts.SystemInstruction(dictation, audio: false),
            prompts.UserText("przesuń wszystko na jutro"),
            JsonSerializer.Serialize(prompts.GeminiSchema(dictation)),
            JsonSerializer.Serialize(prompts.OpenAiSchema(dictation)));
    }

    private static DictationContext Dictation(AgentContext context) => new(context.Today, context.Now, context.Zone.Id, []);

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw")).DateTime);

    private async Task<TaskItem> AddTaskAsync(Guid userId, string content, DateOnly? dueDate, Guid? projectId = null, Action<TaskItem>? configure = null)
    {
        var task = NewTask(userId, content, dueDate, projectId);
        configure?.Invoke(task);
        await factory.WithDbAsync(async db =>
        {
            db.Tasks.Add(task);
            await db.SaveChangesAsync();
        });
        return task;
    }

    private static TaskItem NewTask(Guid userId, string content, DateOnly? dueDate, Guid? projectId = null) => new()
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

    private static CalendarBlock Block(Guid userId, Guid? taskId, string title, DateTimeOffset start, int minutes) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        TaskId = taskId,
        Title = title,
        StartAt = start.ToUniversalTime(),
        DurationMinutes = minutes,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
        Provider = CalendarBlockProvider.Local,
        SyncStatus = CalendarBlockSyncStatus.Local
    };
}

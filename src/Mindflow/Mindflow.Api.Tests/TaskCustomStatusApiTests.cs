using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Tests;

public class TaskCustomStatusApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    private const string BothStatusFields = "Podaj statusOptionId albo statusName, nie oba.";
    private const string UnknownStatus = "Projekt nie ma takiego statusu zadania.";
    private const string ContradictingStatus = "Pola status i isCompleted są sprzeczne z wybranym statusem zadania.";

    private static readonly (string Name, string Color, string Category)[] Posts =
    [
        ("Szkic", "#64748b", "NotStarted"),
        ("Pomysł", "#a855f7", "NotStarted"),
        ("Review", "#f59e0b", "InProgress"),
        ("Poprawki", "#ef4444", "InProgress"),
        ("Gotowy", "#22c55e", "Completed"),
        ("Opublikowany", "#0ea5e9", "Completed")
    ];

    private static readonly (string Name, string Color, string Category)[] Other =
    [
        ("Backlog", "#64748b", "NotStarted"),
        ("Szkic", "#a855f7", "InProgress"),
        ("Review", "#f59e0b", "InProgress"),
        ("Poprawki", "#ef4444", "InProgress"),
        ("Done", "#22c55e", "Completed")
    ];

    [LocalDatabaseFact]
    public async Task Create_InTemplatedProject_GetsFirstNotStartedOption()
    {
        var (client, _, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);

        var created = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id });
        var inProgress = await CreateTaskAsync(client, new { content = "Post w trakcie", projectId = project.Id, status = "InProgress" });

        AssertOption(Option(template, "Szkic"), created);
        Assert.Equal((TaskStatus.NotStarted, false), (created.Status, created.IsCompleted));
        AssertOption(Option(template, "Review"), inProgress);
        Assert.Equal(TaskStatus.InProgress, inProgress.Status);
        Assert.Equal(Option(template, "Szkic").Id, (await LoadTaskAsync(created.Id)).StatusOptionId);
    }

    [LocalDatabaseFact]
    public async Task Create_WithStatusOptionId_SetsOptionAndCategory()
    {
        var (client, _, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);

        var published = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id, statusOptionId = Option(template, "Opublikowany").Id });
        var byName = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id, statusName = "  poprawki " });

        AssertOption(Option(template, "Opublikowany"), published);
        Assert.Equal((TaskStatus.Completed, true), (published.Status, published.IsCompleted));
        AssertOption(Option(template, "Poprawki"), byName);
        Assert.Equal((TaskStatus.InProgress, false), (byName.Status, byName.IsCompleted));
    }

    [LocalDatabaseFact]
    public async Task Update_WithStatusOptionId_CompletedCategory_CompletesTaskAndLogsActivity()
    {
        var (client, _, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);
        var task = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id });

        var updated = await UpdateTaskAsync(client, task.Id, new { statusOptionId = Option(template, "Opublikowany").Id });

        AssertOption(Option(template, "Opublikowany"), updated);
        Assert.Equal((TaskStatus.Completed, true), (updated.Status, updated.IsCompleted));
        var row = await LoadTaskAsync(task.Id);
        Assert.Equal((Option(template, "Opublikowany").Id, TaskStatus.Completed, true), (row.StatusOptionId, row.Status, row.IsCompleted));
        Assert.True(await factory.WithDbAsync(db => db.TaskActivityEvents.AnyAsync(e =>
            e.TaskId == task.Id && e.EventType == TaskActivityEventType.TaskCompleted)));
    }

    [LocalDatabaseFact]
    public async Task SettingCategoryOnly_PicksFirstOptionOfThatCategory()
    {
        var (client, _, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);
        var task = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id, statusName = "Pomysł" });

        var inProgress = await UpdateTaskAsync(client, task.Id, new { status = "InProgress" });
        var completed = await UpdateTaskAsync(client, task.Id, new { isCompleted = true });
        var reopened = await UpdateTaskAsync(client, task.Id, new { isCompleted = false });
        var completedAgain = await UpdateTaskAsync(client, task.Id, new { status = "Completed" });
        var notStarted = await UpdateTaskAsync(client, task.Id, new { status = "NotStarted" });

        AssertOption(Option(template, "Review"), inProgress);
        AssertOption(Option(template, "Gotowy"), completed);
        Assert.Equal((TaskStatus.Completed, true), (completed.Status, completed.IsCompleted));
        AssertOption(Option(template, "Szkic"), reopened);
        Assert.Equal((TaskStatus.NotStarted, false), (reopened.Status, reopened.IsCompleted));
        AssertOption(Option(template, "Gotowy"), completedAgain);
        AssertOption(Option(template, "Szkic"), notStarted);
    }

    [LocalDatabaseFact]
    public async Task SettingSameCategory_KeepsCurrentOption()
    {
        var (client, _, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);
        var fixes = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id, statusName = "Poprawki" });
        var published = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id, statusName = "Opublikowany" });

        var stillFixes = await UpdateTaskAsync(client, fixes.Id, new { status = "InProgress" });
        var notReopened = await UpdateTaskAsync(client, fixes.Id, new { isCompleted = false });
        var renamed = await UpdateTaskAsync(client, fixes.Id, new { content = "Nowy tytuł" });
        var stillPublished = await UpdateTaskAsync(client, published.Id, new { isCompleted = true });
        var completedAgain = await CompleteAsync(client, published.Id);

        AssertOption(Option(template, "Poprawki"), stillFixes);
        AssertOption(Option(template, "Poprawki"), notReopened);
        AssertOption(Option(template, "Poprawki"), renamed);
        Assert.Equal(TaskStatus.InProgress, renamed.Status);
        AssertOption(Option(template, "Opublikowany"), stillPublished);
        AssertOption(Option(template, "Opublikowany"), completedAgain);
    }

    [LocalDatabaseFact]
    public async Task Complete_Endpoint_PicksFirstCompletedOption()
    {
        var (client, _, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);
        var task = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id, statusName = "Review" });

        var completed = await CompleteAsync(client, task.Id);

        AssertOption(Option(template, "Gotowy"), completed);
        Assert.Equal((TaskStatus.Completed, true), (completed.Status, completed.IsCompleted));
        Assert.Equal(Option(template, "Gotowy").Id, (await LoadTaskAsync(task.Id)).StatusOptionId);
    }

    [LocalDatabaseFact]
    public async Task CompletingRecurringTask_NextOccurrenceGetsFirstNotStartedOption()
    {
        var (client, _, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);
        var source = await CreateTaskAsync(client, new { content = "Post codzienny", projectId = project.Id, statusName = "Review" });
        var today = WarsawToday();

        await SetDailyRecurrenceAsync(client, source.Id, today.AddDays(-1), today.AddDays(-1));
        var first = Assert.Single(await LoadOccurrencesAsync(source.Id));
        await CompleteAsync(client, first.Id);
        await SetDailyRecurrenceAsync(client, source.Id, today.AddDays(-1), null);

        var occurrences = await LoadOccurrencesAsync(source.Id);
        Assert.Equal(Option(template, "Szkic").Id, first.StatusOptionId);
        Assert.Equal(2, occurrences.Count);
        Assert.Equal((Option(template, "Gotowy").Id, TaskStatus.Completed), (occurrences[0].StatusOptionId, occurrences[0].Status));
        Assert.Equal((Option(template, "Szkic").Id, TaskStatus.NotStarted), (occurrences[1].StatusOptionId, occurrences[1].Status));
    }

    [LocalDatabaseFact]
    public async Task MoveToOtherProject_RemapsByNameAndCategory()
    {
        var (client, _, space) = await CreateUserAsync();
        var posts = await CreateTemplateAsync(client, "Posty", Posts);
        var other = await CreateTemplateAsync(client, "Inne", Other);
        var source = await CreateProjectAsync(client, space.Id, posts.Id);
        var target = await CreateProjectAsync(client, space.Id, other.Id);
        var fixes = await CreateTaskAsync(client, new { content = "Poprawki", projectId = source.Id, statusName = "Poprawki" });
        var done = await CreateTaskAsync(client, new { content = "Gotowy", projectId = source.Id, statusName = "Gotowy" });
        var draft = await CreateTaskAsync(client, new { content = "Szkic", projectId = source.Id });
        var idea = await CreateTaskAsync(client, new { content = "Pomysł", projectId = source.Id, statusName = "Pomysł" });

        var movedFixes = await UpdateTaskAsync(client, fixes.Id, new { projectId = target.Id });
        var movedDone = await UpdateTaskAsync(client, done.Id, new { projectId = target.Id });
        var movedDraft = await UpdateTaskAsync(client, draft.Id, new { projectId = target.Id });
        var movedIdea = await UpdateTaskAsync(client, idea.Id, new { projectId = target.Id, statusName = "review" });

        AssertOption(Option(other, "Poprawki"), movedFixes);
        Assert.Equal(TaskStatus.InProgress, movedFixes.Status);
        AssertOption(Option(other, "Done"), movedDone);
        Assert.Equal((TaskStatus.Completed, true), (movedDone.Status, movedDone.IsCompleted));
        AssertOption(Option(other, "Backlog"), movedDraft);
        Assert.Equal(TaskStatus.NotStarted, movedDraft.Status);
        AssertOption(Option(other, "Review"), movedIdea);
        Assert.Equal((TaskStatus.InProgress, target.Id), (movedIdea.Status, movedIdea.ProjectId));
    }

    [LocalDatabaseFact]
    public async Task MoveToProjectWithoutTemplate_ClearsOption()
    {
        var (client, user, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);
        var plain = await factory.CreateProjectAsync(user.Id, "Zwykły", space.Id);
        var review = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id, statusName = "Review" });
        var done = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id, statusName = "Gotowy" });

        var moved = await UpdateTaskAsync(client, review.Id, new { projectId = plain.Id });
        var toInbox = await UpdateTaskAsync(client, done.Id, new { clearProject = true });

        AssertNoOption(moved);
        Assert.Equal(TaskStatus.InProgress, moved.Status);
        Assert.Null((await LoadTaskAsync(review.Id)).StatusOptionId);
        AssertNoOption(toInbox);
        Assert.Equal((TaskStatus.Completed, true), (toInbox.Status, toInbox.IsCompleted));
        Assert.Null((await LoadTaskAsync(done.Id)).StatusOptionId);
    }

    [LocalDatabaseFact]
    public async Task RestoreToInbox_ClearsStatusOption()
    {
        var (client, _, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);
        var task = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id, statusName = "Review" });
        var series = await CreateTaskAsync(client, new { content = "Post codzienny", projectId = project.Id });
        await SetDailyRecurrenceAsync(client, series.Id, WarsawToday().AddDays(-1), null);
        Assert.All(await LoadOccurrencesAsync(series.Id), occurrence => Assert.Equal(Option(template, "Szkic").Id, occurrence.StatusOptionId));
        (await client.DeleteAsync($"/tasks/{task.Id}")).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/tasks/{series.Id}")).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/spaces/{space.Id}/projects/{project.Id}")).EnsureSuccessStatusCode();

        var restored = await ReadAsync<TaskDetailResponse>(await client.PostAsync($"/tasks/{task.Id}/restore", null));
        (await client.PostAsync($"/tasks/{series.Id}/restore", null)).EnsureSuccessStatusCode();

        Assert.Null(restored.ProjectId);
        AssertNoOption(restored);
        Assert.Equal(TaskStatus.InProgress, restored.Status);
        Assert.Null((await LoadTaskAsync(task.Id)).StatusOptionId);
        var occurrences = await LoadOccurrencesAsync(series.Id);
        Assert.Equal(2, occurrences.Count);
        Assert.All(occurrences, occurrence => Assert.Equal(((Guid?)null, (Guid?)null), (occurrence.ProjectId, occurrence.StatusOptionId)));
        var listed = (await client.GetFromJsonAsync<List<TaskListResponse>>("/tasks", MindflowApiFactory.Json))!
            .Where(item => item.Id == series.Id || item.RecurringTaskId == series.Id)
            .ToList();
        Assert.Equal(3, listed.Count);
        Assert.All(listed, item => Assert.Equal(((Guid?)null, (string?)null, (string?)null), (item.StatusOptionId, item.StatusName, item.StatusColor)));
    }

    [LocalDatabaseFact]
    public async Task OptionFromOtherTemplate_Returns400()
    {
        var (client, _, space) = await CreateUserAsync();
        var posts = await CreateTemplateAsync(client, "Posty", Posts);
        var other = await CreateTemplateAsync(client, "Inne", Other);
        var project = await CreateProjectAsync(client, space.Id, posts.Id);
        var target = await CreateProjectAsync(client, space.Id, other.Id);
        var task = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id });

        await AssertBadRequestAsync(UnknownStatus,
            await client.PutAsJsonAsync($"/tasks/{task.Id}", new { statusOptionId = Option(other, "Done").Id }));
        await AssertBadRequestAsync(UnknownStatus,
            await client.PostAsJsonAsync("/tasks", new { content = "Post", projectId = project.Id, statusOptionId = Option(other, "Done").Id }));
        await AssertBadRequestAsync(UnknownStatus,
            await client.PutAsJsonAsync($"/tasks/{task.Id}", new { projectId = target.Id, statusOptionId = Option(posts, "Gotowy").Id }));
        await AssertBadRequestAsync(UnknownStatus,
            await client.PutAsJsonAsync($"/tasks/{task.Id}", new { statusOptionId = Guid.NewGuid() }));

        var row = await LoadTaskAsync(task.Id);
        Assert.Equal((Option(posts, "Szkic").Id, TaskStatus.NotStarted, project.Id), (row.StatusOptionId, row.Status, row.ProjectId!.Value));
    }

    [LocalDatabaseFact]
    public async Task UnknownStatusName_Returns400()
    {
        var (client, _, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);
        var task = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id });

        await AssertBadRequestAsync(UnknownStatus,
            await client.PutAsJsonAsync($"/tasks/{task.Id}", new { statusName = "Archiwum" }));
        await AssertBadRequestAsync(UnknownStatus,
            await client.PutAsJsonAsync($"/tasks/{task.Id}", new { statusName = "  " }));
        await AssertBadRequestAsync(UnknownStatus,
            await client.PostAsJsonAsync("/tasks", new { content = "Post", projectId = project.Id, statusName = "Archiwum" }));
    }

    [LocalDatabaseFact]
    public async Task StatusOptionInProjectWithoutTemplate_Returns400()
    {
        var (client, user, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var plain = await factory.CreateProjectAsync(user.Id, "Zwykły", space.Id);
        var task = await CreateTaskAsync(client, new { content = "Zadanie", projectId = plain.Id });
        var inbox = await CreateTaskAsync(client, new { content = "Zadanie w skrzynce" });

        await AssertBadRequestAsync(UnknownStatus,
            await client.PutAsJsonAsync($"/tasks/{task.Id}", new { statusOptionId = Option(template, "Szkic").Id }));
        await AssertBadRequestAsync(UnknownStatus,
            await client.PutAsJsonAsync($"/tasks/{inbox.Id}", new { statusName = "Szkic" }));
        await AssertBadRequestAsync(UnknownStatus,
            await client.PostAsJsonAsync("/tasks", new { content = "Zadanie", projectId = plain.Id, statusName = "Szkic" }));
    }

    [LocalDatabaseFact]
    public async Task StatusOptionIdAndStatusName_Together_Returns400()
    {
        var (client, _, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);
        var task = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id });
        var gotowy = Option(template, "Gotowy");

        await AssertBadRequestAsync(BothStatusFields,
            await client.PutAsJsonAsync($"/tasks/{task.Id}", new { statusOptionId = gotowy.Id, statusName = "Gotowy" }));
        await AssertBadRequestAsync(BothStatusFields,
            await client.PostAsJsonAsync("/tasks", new { content = "Post", projectId = project.Id, statusOptionId = gotowy.Id, statusName = "Gotowy" }));

        Assert.Equal(Option(template, "Szkic").Id, (await LoadTaskAsync(task.Id)).StatusOptionId);
    }

    [LocalDatabaseFact]
    public async Task ContradictingStatus_Returns400()
    {
        var (client, _, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);
        var task = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id });

        await AssertBadRequestAsync(ContradictingStatus,
            await client.PutAsJsonAsync($"/tasks/{task.Id}", new { statusOptionId = Option(template, "Gotowy").Id, status = "NotStarted" }));
        await AssertBadRequestAsync(ContradictingStatus,
            await client.PutAsJsonAsync($"/tasks/{task.Id}", new { statusName = "Pomysł", isCompleted = true }));
        await AssertBadRequestAsync(ContradictingStatus,
            await client.PostAsJsonAsync("/tasks", new { content = "Post", projectId = project.Id, statusOptionId = Option(template, "Review").Id, status = "Completed" }));
        Assert.Equal(Option(template, "Szkic").Id, (await LoadTaskAsync(task.Id)).StatusOptionId);

        var consistent = await UpdateTaskAsync(client, task.Id, new { statusName = "Opublikowany", status = "Completed", isCompleted = true });
        var reopened = await UpdateTaskAsync(client, task.Id, new { statusName = "Review", isCompleted = false });

        AssertOption(Option(template, "Opublikowany"), consistent);
        AssertOption(Option(template, "Review"), reopened);
        Assert.Equal((TaskStatus.InProgress, false), (reopened.Status, reopened.IsCompleted));
    }

    [LocalDatabaseFact]
    public async Task MemberCanSetForeignTemplateOption()
    {
        var (owner, _, space) = await CreateUserAsync();
        var (member, memberUser, _) = await CreateUserAsync();
        await factory.WithDbAsync(async db =>
        {
            db.SpaceMembers.Add(new SpaceMember
            {
                Id = Guid.NewGuid(),
                SpaceId = space.Id,
                UserId = memberUser.Id,
                Role = SpaceRole.Member,
                JoinedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        });
        var template = await CreateTemplateAsync(owner, "Posty", Posts);
        var project = await CreateProjectAsync(owner, space.Id, template.Id);

        var created = await CreateTaskAsync(member, new { content = "Post", projectId = project.Id, statusOptionId = Option(template, "Review").Id });
        var updated = await UpdateTaskAsync(member, created.Id, new { statusName = "gotowy" });

        AssertOption(Option(template, "Review"), created);
        AssertOption(Option(template, "Gotowy"), updated);
        Assert.Equal((TaskStatus.Completed, true), (updated.Status, updated.IsCompleted));
    }

    [LocalDatabaseFact]
    public async Task ListAndDetail_ContainStatusNameAndColor()
    {
        var (client, user, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await CreateProjectAsync(client, space.Id, template.Id);
        var task = await CreateTaskAsync(client, new { content = "Post", projectId = project.Id, statusName = "Poprawki" });
        using var integration = factory.CreateIntegrationClient(
            await factory.CreateManualTokenAsync(user.Id, IntegrationTokenScope.TasksRead));

        var list = await client.GetFromJsonAsync<List<TaskListResponse>>("/tasks", MindflowApiFactory.Json);
        var detail = await client.GetFromJsonAsync<TaskDetailResponse>($"/tasks/{task.Id}", MindflowApiFactory.Json);
        var page = await integration.GetFromJsonAsync<IntegrationTaskPageResponse>("/api/integration/v1/tasks?limit=200", MindflowApiFactory.Json);

        var expected = (Option(template, "Poprawki").Id, "Poprawki", "#ef4444");
        var item = list!.Single(entry => entry.Id == task.Id);
        Assert.Equal(expected, (item.StatusOptionId!.Value, item.StatusName, item.StatusColor));
        Assert.Equal(expected, (detail!.StatusOptionId!.Value, detail.StatusName, detail.StatusColor));
        var integrationItem = page!.Items.Single(entry => entry.Id == task.Id);
        Assert.Equal(expected, (integrationItem.StatusOptionId!.Value, integrationItem.StatusName, integrationItem.StatusColor));
    }

    [LocalDatabaseFact]
    public async Task ProjectWithoutTemplate_ResponsesHaveNullStatusOption()
    {
        var (client, user, space) = await CreateUserAsync();
        var plain = await factory.CreateProjectAsync(user.Id, "Zwykły", space.Id);
        var task = await CreateTaskAsync(client, new { content = "Zadanie", projectId = plain.Id });

        var inProgress = await UpdateTaskAsync(client, task.Id, new { status = "InProgress" });
        var completed = await CompleteAsync(client, task.Id);
        var reopened = await UpdateTaskAsync(client, task.Id, new { isCompleted = false });

        AssertNoOption(task);
        Assert.Equal(TaskStatus.InProgress, inProgress.Status);
        AssertNoOption(inProgress);
        Assert.Equal((TaskStatus.Completed, true), (completed.Status, completed.IsCompleted));
        AssertNoOption(completed);
        Assert.Equal((TaskStatus.NotStarted, false), (reopened.Status, reopened.IsCompleted));
        Assert.Null((await LoadTaskAsync(task.Id)).StatusOptionId);

        using var detail = JsonDocument.Parse(await client.GetStringAsync($"/tasks/{task.Id}"));
        using var list = JsonDocument.Parse(await client.GetStringAsync("/tasks"));
        var item = list.RootElement.EnumerateArray().Single(element => element.GetProperty("id").GetGuid() == task.Id);
        foreach (var element in new[] { detail.RootElement, item })
        {
            Assert.Equal(JsonValueKind.Null, element.GetProperty("statusOptionId").ValueKind);
            Assert.Equal(JsonValueKind.Null, element.GetProperty("statusName").ValueKind);
            Assert.Equal(JsonValueKind.Null, element.GetProperty("statusColor").ValueKind);
        }
    }

    private async Task<(HttpClient Client, User User, Space Space)> CreateUserAsync()
    {
        var user = await factory.CreateUserAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        return (factory.CreateUserClient(user.Id), user, space);
    }

    private static async Task<TaskStatusTemplateResponse> CreateTemplateAsync(
        HttpClient client,
        string name,
        (string Name, string Color, string Category)[] statuses)
    {
        var response = await client.PostAsJsonAsync("/task-status-templates", new
        {
            name,
            statuses = statuses.Select(status => new { name = status.Name, color = status.Color, category = status.Category })
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TaskStatusTemplateResponse>(MindflowApiFactory.Json))!;
    }

    private static async Task<Project> CreateProjectAsync(HttpClient client, Guid spaceId, Guid templateId)
    {
        var response = await client.PostAsJsonAsync($"/spaces/{spaceId}/projects",
            new { name = "Posty", color = "#3b82f6", taskStatusTemplateId = templateId });
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<Project>(MindflowApiFactory.Json))!;
    }

    private static async Task<TaskDetailResponse> CreateTaskAsync(HttpClient client, object body) =>
        await ReadAsync<TaskDetailResponse>(await client.PostAsJsonAsync("/tasks", body));

    private static async Task<TaskDetailResponse> UpdateTaskAsync(HttpClient client, Guid id, object body) =>
        await ReadAsync<TaskDetailResponse>(await client.PutAsJsonAsync($"/tasks/{id}", body));

    private static async Task<TaskDetailResponse> CompleteAsync(HttpClient client, Guid id) =>
        (await ReadAsync<CompleteTaskResponse>(await client.PostAsJsonAsync($"/tasks/{id}/complete", new { }))).Task;

    private static async Task SetDailyRecurrenceAsync(HttpClient client, Guid taskId, DateOnly startDate, DateOnly? endDate)
    {
        var response = await client.PutAsJsonAsync($"/tasks/{taskId}/recurrence", new
        {
            isEnabled = true,
            frequency = "Daily",
            interval = 1,
            startDate,
            endDate,
            notificationsEnabled = false,
            reminderMinutesBefore = 10
        });
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(MindflowApiFactory.Json))!;
    }

    private static async Task AssertBadRequestAsync(string message, HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{(int)response.StatusCode}: {body}");
        using var error = JsonDocument.Parse(body);
        Assert.Equal(message, error.RootElement.GetProperty("error").GetString());
    }

    private static TaskStatusOptionResponse Option(TaskStatusTemplateResponse template, string name) =>
        template.Statuses.Single(status => status.Name == name);

    private static void AssertOption(TaskStatusOptionResponse expected, TaskDetailResponse task) =>
        Assert.Equal((expected.Id, expected.Name, expected.Color), (task.StatusOptionId.GetValueOrDefault(), task.StatusName, task.StatusColor));

    private static void AssertNoOption(TaskDetailResponse task)
    {
        Assert.Null(task.StatusOptionId);
        Assert.Null(task.StatusName);
        Assert.Null(task.StatusColor);
    }

    private Task<TaskItem> LoadTaskAsync(Guid id) =>
        factory.WithDbAsync(db => db.Tasks.IgnoreQueryFilters().AsNoTracking().FirstAsync(task => task.Id == id));

    private Task<List<TaskItem>> LoadOccurrencesAsync(Guid sourceId) =>
        factory.WithDbAsync(db => db.Tasks.IgnoreQueryFilters().AsNoTracking()
            .Where(task => task.RecurringTaskId == sourceId)
            .OrderBy(task => task.RecurrenceOccurrenceDate)
            .ToListAsync());

    private static DateOnly WarsawToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw")).DateTime);
}

using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests;

public class TaskTrashApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    private const string ExternalBase = "/api/integration/v1/tasks/external";

    [LocalDatabaseFact]
    public async Task Deleted_task_leaves_the_lists_but_stays_in_the_database()
    {
        var (client, _) = await CreateClientAsync();
        var task = await CreateTaskAsync(client, new { content = "Raport", subtasks = new[] { new { content = "Szkic" } } });

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/tasks/{task.Id}")).StatusCode);

        Assert.DoesNotContain(await GetTasksAsync(client), item => item.Id == task.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/tasks/{task.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/tasks/{task.Id}")).StatusCode);
        var row = await LoadRowAsync(task.Id);
        Assert.NotNull(row.DeletedAt);
        Assert.Single(row.Subtasks);
    }

    [LocalDatabaseFact]
    public async Task Deleting_a_recurring_template_trashes_its_occurrences_under_one_timestamp()
    {
        var (client, _) = await CreateClientAsync();
        var template = await CreateDailySeriesAsync(client, "Podlać kwiaty", daysBack: 3);
        var occurrences = await LoadOccurrencesAsync(template.Id);
        Assert.Equal(4, occurrences.Count);
        var trashedEarlier = occurrences[0].Id;
        await client.DeleteAsync($"/tasks/{trashedEarlier}");

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/tasks/{template.Id}")).StatusCode);

        var deletedAt = (await LoadRowAsync(template.Id)).DeletedAt;
        Assert.NotNull(deletedAt);
        occurrences = await LoadOccurrencesAsync(template.Id);
        Assert.All(occurrences.Where(item => item.Id != trashedEarlier), item => Assert.Equal(deletedAt, item.DeletedAt));
        Assert.NotEqual(deletedAt, occurrences.Single(item => item.Id == trashedEarlier).DeletedAt);
        var visible = await GetTasksAsync(client);
        Assert.DoesNotContain(visible, item => item.Id == template.Id || item.RecurringTaskId == template.Id);
    }

    [LocalDatabaseFact]
    public async Task Integration_delete_is_soft_and_the_external_id_can_be_created_again()
    {
        var user = await factory.CreateUserAsync();
        using var integration = factory.CreateIntegrationClient(await factory.CreateManualTokenAsync(
            user.Id,
            IntegrationTokenScope.TasksRead,
            IntegrationTokenScope.TasksCreate,
            IntegrationTokenScope.TasksUpdate,
            IntegrationTokenScope.TasksDelete));
        var externalId = Guid.NewGuid().ToString();
        var url = $"{ExternalBase}/jira/{externalId}";

        var first = await ReadTaskAsync(await integration.PutAsJsonAsync(url, new { content = "Zlecenie" }, MindflowApiFactory.Json));
        Assert.Equal(HttpStatusCode.NoContent, (await integration.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await integration.GetAsync(url)).StatusCode);
        Assert.NotNull((await LoadRowAsync(first.Id)).DeletedAt);

        var recreated = await integration.PutAsJsonAsync(url, new { content = "Zlecenie ponownie" }, MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.Created, recreated.StatusCode);
        var second = await ReadTaskAsync(recreated);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(second.Id, (await ReadTaskAsync(await integration.GetAsync(url))).Id);
    }

    [LocalDatabaseFact]
    public async Task Trash_lists_deleted_tasks_newest_first_and_restore_brings_them_back()
    {
        var (client, _) = await CreateClientAsync();
        var report = await CreateTaskAsync(client, new
        {
            content = "Raport",
            subtasks = new[] { new { content = "Szkic" }, new { content = "Korekta" } }
        });
        var call = await CreateTaskAsync(client, new { content = "Telefon" });
        await client.DeleteAsync($"/tasks/{report.Id}");
        await client.DeleteAsync($"/tasks/{call.Id}");

        var trash = await GetTrashAsync(client);
        Assert.Equal([call.Id, report.Id], trash.Select(item => item.Id));
        Assert.Equal(2, trash[1].SubtaskTotalCount);
        Assert.True(trash[0].DeletedAt >= trash[1].DeletedAt);

        var response = await client.PostAsync($"/tasks/{report.Id}/restore", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var restored = await ReadTaskAsync(response);
        Assert.Equal(report.Id, restored.Id);
        Assert.Equal(["Szkic", "Korekta"], restored.Subtasks.Select(subtask => subtask.Content));
        Assert.Contains(await GetTasksAsync(client), item => item.Id == report.Id);
        Assert.Equal([call.Id], (await GetTrashAsync(client)).Select(item => item.Id));
        Assert.Null((await LoadRowAsync(report.Id)).DeletedAt);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/tasks/{report.Id}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/tasks/{Guid.NewGuid()}/restore", null)).StatusCode);
    }

    [LocalDatabaseFact]
    public async Task Restoring_a_recurring_template_brings_back_the_occurrences_deleted_with_it()
    {
        var (client, _) = await CreateClientAsync();
        var template = await CreateDailySeriesAsync(client, "Podlać kwiaty", daysBack: 3);
        var occurrences = await LoadOccurrencesAsync(template.Id);
        var trashedEarlier = occurrences[0].Id;
        await client.DeleteAsync($"/tasks/{trashedEarlier}");
        await client.DeleteAsync($"/tasks/{template.Id}");
        Assert.Equal(5, (await GetTrashAsync(client)).Count);

        var response = await client.PostAsync($"/tasks/{template.Id}/restore", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull((await ReadTaskAsync(response)).Recurrence);
        var visible = await GetTasksAsync(client);
        Assert.Contains(visible, item => item.Id == template.Id);
        Assert.Equal(
            occurrences.Skip(1).Select(item => item.Id).Order(),
            visible.Where(item => item.RecurringTaskId == template.Id).Select(item => item.Id).Order());
        Assert.Equal([trashedEarlier], (await GetTrashAsync(client)).Select(item => item.Id));
    }

    [LocalDatabaseFact]
    public async Task Restore_conflicts_when_the_external_id_was_taken_again()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        using var integration = factory.CreateIntegrationClient(await factory.CreateManualTokenAsync(
            user.Id,
            IntegrationTokenScope.TasksCreate,
            IntegrationTokenScope.TasksUpdate,
            IntegrationTokenScope.TasksDelete));
        var url = $"{ExternalBase}/jira/{Guid.NewGuid()}";
        var first = await ReadTaskAsync(await integration.PutAsJsonAsync(url, new { content = "Zlecenie" }, MindflowApiFactory.Json));
        await integration.DeleteAsync(url);
        await integration.PutAsJsonAsync(url, new { content = "Zlecenie ponownie" }, MindflowApiFactory.Json);

        var response = await client.PostAsync($"/tasks/{first.Id}/restore", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(await GetTrashAsync(client), item => item.Id == first.Id);
    }

    [LocalDatabaseFact]
    public async Task Trash_follows_the_task_access_rules()
    {
        var owner = await factory.CreateUserAsync();
        var member = await factory.CreateUserAsync();
        var stranger = await factory.CreateUserAsync();
        var space = await factory.CreateSpaceAsync(owner.Id);
        var project = await factory.CreateProjectAsync(owner.Id, "Wspólny", space.Id);
        await factory.WithDbAsync(async db =>
        {
            db.SpaceMembers.Add(new SpaceMember { Id = Guid.NewGuid(), SpaceId = space.Id, UserId = member.Id, Role = SpaceRole.Member, JoinedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
        using var ownerClient = factory.CreateUserClient(owner.Id);
        using var memberClient = factory.CreateUserClient(member.Id);
        using var strangerClient = factory.CreateUserClient(stranger.Id);
        var shared = await CreateTaskAsync(ownerClient, new { content = "Wspólne", projectId = project.Id });
        var personal = await CreateTaskAsync(ownerClient, new { content = "Prywatne" });
        await ownerClient.DeleteAsync($"/tasks/{shared.Id}");
        await ownerClient.DeleteAsync($"/tasks/{personal.Id}");

        Assert.Empty(await GetTrashAsync(strangerClient));
        Assert.Equal(HttpStatusCode.NotFound, (await strangerClient.PostAsync($"/tasks/{shared.Id}/restore", null)).StatusCode);
        Assert.Equal([shared.Id], (await GetTrashAsync(memberClient)).Select(item => item.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await memberClient.PostAsync($"/tasks/{personal.Id}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await memberClient.PostAsync($"/tasks/{shared.Id}/restore", null)).StatusCode);
        Assert.Equal([personal.Id], (await GetTrashAsync(ownerClient)).Select(item => item.Id));
    }

    [LocalDatabaseFact]
    public async Task Time_entries_of_a_trashed_task_stay_hidden_until_it_is_restored()
    {
        var (client, _) = await CreateClientAsync();
        var task = await CreateTaskAsync(client, new { content = "Raport" });
        var logged = await client.PostAsJsonAsync($"/tasks/{task.Id}/time-entries", new { workDate = "2030-01-10", durationMinutes = 90 });
        logged.EnsureSuccessStatusCode();
        var entryId = (await logged.Content.ReadFromJsonAsync<TaskTimeEntryMutationResponse>(MindflowApiFactory.Json))!.TimeEntry.Id;
        var standalone = await client.PostAsJsonAsync("/time-entries", new { content = "Zakupy", workDate = "2030-01-10", durationMinutes = 30 });
        standalone.EnsureSuccessStatusCode();
        var standaloneId = (await standalone.Content.ReadFromJsonAsync<TaskTimeEntryResponse>(MindflowApiFactory.Json))!.Id;

        await client.DeleteAsync($"/tasks/{task.Id}");

        Assert.Equal([standaloneId], (await GetEntriesAsync(client)).Select(entry => entry.Id));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"/time-entries/{entryId}", new { durationMinutes = 10 })).StatusCode);
        Assert.Equal(90, (await GetTrashAsync(client)).Single().LoggedMinutes);

        var restored = await ReadTaskAsync(await client.PostAsync($"/tasks/{task.Id}/restore", null));

        Assert.Equal(90, restored.LoggedMinutes);
        Assert.Equal(new[] { entryId, standaloneId }.Order(), (await GetEntriesAsync(client)).Select(entry => entry.Id).Order());
        Assert.Single((await client.GetFromJsonAsync<List<TaskTimeEntryResponse>>($"/tasks/{task.Id}/time-entries", MindflowApiFactory.Json))!);
    }

    [LocalDatabaseFact]
    public async Task Trashed_occurrence_is_neither_generated_again_nor_previewed()
    {
        var (client, userId) = await CreateClientAsync();
        var template = await CreateDailySeriesAsync(client, "Podlać kwiaty", daysBack: 3);
        var trashed = (await LoadOccurrencesAsync(template.Id))[1];
        await client.DeleteAsync($"/tasks/{trashed.Id}");

        int created;
        using (var scope = factory.Services.CreateScope())
            created = await scope.ServiceProvider.GetRequiredService<ITaskRecurrenceService>().MaterializePastDueForUserAsync(userId);
        var visible = await GetTasksAsync(client);
        var today = WarsawToday();
        var previews = await client.GetFromJsonAsync<List<RecurringTaskPreviewResponse>>(
            $"/tasks/recurrence-occurrences?from={today.AddDays(-3):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}",
            MindflowApiFactory.Json);

        Assert.Equal(0, created);
        Assert.Equal(4, (await LoadOccurrencesAsync(template.Id)).Count);
        Assert.Equal(3, visible.Count(item => item.RecurringTaskId == template.Id));
        Assert.Equal([today.AddDays(1)], previews!.Select(preview => preview.OccurrenceDate));
    }

    [LocalDatabaseFact]
    public async Task Calendar_blocks_of_a_trashed_task_are_hidden_until_it_is_restored()
    {
        var (client, userId) = await CreateClientAsync();
        var task = await CreateTaskAsync(client, new { content = "Raport" });
        var created = await client.PostAsJsonAsync("/calendar/blocks", new { taskId = task.Id, startAt = "2030-01-10T09:00:00Z", durationMinutes = 60 });
        created.EnsureSuccessStatusCode();
        var taskBlock = (await created.Content.ReadFromJsonAsync<CalendarBlockResponse>(MindflowApiFactory.Json))!.Id;
        var orphanBlock = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            db.CalendarBlocks.Add(new CalendarBlock
            {
                Id = orphanBlock,
                UserId = userId,
                TaskId = Guid.NewGuid(),
                StartAt = new DateTimeOffset(2030, 1, 10, 12, 0, 0, TimeSpan.Zero),
                DurationMinutes = 30,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        });

        await client.DeleteAsync($"/tasks/{task.Id}");
        var whileTrashed = await GetBlocksAsync(client);
        await client.PostAsync($"/tasks/{task.Id}/restore", null);

        Assert.Equal([orphanBlock], whileTrashed.Select(block => block.Id));
        Assert.Equal([taskBlock, orphanBlock], (await GetBlocksAsync(client)).Select(block => block.Id));
    }

    [LocalDatabaseFact]
    public async Task Pending_suggestion_actions_skip_a_trashed_task()
    {
        var (client, userId) = await CreateClientAsync();
        var task = await CreateTaskAsync(client, new { content = "Raport" });
        await factory.WithDbAsync(async db =>
        {
            db.AiSuggestions.Add(new AiSuggestion
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Title = "Podnieś priorytet",
                Body = "Raport czeka",
                Status = SuggestionStatus.Pending,
                GeneratedForDate = WarsawToday(),
                CreatedAt = DateTimeOffset.UtcNow,
                Actions = [new SuggestionAction { Id = Guid.NewGuid(), TaskId = task.Id, ActionType = SuggestionActionType.ChangePriority, Payload = "{\"priority\":\"P1\"}" }]
            });
            await db.SaveChangesAsync();
        });

        await client.DeleteAsync($"/tasks/{task.Id}");
        var whileTrashed = await GetSuggestionsAsync(client);
        await client.PostAsync($"/tasks/{task.Id}/restore", null);

        Assert.Empty(Assert.Single(whileTrashed).Actions);
        Assert.Equal("Raport", Assert.Single(Assert.Single(await GetSuggestionsAsync(client)).Actions).TaskTitle);
    }

    [LocalDatabaseFact]
    public async Task Tag_rename_and_removal_reach_trashed_tasks()
    {
        var (client, userId) = await CreateClientAsync();
        var project = await factory.CreateProjectAsync(userId, "TMS");
        var task = await CreateTaskAsync(client, new { content = "Raport", projectId = project.Id, tags = new[] { "pilne", "biuro" } });
        await client.DeleteAsync($"/tasks/{task.Id}");

        (await client.PutAsJsonAsync($"/projects/{project.Id}/tags/pilne", new { name = "ważne" })).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/projects/{project.Id}/tags/biuro")).EnsureSuccessStatusCode();
        var restored = await ReadTaskAsync(await client.PostAsync($"/tasks/{task.Id}/restore", null));

        Assert.Equal(["ważne"], restored.Tags);
    }

    [LocalDatabaseFact]
    public async Task Deleting_a_space_trashes_its_tasks_and_restore_brings_them_to_the_inbox()
    {
        var owner = await factory.CreateUserAsync();
        var member = await factory.CreateUserAsync();
        var space = await factory.CreateSpaceAsync(owner.Id);
        var project = await factory.CreateProjectAsync(owner.Id, "Wspólny", space.Id);
        await factory.WithDbAsync(async db =>
        {
            db.SpaceMembers.Add(new SpaceMember { Id = Guid.NewGuid(), SpaceId = space.Id, UserId = member.Id, Role = SpaceRole.Member, JoinedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
        using var ownerClient = factory.CreateUserClient(owner.Id);
        using var memberClient = factory.CreateUserClient(member.Id);
        var ownerTask = await CreateTaskAsync(ownerClient, new { content = "Moje", projectId = project.Id, tags = new[] { "pilne" } });
        var memberTask = await CreateTaskAsync(memberClient, new { content = "Członka", projectId = project.Id });
        var inboxTask = await CreateTaskAsync(ownerClient, new { content = "W skrzynce" });
        var series = await CreateDailySeriesAsync(ownerClient, "Codziennie", daysBack: 1, project.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await ownerClient.DeleteAsync($"/spaces/{space.Id}")).StatusCode);

        Assert.Equal([inboxTask.Id], (await GetTasksAsync(ownerClient)).Select(item => item.Id));
        Assert.Equal(4, (await GetTrashAsync(ownerClient)).Count);
        Assert.Contains(await GetTrashAsync(ownerClient), item => item.Id == ownerTask.Id);
        Assert.Equal([memberTask.Id], (await GetTrashAsync(memberClient)).Select(item => item.Id));
        Assert.Equal((await LoadRowAsync(ownerTask.Id)).DeletedAt, (await LoadRowAsync(memberTask.Id)).DeletedAt);

        var response = await ownerClient.PostAsync($"/tasks/{ownerTask.Id}/restore", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var restored = await ReadTaskAsync(response);
        Assert.Null(restored.ProjectId);
        Assert.Empty(restored.Tags);
        var listed = Assert.Single(await GetTasksAsync(ownerClient), item => item.Id == ownerTask.Id);
        Assert.Null(listed.ProjectId);

        Assert.Equal(HttpStatusCode.OK, (await ownerClient.PostAsync($"/tasks/{series.Id}/restore", null)).StatusCode);
        var seriesTasks = (await GetTasksAsync(ownerClient)).Where(item => item.Id == series.Id || item.RecurringTaskId == series.Id).ToList();
        Assert.Equal(3, seriesTasks.Count);
        Assert.All(seriesTasks, item => Assert.Null(item.ProjectId));
        Assert.Empty(await GetTrashAsync(ownerClient));
    }

    private static async Task<List<SuggestionResponse>> GetSuggestionsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<SuggestionResponse>>("/suggestions", MindflowApiFactory.Json))!;

    private static async Task<List<CalendarBlockResponse>> GetBlocksAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<CalendarBlockResponse>>("/calendar/blocks?from=2030-01-10&to=2030-01-10", MindflowApiFactory.Json))!;

    private static async Task<List<TaskTimeEntryResponse>> GetEntriesAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<TaskTimeEntryResponse>>("/time-entries?from=2030-01-10&to=2030-01-10", MindflowApiFactory.Json))!;

    private async Task<(HttpClient Client, Guid UserId)> CreateClientAsync()
    {
        var user = await factory.CreateUserAsync();
        return (factory.CreateUserClient(user.Id), user.Id);
    }

    private static async Task<TaskDetailResponse> CreateTaskAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/tasks", body);
        response.EnsureSuccessStatusCode();
        return await ReadTaskAsync(response);
    }

    private static async Task<TaskDetailResponse> CreateDailySeriesAsync(HttpClient client, string content, int daysBack, Guid? projectId = null)
    {
        var template = await CreateTaskAsync(client, new { content, projectId });
        var response = await client.PutAsJsonAsync($"/tasks/{template.Id}/recurrence", new
        {
            isEnabled = true,
            frequency = "Daily",
            interval = 1,
            startDate = WarsawToday().AddDays(-daysBack),
            notificationsEnabled = false,
            reminderMinutesBefore = 10
        });
        response.EnsureSuccessStatusCode();
        return template;
    }

    private static DateOnly WarsawToday() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw")).DateTime);

    private static async Task<List<TaskListResponse>> GetTasksAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<TaskListResponse>>("/tasks", MindflowApiFactory.Json))!;

    private static async Task<List<TrashItem>> GetTrashAsync(HttpClient client)
    {
        var response = await client.GetAsync("/tasks/trash");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<TrashItem>>(MindflowApiFactory.Json))!;
    }

    private sealed record TrashItem(Guid Id, string Content, Guid? RecurringTaskId, int SubtaskTotalCount, int LoggedMinutes, DateTimeOffset DeletedAt);

    private static async Task<TaskDetailResponse> ReadTaskAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json))!;

    private Task<TaskItem> LoadRowAsync(Guid id) =>
        factory.WithDbAsync(db => db.Tasks.IgnoreQueryFilters().AsNoTracking()
            .Include(task => task.Subtasks)
            .SingleAsync(task => task.Id == id));

    private Task<List<TaskItem>> LoadOccurrencesAsync(Guid templateId) =>
        factory.WithDbAsync(db => db.Tasks.IgnoreQueryFilters().AsNoTracking()
            .Where(task => task.RecurringTaskId == templateId)
            .OrderBy(task => task.RecurrenceOccurrenceDate)
            .ToListAsync());
}

using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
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

    private static async Task<TaskDetailResponse> CreateDailySeriesAsync(HttpClient client, string content, int daysBack)
    {
        var template = await CreateTaskAsync(client, new { content });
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

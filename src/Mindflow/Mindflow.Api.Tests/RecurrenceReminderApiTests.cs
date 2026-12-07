using System.Net;
using System.Net.Http.Json;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests;

public class RecurrenceReminderApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    [LocalDatabaseFact]
    public async Task Recurrence_api_stores_reminder_time_and_channels()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        var created = await (await client.PostAsJsonAsync("/tasks", new { content = "Raport" }))
            .Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json);
        var start = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);

        var response = await client.PutAsJsonAsync($"/tasks/{created!.Id}/recurrence", new
        {
            isEnabled = true,
            frequency = "Weekly",
            interval = 1,
            startDate = start,
            notificationsEnabled = true,
            reminderMinutesBefore = 10,
            reminderTime = "08:30:00",
            reminderChannels = new[] { "push", "email" }
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var recurrence = (await response.Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json))!.Recurrence!;
        Assert.Equal(new TimeOnly(8, 30), recurrence.ReminderTime);
        Assert.Equal(["push", "email"], recurrence.ReminderChannels);

        var defaults = await client.PutAsJsonAsync($"/tasks/{created.Id}/recurrence", new
        {
            isEnabled = true,
            frequency = "Weekly",
            interval = 1,
            startDate = start,
            notificationsEnabled = true,
            reminderMinutesBefore = 10
        });
        var all = (await defaults.Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json))!.Recurrence!;
        Assert.Null(all.ReminderTime);
        Assert.Equal(["app", "push", "email", "telegram"], all.ReminderChannels);

        var invalid = await client.PutAsJsonAsync($"/tasks/{created.Id}/recurrence", new
        {
            isEnabled = true,
            frequency = "Weekly",
            interval = 1,
            startDate = start,
            notificationsEnabled = true,
            reminderMinutesBefore = 10,
            reminderChannels = new[] { "fax" }
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }
}

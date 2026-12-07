using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests.Reminders;

public class TaskRemindersApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    private async Task<Guid> SeedTaskAsync(Guid userId, Guid? projectId = null)
    {
        var task = new TaskItem { Id = Guid.NewGuid(), UserId = userId, ProjectId = projectId, Content = "Zadzwoń do banku", CreatedAt = DateTimeOffset.UtcNow };
        await factory.WithDbAsync(async db =>
        {
            db.Tasks.Add(task);
            await db.SaveChangesAsync();
        });
        return task.Id;
    }

    private static object Body(DateTimeOffset remindAt, params string[] channels) =>
        new { remindAt = remindAt.ToString("yyyy-MM-dd'T'HH:mm:sszzz"), channels };

    [LocalDatabaseFact]
    public async Task Creates_lists_sorted_and_deletes_reminders()
    {
        var user = await factory.CreateUserAsync();
        var taskId = await SeedTaskAsync(user.Id);
        using var client = factory.CreateUserClient(user.Id);
        var later = new DateTimeOffset(DateTime.UtcNow.AddDays(2).Date.AddHours(9), TimeSpan.Zero).ToOffset(TimeSpan.FromHours(1));
        var sooner = later.AddDays(-1);

        var first = await client.PostAsJsonAsync($"/tasks/{taskId}/reminders", Body(later, "app", "email"));
        var second = await client.PostAsJsonAsync($"/tasks/{taskId}/reminders", Body(sooner, "telegram", "push"));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var created = await first.Content.ReadFromJsonAsync<TaskReminderResponse>(MindflowApiFactory.Json);
        Assert.Equal(later, created!.RemindAt);
        Assert.Equal(["app", "email"], created.Channels);
        Assert.Null(created.SentAt);

        var list = (await client.GetFromJsonAsync<List<TaskReminderResponse>>($"/tasks/{taskId}/reminders", MindflowApiFactory.Json))!;
        Assert.Equal([sooner, later], list.Select(r => r.RemindAt).ToArray());
        Assert.Equal(["push", "telegram"], list[0].Channels);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/tasks/{taskId}/reminders/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/tasks/{taskId}/reminders/{created.Id}")).StatusCode);
        Assert.Single((await client.GetFromJsonAsync<List<TaskReminderResponse>>($"/tasks/{taskId}/reminders", MindflowApiFactory.Json))!);
    }

    [LocalDatabaseFact]
    public async Task Response_uses_the_documented_field_names()
    {
        var user = await factory.CreateUserAsync();
        var taskId = await SeedTaskAsync(user.Id);
        using var client = factory.CreateUserClient(user.Id);

        var response = await client.PostAsJsonAsync($"/tasks/{taskId}/reminders", Body(DateTimeOffset.UtcNow.AddHours(1), "app"));

        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(["id", "remindAt", "channels", "sentAt"], json.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(JsonValueKind.Array, json.GetProperty("channels").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("sentAt").ValueKind);
    }

    [LocalDatabaseFact]
    public async Task Rejects_invalid_channels_and_past_moments()
    {
        var user = await factory.CreateUserAsync();
        var taskId = await SeedTaskAsync(user.Id);
        using var client = factory.CreateUserClient(user.Id);
        var future = DateTimeOffset.UtcNow.AddHours(1);

        object[] invalid =
        [
            Body(future),
            Body(future, "sms"),
            Body(future, "app", "fax"),
            new { remindAt = future },
            new { channels = new[] { "app" } },
            Body(DateTimeOffset.UtcNow.AddMinutes(-5), "app")
        ];
        foreach (var body in invalid)
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/tasks/{taskId}/reminders", body)).StatusCode);

        var withinTolerance = await client.PostAsJsonAsync($"/tasks/{taskId}/reminders", Body(DateTimeOffset.UtcNow.AddSeconds(-30), "app"));
        Assert.Equal(HttpStatusCode.Created, withinTolerance.StatusCode);
    }

    [LocalDatabaseFact]
    public async Task Rejects_an_active_series_template()
    {
        var user = await factory.CreateUserAsync();
        var taskId = await SeedTaskAsync(user.Id);
        await factory.WithDbAsync(async db =>
        {
            db.TaskRecurrences.Add(new TaskRecurrence
            {
                TaskId = taskId,
                IsEnabled = true,
                Frequency = TaskRecurrenceFrequency.Daily,
                StartDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        });
        using var client = factory.CreateUserClient(user.Id);

        var response = await client.PostAsJsonAsync($"/tasks/{taskId}/reminders", Body(DateTimeOffset.UtcNow.AddHours(1), "app"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [LocalDatabaseFact]
    public async Task Foreign_or_missing_task_is_not_found()
    {
        var owner = await factory.CreateUserAsync();
        var stranger = await factory.CreateUserAsync();
        var taskId = await SeedTaskAsync(owner.Id);
        using var ownerClient = factory.CreateUserClient(owner.Id);
        var created = await (await ownerClient.PostAsJsonAsync($"/tasks/{taskId}/reminders", Body(DateTimeOffset.UtcNow.AddHours(1), "app")))
            .Content.ReadFromJsonAsync<TaskReminderResponse>(MindflowApiFactory.Json);
        using var client = factory.CreateUserClient(stranger.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/tasks/{taskId}/reminders")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync($"/tasks/{taskId}/reminders", Body(DateTimeOffset.UtcNow.AddHours(1), "app"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/tasks/{taskId}/reminders/{created!.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/tasks/{Guid.NewGuid()}/reminders")).StatusCode);
        Assert.Single((await ownerClient.GetFromJsonAsync<List<TaskReminderResponse>>($"/tasks/{taskId}/reminders", MindflowApiFactory.Json))!);
    }

    [LocalDatabaseFact]
    public async Task Reminders_on_a_shared_task_are_personal()
    {
        var owner = await factory.CreateUserAsync();
        var member = await factory.CreateUserAsync();
        var space = await factory.CreateSpaceAsync(owner.Id);
        var project = await factory.CreateProjectAsync(owner.Id, spaceId: space.Id);
        await factory.WithDbAsync(async db =>
        {
            db.SpaceMembers.Add(new SpaceMember { Id = Guid.NewGuid(), SpaceId = space.Id, UserId = member.Id, Role = SpaceRole.Member, JoinedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
        var taskId = await SeedTaskAsync(owner.Id, project.Id);
        using var ownerClient = factory.CreateUserClient(owner.Id);
        using var memberClient = factory.CreateUserClient(member.Id);
        var ownerReminder = await (await ownerClient.PostAsJsonAsync($"/tasks/{taskId}/reminders", Body(DateTimeOffset.UtcNow.AddHours(1), "app")))
            .Content.ReadFromJsonAsync<TaskReminderResponse>(MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.Created, (await memberClient.PostAsJsonAsync($"/tasks/{taskId}/reminders", Body(DateTimeOffset.UtcNow.AddHours(2), "push"))).StatusCode);

        var memberList = await memberClient.GetFromJsonAsync<List<TaskReminderResponse>>($"/tasks/{taskId}/reminders", MindflowApiFactory.Json);
        Assert.Equal(["push"], Assert.Single(memberList!).Channels);
        Assert.Equal(HttpStatusCode.NotFound, (await memberClient.DeleteAsync($"/tasks/{taskId}/reminders/{ownerReminder!.Id}")).StatusCode);
    }
}

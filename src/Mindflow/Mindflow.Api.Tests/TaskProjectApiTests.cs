using System.Net;
using System.Net.Http.Json;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests;

public class TaskProjectApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    [LocalDatabaseFact]
    public async Task Clear_project_moves_the_task_back_to_the_inbox()
    {
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateUserClient(user.Id);
        var project = await factory.CreateProjectAsync(user.Id, "Rendmark", (await factory.CreateSpaceAsync(user.Id)).Id);
        var created = await (await client.PostAsJsonAsync("/tasks", new { content = "Faktura", projectId = project.Id, tags = new[] { "pilne" } }))
            .Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json);

        var conflicting = await client.PutAsJsonAsync($"/tasks/{created!.Id}", new { projectId = project.Id, clearProject = true });
        var cleared = await client.PutAsJsonAsync($"/tasks/{created.Id}", new { clearProject = true });
        var task = await cleared.Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, conflicting.StatusCode);
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null(task!.ProjectId);
        Assert.Empty(task.Tags);
    }

    [LocalDatabaseFact]
    public async Task Space_scoped_key_cannot_move_a_task_to_the_inbox()
    {
        using var fixture = await SpaceFixture.CreateAsync(factory);
        var client = await fixture.ScopedClientAsync();

        var response = await client.PatchAsJsonAsync($"/api/integration/v1/tasks/{fixture.TaskId}", new { clearProject = true });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}

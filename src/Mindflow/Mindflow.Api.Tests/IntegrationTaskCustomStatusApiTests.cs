using System.Net;
using System.Net.Http.Json;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Tests;

public class IntegrationTaskCustomStatusApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    private const string Base = "/api/integration/v1";

    private static readonly (string Name, string Color, string Category)[] Posts =
    [
        ("Szkic", "#64748b", "NotStarted"),
        ("Review", "#f59e0b", "InProgress"),
        ("Gotowy", "#22c55e", "Completed")
    ];

    [LocalDatabaseFact]
    public async Task TaskStatuses_TemplatedProject_ReturnsOrderedOptions()
    {
        var world = await CreateWorldAsync();

        var response = await world.Integration.GetAsync($"{Base}/projects/{world.Project.Id}/task-statuses");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<IntegrationProjectTaskStatusesResponse>(MindflowApiFactory.Json))!;
        Assert.Equal((world.Template.Id, "Posty"), (body.TemplateId, body.TemplateName));
        Assert.Equal(
            [("Szkic", "#64748b", TaskStatus.NotStarted), ("Review", "#f59e0b", TaskStatus.InProgress), ("Gotowy", "#22c55e", TaskStatus.Completed)],
            body.Statuses.Select(status => (status.Name, status.Color, status.Category)));
        Assert.Equal(world.Template.Statuses.Select(status => status.Id), body.Statuses.Select(status => status.Id));
    }

    [LocalDatabaseFact]
    public async Task TaskStatuses_ProjectWithoutTemplate_ReturnsEmpty()
    {
        var world = await CreateWorldAsync();
        var plain = await CreateProjectAsync(world.User, world.Space.Id, null);

        var body = await world.Integration.GetFromJsonAsync<IntegrationProjectTaskStatusesResponse>(
            $"{Base}/projects/{plain.Id}/task-statuses", MindflowApiFactory.Json);

        Assert.Null(body!.TemplateId);
        Assert.Null(body.TemplateName);
        Assert.Empty(body.Statuses);
    }

    [LocalDatabaseFact]
    public async Task TaskStatuses_RequiresProjectsRead()
    {
        var world = await CreateWorldAsync();
        var token = await factory.CreateManualTokenAsync(world.UserId, IntegrationTokenScope.TasksRead);
        using var tasksOnly = factory.CreateIntegrationClient(token);

        var forbidden = await tasksOnly.GetAsync($"{Base}/projects/{world.Project.Id}/task-statuses");
        var foreign = await CreateWorldAsync();
        var outOfReach = await world.Integration.GetAsync($"{Base}/projects/{foreign.Project.Id}/task-statuses");

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, outOfReach.StatusCode);
    }

    [LocalDatabaseFact]
    public async Task IntegrationPatch_ByStatusName_IsCaseAndSpaceInsensitive()
    {
        var world = await CreateWorldAsync();
        var task = await CreateTaskAsync(world.Integration, new { content = "Post", projectId = world.Project.Id });

        var response = await world.Integration.PatchAsJsonAsync($"{Base}/tasks/{task.Id}", new { statusName = "  rEVIEW " }, MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var patched = (await response.Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json))!;
        Assert.Equal(("Review", "#f59e0b", TaskStatus.InProgress), (patched.StatusName, patched.StatusColor, patched.Status));
        Assert.Equal(world.Template.Statuses.Single(status => status.Name == "Review").Id, patched.StatusOptionId);
    }

    [LocalDatabaseFact]
    public async Task IntegrationCreate_UnknownStatusName_Returns400()
    {
        var world = await CreateWorldAsync();

        var response = await world.Integration.PostAsJsonAsync(
            $"{Base}/tasks", new { content = "Post", projectId = world.Project.Id, statusName = "Nie ma" }, MindflowApiFactory.Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Projekt nie ma takiego statusu zadania.", await response.Content.ReadAsStringAsync());
    }

    [LocalDatabaseFact]
    public async Task IntegrationTask_ContainsStatusName()
    {
        var world = await CreateWorldAsync();
        var created = await CreateTaskAsync(world.Integration, new { content = "Post", projectId = world.Project.Id, statusName = "Gotowy" });

        var page = await world.Integration.GetFromJsonAsync<IntegrationTaskPageResponse>(
            $"{Base}/tasks?projectId={world.Project.Id}", MindflowApiFactory.Json);

        var item = page!.Items.Single(task => task.Id == created.Id);
        Assert.Equal(("Gotowy", "#22c55e"), (item.StatusName, item.StatusColor));
        Assert.Equal(world.Template.Statuses.Single(status => status.Name == "Gotowy").Id, item.StatusOptionId);
    }

    [LocalDatabaseFact]
    public async Task IntegrationChanges_TaskSnapshot_ContainsStatusName()
    {
        var world = await CreateWorldAsync();
        var start = await GetChangesAsync(world.Integration, "latest");
        var created = await CreateTaskAsync(world.Integration, new { content = "Post", projectId = world.Project.Id, statusName = "Review" });

        var page = await GetChangesAsync(world.Integration, start.NextCursor);

        var snapshot = page.Items.Single(item => item.TaskId == created.Id).Task!;
        Assert.Equal(("Review", "#f59e0b"), (snapshot.StatusName, snapshot.StatusColor));
        Assert.Equal(world.Template.Statuses.Single(status => status.Name == "Review").Id, snapshot.StatusOptionId);
    }

    private record World(
        User User, Guid UserId, Space Space, Project Project, TaskStatusTemplateResponse Template, HttpClient Integration);

    private async Task<World> CreateWorldAsync()
    {
        var user = await factory.CreateUserAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        var userClient = factory.CreateUserClient(user.Id);
        var response = await userClient.PostAsJsonAsync("/task-status-templates", new
        {
            name = "Posty",
            statuses = Posts.Select(status => new { name = status.Name, color = status.Color, category = status.Category })
        });
        response.EnsureSuccessStatusCode();
        var template = (await response.Content.ReadFromJsonAsync<TaskStatusTemplateResponse>(MindflowApiFactory.Json))!;
        var project = await CreateProjectAsync(user, space.Id, template.Id);
        var token = await factory.CreateManualTokenAsync(
            user.Id,
            IntegrationTokenScope.ProjectsRead,
            IntegrationTokenScope.TasksRead,
            IntegrationTokenScope.TasksCreate,
            IntegrationTokenScope.TasksUpdate);
        return new World(user, user.Id, space, project, template, factory.CreateIntegrationClient(token));
    }

    private async Task<Project> CreateProjectAsync(User user, Guid spaceId, Guid? templateId)
    {
        using var client = factory.CreateUserClient(user.Id);
        var response = await client.PostAsJsonAsync($"/spaces/{spaceId}/projects",
            new { name = "Posty", color = "#3b82f6", taskStatusTemplateId = templateId });
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<Project>(MindflowApiFactory.Json))!;
    }

    private static async Task<TaskDetailResponse> CreateTaskAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync($"{Base}/tasks", body, MindflowApiFactory.Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json))!;
    }

    private static async Task<IntegrationChangesPageResponse> GetChangesAsync(HttpClient client, string since)
    {
        var response = await client.GetAsync($"{Base}/changes?since={since}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<IntegrationChangesPageResponse>(MindflowApiFactory.Json))!;
    }
}

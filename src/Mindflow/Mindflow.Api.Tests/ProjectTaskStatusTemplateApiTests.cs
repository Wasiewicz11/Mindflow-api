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

public class ProjectTaskStatusTemplateApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    private static readonly (string Name, string Category)[] Posts =
    [
        ("Szkic", "NotStarted"),
        ("Review", "InProgress"),
        ("Gotowy", "Completed")
    ];

    private static readonly (string Name, string Category)[] Other =
    [
        ("Backlog", "NotStarted"),
        ("Dev", "InProgress"),
        ("Review", "InProgress"),
        ("Done", "Completed")
    ];

    [LocalDatabaseFact]
    public async Task CreateProject_WithOwnTemplate_SetsIt()
    {
        var (client, user, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);

        var response = await client.PostAsJsonAsync($"/spaces/{space.Id}/projects",
            new { name = "Projekt", color = "#3b82f6", taskStatusTemplateId = template.Id });
        var project = await ReadProjectAsync(response);

        Assert.Equal(template.Id, project.TaskStatusTemplateId);
    }

    [LocalDatabaseFact]
    public async Task CreateProject_WithForeignTemplate_Returns400()
    {
        var (client, _, space) = await CreateUserAsync();
        var (stranger, _, _) = await CreateUserAsync();
        var foreign = await CreateTemplateAsync(stranger, "Obcy", Posts);

        var response = await client.PostAsJsonAsync($"/spaces/{space.Id}/projects",
            new { name = "Projekt", color = "#3b82f6", taskStatusTemplateId = foreign.Id });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Nie znaleziono szablonu statusów zadań.", error.RootElement.GetProperty("error").GetString());
    }

    [LocalDatabaseFact]
    public async Task UpdateProject_SetTemplate_RemapsTasksByCategory()
    {
        var (client, user, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await factory.CreateProjectAsync(user.Id, spaceId: space.Id);
        var task = await CreateTaskAsync(user.Id, project.Id, TaskStatus.InProgress, null);

        var updated = await PatchAsync(client, project, new { taskStatusTemplateId = template.Id });

        Assert.Equal(template.Id, updated.TaskStatusTemplateId);
        var reloaded = await LoadTaskAsync(task);
        Assert.Equal(template.Statuses.Single(status => status.Name == "Review").Id, reloaded.StatusOptionId);
        Assert.Equal(TaskStatus.InProgress, reloaded.Status);
    }

    [LocalDatabaseFact]
    public async Task UpdateProject_SwitchTemplate_KeepsSameNameAndCategory()
    {
        var (client, user, space) = await CreateUserAsync();
        var first = await CreateTemplateAsync(client, "Posty", Posts);
        var second = await CreateTemplateAsync(client, "Inne", Other);
        var project = await factory.CreateProjectAsync(user.Id, spaceId: space.Id);
        await PatchAsync(client, project, new { taskStatusTemplateId = first.Id });
        var task = await CreateTaskAsync(user.Id, project.Id, TaskStatus.InProgress, first.Statuses.Single(status => status.Name == "Review").Id);
        var completed = await CreateTaskAsync(user.Id, project.Id, TaskStatus.Completed, first.Statuses.Single(status => status.Name == "Gotowy").Id);

        await PatchAsync(client, project, new { taskStatusTemplateId = second.Id });

        Assert.Equal(second.Statuses.Single(status => status.Name == "Review").Id, (await LoadTaskAsync(task)).StatusOptionId);
        Assert.Equal(second.Statuses.Single(status => status.Name == "Done").Id, (await LoadTaskAsync(completed)).StatusOptionId);
    }

    [LocalDatabaseFact]
    public async Task UpdateProject_ClearTemplate_TasksLoseOption()
    {
        var (client, user, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await factory.CreateProjectAsync(user.Id, spaceId: space.Id);
        await PatchAsync(client, project, new { taskStatusTemplateId = template.Id });
        var task = await CreateTaskAsync(user.Id, project.Id, TaskStatus.InProgress, template.Statuses[1].Id);

        var updated = await PatchAsync(client, project, new { clearTaskStatusTemplate = true });

        Assert.Null(updated.TaskStatusTemplateId);
        var reloaded = await LoadTaskAsync(task);
        Assert.Null(reloaded.StatusOptionId);
        Assert.Equal(TaskStatus.InProgress, reloaded.Status);
    }

    [LocalDatabaseFact]
    public async Task ChangingProjectTemplate_RemapsTrashedTasksToo()
    {
        var (client, user, space) = await CreateUserAsync();
        var template = await CreateTemplateAsync(client, "Posty", Posts);
        var project = await factory.CreateProjectAsync(user.Id, spaceId: space.Id);
        var trashed = await CreateTaskAsync(user.Id, project.Id, TaskStatus.Completed, null, deleted: true);

        await PatchAsync(client, project, new { taskStatusTemplateId = template.Id });
        Assert.Equal(template.Statuses.Single(status => status.Name == "Gotowy").Id, (await LoadTaskAsync(trashed)).StatusOptionId);

        await PatchAsync(client, project, new { clearTaskStatusTemplate = true });
        Assert.Null((await LoadTaskAsync(trashed)).StatusOptionId);
    }

    [LocalDatabaseFact]
    public async Task UpdateProject_KeepCurrentForeignTemplate_Allowed()
    {
        var (owner, ownerUser, space) = await CreateUserAsync();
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
        var project = await factory.CreateProjectAsync(ownerUser.Id, spaceId: space.Id);
        await PatchAsync(owner, project, new { taskStatusTemplateId = template.Id });
        var task = await CreateTaskAsync(ownerUser.Id, project.Id, TaskStatus.InProgress, template.Statuses[1].Id);

        var updated = await PatchAsync(member, project, new { name = "Nowa", taskStatusTemplateId = template.Id });

        Assert.Equal(template.Id, updated.TaskStatusTemplateId);
        Assert.Equal(template.Statuses[1].Id, (await LoadTaskAsync(task)).StatusOptionId);
    }

    [LocalDatabaseFact]
    public async Task ProjectWithoutTemplate_JsonHasNullTaskStatusTemplateId()
    {
        var (client, user, space) = await CreateUserAsync();
        var project = await factory.CreateProjectAsync(user.Id, spaceId: space.Id);

        var json = await client.GetStringAsync($"/spaces/{space.Id}/projects");

        using var document = JsonDocument.Parse(json);
        var item = document.RootElement.EnumerateArray().Single(element => element.GetProperty("id").GetGuid() == project.Id);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("taskStatusTemplateId").ValueKind);
    }

    private async Task<(HttpClient Client, User User, Space Space)> CreateUserAsync()
    {
        var user = await factory.CreateUserAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        return (factory.CreateUserClient(user.Id), user, space);
    }

    private async Task<Guid> CreateTaskAsync(Guid userId, Guid projectId, TaskStatus status, Guid? optionId, bool deleted = false)
    {
        var id = Guid.NewGuid();
        await factory.WithDbAsync(async db =>
        {
            db.Tasks.Add(new TaskItem
            {
                Id = id,
                UserId = userId,
                ProjectId = projectId,
                Content = "Zadanie",
                Status = status,
                IsCompleted = status == TaskStatus.Completed,
                StatusOptionId = optionId,
                CreatedAt = DateTimeOffset.UtcNow,
                DeletedAt = deleted ? DateTimeOffset.UtcNow : null
            });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private Task<TaskItem> LoadTaskAsync(Guid id) =>
        factory.WithDbAsync(db => db.Tasks.IgnoreQueryFilters().AsNoTracking().FirstAsync(task => task.Id == id));

    private static async Task<TaskStatusTemplateResponse> CreateTemplateAsync(HttpClient client, string name, (string Name, string Category)[] statuses)
    {
        var response = await client.PostAsJsonAsync("/task-status-templates", new
        {
            name,
            statuses = statuses.Select(status => new { name = status.Name, color = "#3b82f6", category = status.Category })
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TaskStatusTemplateResponse>(MindflowApiFactory.Json))!;
    }

    private static async Task<Project> ReadProjectAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<Project>(MindflowApiFactory.Json))!;
    }

    private static async Task<Project> PatchAsync(HttpClient client, Project project, object body) =>
        await ReadProjectAsync(await client.PatchAsJsonAsync($"/spaces/{project.SpaceId}/projects/{project.Id}", body));
}

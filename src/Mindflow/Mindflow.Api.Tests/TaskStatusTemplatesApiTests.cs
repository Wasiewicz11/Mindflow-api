using System.Net;
using System.Net.Http.Json;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Tests;

public class TaskStatusTemplatesApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    private const string Url = "/task-status-templates";

    private static readonly (string Name, string Color, string Category)[] Standard =
    [
        ("Szkic", "#3B82F6", "NotStarted"),
        ("Review", "#f59e0b", "InProgress"),
        ("Gotowy", "#22c55e", "Completed")
    ];

    [LocalDatabaseFact]
    public async Task Create_ReturnsTemplateWithOrderedStatuses()
    {
        var (client, _) = await CreateClientAsync();

        var created = await CreateTemplateAsync(client, "  Posty  ", Standard);
        var list = await GetTemplatesAsync(client);

        Assert.Equal("Posty", created.Name);
        Assert.True(created.IsOwn);
        Assert.Equal(["Szkic", "Review", "Gotowy"], created.Statuses.Select(status => status.Name));
        Assert.Equal("#3b82f6", created.Statuses[0].Color);
        Assert.Equal([TaskStatus.NotStarted, TaskStatus.InProgress, TaskStatus.Completed], created.Statuses.Select(status => status.Category));
        Assert.Equal(created.Statuses.Select(status => status.Id), Assert.Single(list).Statuses.Select(status => status.Id));
    }

    [LocalDatabaseFact]
    public async Task Create_MissingCategory_Returns400()
    {
        var (client, _) = await CreateClientAsync();

        var response = await client.PostAsJsonAsync(Url, Body("Posty", Standard.Take(2).ToArray()));
        var noCategory = await client.PostAsJsonAsync(Url, new { name = "Posty", statuses = new[] { new { name = "A", color = "#3b82f6" } } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("kategori", await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, noCategory.StatusCode);
    }

    [LocalDatabaseFact]
    public async Task Create_DuplicateNameIgnoringCase_Returns400()
    {
        var (client, _) = await CreateClientAsync();

        var response = await client.PostAsJsonAsync(Url, Body("Posty", [.. Standard, ("szkic", "#111111", "Completed")]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [LocalDatabaseFact]
    public async Task Create_ThirteenStatuses_Returns400()
    {
        var (client, _) = await CreateClientAsync();
        var statuses = Enumerable.Range(1, 13).Select(index => ($"S{index}", "#3b82f6", Standard[index % 3].Category)).ToArray();

        var response = await client.PostAsJsonAsync(Url, Body("Posty", statuses));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [LocalDatabaseFact]
    public async Task Create_BadColor_Returns400()
    {
        var (client, _) = await CreateClientAsync();

        var response = await client.PostAsJsonAsync(Url, Body("Posty", [("Szkic", "blue", "NotStarted"), Standard[1], Standard[2]]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [LocalDatabaseFact]
    public async Task Update_RemovedOption_TasksGetFirstOptionOfTheirCategory()
    {
        var (client, user) = await CreateClientAsync();
        var template = await CreateTemplateAsync(client, "Posty",
            [("Szkic", "#3b82f6", "NotStarted"), ("Pisanie", "#f59e0b", "InProgress"), ("Review", "#f59e0b", "InProgress"), ("Gotowy", "#22c55e", "Completed")]);
        var trashed = await CreateTaskAsync(user.Id, template.Statuses[2], TaskStatus.InProgress, deleted: true);
        var live = await CreateTaskAsync(user.Id, template.Statuses[2], TaskStatus.InProgress);

        await PutTemplateAsync(client, template.Id, new
        {
            name = "Posty",
            statuses = new object[]
            {
                new { id = template.Statuses[0].Id, name = "Szkic", color = "#3b82f6", category = "NotStarted" },
                new { id = template.Statuses[1].Id, name = "Pisanie", color = "#f59e0b", category = "InProgress" },
                new { id = template.Statuses[3].Id, name = "Gotowy", color = "#22c55e", category = "Completed" }
            }
        });

        Assert.Equal(template.Statuses[1].Id, (await LoadTaskAsync(live)).StatusOptionId);
        var reloadedTrashed = await LoadTaskAsync(trashed);
        Assert.Equal(template.Statuses[1].Id, reloadedTrashed.StatusOptionId);
        Assert.Equal(TaskStatus.InProgress, reloadedTrashed.Status);
    }

    [LocalDatabaseFact]
    public async Task Update_RemovedOption_FallsBackToNewOptionInSamePut()
    {
        var (client, user) = await CreateClientAsync();
        var template = await CreateTemplateAsync(client, "Posty", Standard);
        var task = await CreateTaskAsync(user.Id, template.Statuses[1], TaskStatus.InProgress);

        var updated = await PutTemplateAsync(client, template.Id, new
        {
            name = "Posty",
            statuses = new object[]
            {
                new { id = template.Statuses[0].Id, name = "Szkic", color = "#3b82f6", category = "NotStarted" },
                new { name = "Review 2", color = "#f59e0b", category = "InProgress" },
                new { id = template.Statuses[2].Id, name = "Gotowy", color = "#22c55e", category = "Completed" }
            }
        });

        var reloaded = await LoadTaskAsync(task);
        Assert.Equal(updated.Statuses[1].Id, reloaded.StatusOptionId);
        Assert.NotEqual(template.Statuses[1].Id, reloaded.StatusOptionId);
        Assert.Equal(TaskStatus.InProgress, reloaded.Status);
    }

    [LocalDatabaseFact]
    public async Task Update_ChangedCategory_MovesTasksStatusAndIsCompleted()
    {
        var (client, user) = await CreateClientAsync();
        var template = await CreateTemplateAsync(client, "Posty", Standard);
        var task = await CreateTaskAsync(user.Id, template.Statuses[1], TaskStatus.InProgress);

        await PutTemplateAsync(client, template.Id, new
        {
            name = "Posty",
            statuses = new object[]
            {
                new { id = template.Statuses[0].Id, name = "Szkic", color = "#3b82f6", category = "NotStarted" },
                new { id = template.Statuses[1].Id, name = "Review", color = "#f59e0b", category = "Completed" },
                new { id = template.Statuses[2].Id, name = "Gotowy", color = "#22c55e", category = "InProgress" },
                new { name = "Archiwum", color = "#71717a", category = "Completed" }
            }
        });

        var reloaded = await LoadTaskAsync(task);
        Assert.Equal(template.Statuses[1].Id, reloaded.StatusOptionId);
        Assert.Equal(TaskStatus.Completed, reloaded.Status);
        Assert.True(reloaded.IsCompleted);
    }

    [LocalDatabaseFact]
    public async Task Update_UnknownOptionId_Returns400()
    {
        var (client, _) = await CreateClientAsync();
        var template = await CreateTemplateAsync(client, "Posty", Standard);

        var response = await client.PutAsJsonAsync($"{Url}/{template.Id}", new
        {
            name = "Posty",
            statuses = new object[]
            {
                new { id = Guid.NewGuid(), name = "Szkic", color = "#3b82f6", category = "NotStarted" },
                new { name = "Review", color = "#f59e0b", category = "InProgress" },
                new { name = "Gotowy", color = "#22c55e", category = "Completed" }
            }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [LocalDatabaseFact]
    public async Task Delete_ProjectsBackToStandard_TasksLoseOption()
    {
        var (client, user) = await CreateClientAsync();
        var template = await CreateTemplateAsync(client, "Posty", Standard);
        var project = await factory.CreateProjectAsync(user.Id);
        await factory.WithDbAsync(async db =>
        {
            var tracked = await db.Projects.FirstAsync(item => item.Id == project.Id);
            tracked.TaskStatusTemplateId = template.Id;
            await db.SaveChangesAsync();
        });
        var live = await CreateTaskAsync(user.Id, template.Statuses[1], TaskStatus.InProgress, project.Id);
        var trashed = await CreateTaskAsync(user.Id, template.Statuses[2], TaskStatus.Completed, project.Id, deleted: true);

        var delete = await client.DeleteAsync($"{Url}/{template.Id}");

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Empty(await GetTemplatesAsync(client));
        var reloadedProject = await factory.WithDbAsync(db => db.Projects.AsNoTracking().FirstAsync(item => item.Id == project.Id));
        Assert.Null(reloadedProject.TaskStatusTemplateId);
        var reloadedLive = await LoadTaskAsync(live);
        var reloadedTrashed = await LoadTaskAsync(trashed);
        Assert.Null(reloadedLive.StatusOptionId);
        Assert.Equal(TaskStatus.InProgress, reloadedLive.Status);
        Assert.Null(reloadedTrashed.StatusOptionId);
        Assert.Equal(TaskStatus.Completed, reloadedTrashed.Status);
    }

    [LocalDatabaseFact]
    public async Task ForeignTemplate_IsReadOnly()
    {
        var (owner, ownerUser) = await CreateClientAsync();
        var (member, memberUser) = await CreateClientAsync();
        var space = await factory.CreateSpaceAsync(ownerUser.Id);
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
        var template = await CreateTemplateAsync(owner, "Posty", Standard);
        var project = await factory.CreateProjectAsync(ownerUser.Id, spaceId: space.Id);
        await factory.WithDbAsync(async db =>
        {
            var tracked = await db.Projects.FirstAsync(item => item.Id == project.Id);
            tracked.TaskStatusTemplateId = template.Id;
            await db.SaveChangesAsync();
        });

        var seen = Assert.Single(await GetTemplatesAsync(member));
        var put = await member.PutAsJsonAsync($"{Url}/{template.Id}", Body("Przejęty", Standard));
        var delete = await member.DeleteAsync($"{Url}/{template.Id}");

        Assert.Equal((template.Id, false), (seen.Id, seen.IsOwn));
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal("Posty", Assert.Single(await GetTemplatesAsync(owner)).Name);
    }

    [LocalDatabaseFact]
    public async Task Get_ReturnsOwnByNameThenForeign()
    {
        var (owner, ownerUser) = await CreateClientAsync();
        var (member, memberUser) = await CreateClientAsync();
        var space = await factory.CreateSpaceAsync(ownerUser.Id);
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
        var foreign = await CreateTemplateAsync(owner, "Aaa obcy", Standard);
        var project = await factory.CreateProjectAsync(ownerUser.Id, spaceId: space.Id);
        await factory.WithDbAsync(async db =>
        {
            var tracked = await db.Projects.FirstAsync(item => item.Id == project.Id);
            tracked.TaskStatusTemplateId = foreign.Id;
            await db.SaveChangesAsync();
        });
        await CreateTemplateAsync(member, "Zzz własny", Standard);
        await CreateTemplateAsync(member, "Bbb własny", Standard);

        var list = await GetTemplatesAsync(member);

        Assert.Equal(["Bbb własny", "Zzz własny", "Aaa obcy"], list.Select(item => item.Name));
        Assert.Equal([true, true, false], list.Select(item => item.IsOwn));
    }

    private async Task<(HttpClient Client, User User)> CreateClientAsync()
    {
        var user = await factory.CreateUserAsync();
        return (factory.CreateUserClient(user.Id), user);
    }

    private async Task<Guid> CreateTaskAsync(Guid userId, TaskStatusOptionResponse option, TaskStatus status, Guid? projectId = null, bool deleted = false)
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
                StatusOptionId = option.Id,
                CreatedAt = DateTimeOffset.UtcNow,
                DeletedAt = deleted ? DateTimeOffset.UtcNow : null
            });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private Task<TaskItem> LoadTaskAsync(Guid id) =>
        factory.WithDbAsync(db => db.Tasks.IgnoreQueryFilters().AsNoTracking().FirstAsync(task => task.Id == id));

    private static object Body(string name, (string Name, string Color, string Category)[] statuses) =>
        new { name, statuses = statuses.Select(status => new { name = status.Name, color = status.Color, category = status.Category }) };

    private static async Task<TaskStatusTemplateResponse> CreateTemplateAsync(HttpClient client, string name, (string Name, string Color, string Category)[] statuses) =>
        await ReadAsync<TaskStatusTemplateResponse>(await client.PostAsJsonAsync(Url, Body(name, statuses)));

    private static async Task<TaskStatusTemplateResponse> PutTemplateAsync(HttpClient client, Guid id, object body) =>
        await ReadAsync<TaskStatusTemplateResponse>(await client.PutAsJsonAsync($"{Url}/{id}", body));

    private static async Task<List<TaskStatusTemplateResponse>> GetTemplatesAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<TaskStatusTemplateResponse>>(Url, MindflowApiFactory.Json))!;

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(MindflowApiFactory.Json))!;
    }
}

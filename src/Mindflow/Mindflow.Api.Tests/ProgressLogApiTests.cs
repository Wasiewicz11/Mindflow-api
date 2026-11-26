using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests;

public class ProgressLogApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    [LocalDatabaseFact]
    public async Task Adds_project_entries_and_lists_them_newest_first()
    {
        var (client, user) = await CreateClientAsync();
        var project = await factory.CreateProjectAsync(user.Id);

        var response = await client.PostAsJsonAsync($"/projects/{project.Id}/log", new { content = "  Szkielet API gotowy  " });
        await AddAsync(client, $"/projects/{project.Id}/log", "Stanęło na testach");
        var log = await GetLogAsync(client, $"/projects/{project.Id}/log");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(
            ["id", "kind", "projectId", "taskId", "taskContent", "content", "statusName", "statusColor", "authorId", "authorName", "createdAt", "updatedAt"],
            json.RootElement.EnumerateObject().Select(property => property.Name));
        Assert.Equal("Note", json.RootElement.GetProperty("kind").GetString());
        var created = (await response.Content.ReadFromJsonAsync<ProgressEntryResponse>(MindflowApiFactory.Json))!;
        Assert.Equal(ProgressEntryKind.Note, created.Kind);
        Assert.Equal("Szkielet API gotowy", created.Content);
        Assert.Equal(project.Id, created.ProjectId);
        Assert.Null(created.TaskId);
        Assert.Null(created.TaskContent);
        Assert.Null(created.StatusName);
        Assert.Null(created.StatusColor);
        Assert.Equal(user.Id, created.AuthorId);
        Assert.Equal(user.FirstName, created.AuthorName);
        Assert.Equal(["Stanęło na testach", "Szkielet API gotowy"], log.Select(entry => entry.Content));
    }

    [LocalDatabaseFact]
    public async Task Task_entry_shows_on_the_project_timeline_with_the_task_title()
    {
        var (client, user) = await CreateClientAsync();
        var project = await factory.CreateProjectAsync(user.Id);
        var task = await CreateTaskAsync(client, "Endpointy dziennika", project.Id);

        await AddAsync(client, $"/projects/{project.Id}/log", "Wpis projektu");
        var taskEntry = await AddAsync(client, $"/tasks/{task.Id}/log", "Wpis zadania");
        var timeline = await GetLogAsync(client, $"/projects/{project.Id}/log");
        var taskLog = await GetLogAsync(client, $"/tasks/{task.Id}/log");

        Assert.Equal(task.Id, taskEntry.TaskId);
        Assert.Null(taskEntry.ProjectId);
        Assert.Equal("Endpointy dziennika", taskEntry.TaskContent);
        Assert.Equal(["Wpis zadania", "Wpis projektu"], timeline.Select(entry => entry.Content));
        Assert.Equal("Endpointy dziennika", timeline[0].TaskContent);
        Assert.Equal([taskEntry.Id], taskLog.Select(entry => entry.Id));
    }

    [LocalDatabaseFact]
    public async Task Moving_a_task_moves_its_entries_to_the_new_project()
    {
        var (client, user) = await CreateClientAsync();
        var from = await factory.CreateProjectAsync(user.Id, "Stary");
        var to = await factory.CreateProjectAsync(user.Id, "Nowy");
        var task = await CreateTaskAsync(client, "Wędrujące zadanie", from.Id);
        var entry = await AddAsync(client, $"/tasks/{task.Id}/log", "Postęp");

        var moved = await client.PutAsJsonAsync($"/tasks/{task.Id}", new { projectId = to.Id });
        moved.EnsureSuccessStatusCode();

        Assert.Empty(await GetLogAsync(client, $"/projects/{from.Id}/log"));
        Assert.Equal([entry.Id], (await GetLogAsync(client, $"/projects/{to.Id}/log")).Select(e => e.Id));
    }

    [LocalDatabaseFact]
    public async Task Space_member_reads_and_adds_but_changes_only_own_entries()
    {
        var (owner, ownerUser) = await CreateClientAsync();
        var (member, memberUser) = await CreateClientAsync();
        var space = await factory.CreateSpaceAsync(ownerUser.Id);
        var project = await factory.CreateProjectAsync(ownerUser.Id, "Wspólny", space.Id);
        var task = await CreateTaskAsync(owner, "Wspólne zadanie", project.Id);
        await AddMemberAsync(space.Id, memberUser.Id);
        var ownerEntry = await AddAsync(owner, $"/projects/{project.Id}/log", "Wpis właściciela");
        var ownerTaskEntry = await AddAsync(owner, $"/tasks/{task.Id}/log", "Wpis właściciela w zadaniu");

        var memberEntry = await AddAsync(member, $"/projects/{project.Id}/log", "Wpis członka");
        var timeline = await GetLogAsync(member, $"/projects/{project.Id}/log");
        var foreignPut = await member.PutAsJsonAsync($"/projects/{project.Id}/log/{ownerEntry.Id}", new { content = "Cudze" });
        var foreignDelete = await member.DeleteAsync($"/projects/{project.Id}/log/{ownerEntry.Id}");
        var foreignTaskPut = await member.PutAsJsonAsync($"/tasks/{task.Id}/log/{ownerTaskEntry.Id}", new { content = "Cudze" });
        var foreignTaskDelete = await member.DeleteAsync($"/tasks/{task.Id}/log/{ownerTaskEntry.Id}");
        var ownPut = await member.PutAsJsonAsync($"/projects/{project.Id}/log/{memberEntry.Id}", new { content = "Poprawiony wpis" });
        var ownDelete = await owner.DeleteAsync($"/tasks/{task.Id}/log/{ownerTaskEntry.Id}");

        Assert.Equal(memberUser.Id, memberEntry.AuthorId);
        Assert.Equal(3, timeline.Count);
        Assert.Equal(HttpStatusCode.Forbidden, foreignPut.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreignDelete.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreignTaskPut.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreignTaskDelete.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ownPut.StatusCode);
        var updated = (await ownPut.Content.ReadFromJsonAsync<ProgressEntryResponse>(MindflowApiFactory.Json))!;
        Assert.Equal("Poprawiony wpis", updated.Content);
        Assert.True(updated.UpdatedAt > updated.CreatedAt);
        Assert.Equal(HttpStatusCode.NoContent, ownDelete.StatusCode);
        Assert.Equal(
            ["Poprawiony wpis", "Wpis właściciela"],
            (await GetLogAsync(owner, $"/projects/{project.Id}/log")).Select(entry => entry.Content));

        await RemoveMembersAsync(space.Id);
    }

    [LocalDatabaseFact]
    public async Task Project_route_reaches_entries_of_tasks_in_the_project()
    {
        var (client, user) = await CreateClientAsync();
        var project = await factory.CreateProjectAsync(user.Id);
        var other = await factory.CreateProjectAsync(user.Id, "Inny");
        var task = await CreateTaskAsync(client, "Zadanie", project.Id);
        var entry = await AddAsync(client, $"/tasks/{task.Id}/log", "Z zadania");

        var viaOtherProject = await client.PutAsJsonAsync($"/projects/{other.Id}/log/{entry.Id}", new { content = "Nie tu" });
        var viaProject = await client.PutAsJsonAsync($"/projects/{project.Id}/log/{entry.Id}", new { content = "Poprawka" });

        Assert.Equal(HttpStatusCode.NotFound, viaOtherProject.StatusCode);
        Assert.Equal(HttpStatusCode.OK, viaProject.StatusCode);
        Assert.Equal("Poprawka", (await GetLogAsync(client, $"/tasks/{task.Id}/log")).Single().Content);
    }

    [LocalDatabaseFact]
    public async Task Log_is_not_found_without_access()
    {
        var (owner, ownerUser) = await CreateClientAsync();
        var (stranger, _) = await CreateClientAsync();
        var project = await factory.CreateProjectAsync(ownerUser.Id);
        var task = await CreateTaskAsync(owner, "Prywatne zadanie", project.Id);
        var entry = await AddAsync(owner, $"/projects/{project.Id}/log", "Prywatny wpis");

        var responses = new[]
        {
            await stranger.GetAsync($"/projects/{project.Id}/log"),
            await stranger.PostAsJsonAsync($"/projects/{project.Id}/log", new { content = "Hej" }),
            await stranger.PutAsJsonAsync($"/projects/{project.Id}/log/{entry.Id}", new { content = "Hej" }),
            await stranger.DeleteAsync($"/projects/{project.Id}/log/{entry.Id}"),
            await stranger.GetAsync($"/tasks/{task.Id}/log"),
            await stranger.PostAsJsonAsync($"/tasks/{task.Id}/log", new { content = "Hej" }),
            await owner.GetAsync($"/projects/{Guid.NewGuid()}/log"),
            await owner.PutAsJsonAsync($"/projects/{project.Id}/log/{Guid.NewGuid()}", new { content = "Hej" })
        };

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));
        Assert.Equal(1, await factory.WithDbAsync(db => db.ProgressEntries.CountAsync(e => e.ProjectId == project.Id)));
    }

    [LocalDatabaseFact]
    public async Task Rejects_blank_and_too_long_content()
    {
        var (client, user) = await CreateClientAsync();
        var project = await factory.CreateProjectAsync(user.Id);
        var entry = await AddAsync(client, $"/projects/{project.Id}/log", "Poprawny wpis");
        var url = $"/projects/{project.Id}/log";

        var responses = new[]
        {
            await client.PostAsJsonAsync(url, new { content = "  \n\t " }),
            await client.PostAsJsonAsync(url, new { }),
            await client.PostAsJsonAsync(url, new { content = new string('a', 10001) }),
            await client.PutAsJsonAsync($"{url}/{entry.Id}", new { content = " " })
        };
        var longest = await client.PostAsJsonAsync(url, new { content = new string('a', 10000) });

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));
        Assert.Equal(HttpStatusCode.Created, longest.StatusCode);
        Assert.Equal("Poprawny wpis", (await GetLogAsync(client, url)).Last().Content);
    }

    [LocalDatabaseFact]
    public async Task Entries_of_a_trashed_task_return_with_the_task()
    {
        var (client, user) = await CreateClientAsync();
        var project = await factory.CreateProjectAsync(user.Id);
        var task = await CreateTaskAsync(client, "Zadanie do kosza", project.Id);
        await AddAsync(client, $"/projects/{project.Id}/log", "Wpis projektu");
        await AddAsync(client, $"/tasks/{task.Id}/log", "Wpis zadania");

        (await client.DeleteAsync($"/tasks/{task.Id}")).EnsureSuccessStatusCode();
        var whileTrashed = await GetLogAsync(client, $"/projects/{project.Id}/log");
        var taskLogWhileTrashed = await client.GetAsync($"/tasks/{task.Id}/log");
        (await client.PostAsync($"/tasks/{task.Id}/restore", null)).EnsureSuccessStatusCode();
        var restored = await GetLogAsync(client, $"/projects/{project.Id}/log");

        Assert.Equal(["Wpis projektu"], whileTrashed.Select(entry => entry.Content));
        Assert.Equal(HttpStatusCode.NotFound, taskLogWhileTrashed.StatusCode);
        Assert.Equal(["Wpis zadania", "Wpis projektu"], restored.Select(entry => entry.Content));
    }

    private async Task<(HttpClient Client, User User)> CreateClientAsync()
    {
        var user = await factory.CreateUserAsync();
        return (factory.CreateUserClient(user.Id), user);
    }

    private Task AddMemberAsync(Guid spaceId, Guid userId) =>
        factory.WithDbAsync(async db =>
        {
            db.SpaceMembers.Add(new SpaceMember
            {
                Id = Guid.NewGuid(),
                SpaceId = spaceId,
                UserId = userId,
                Role = SpaceRole.Member,
                JoinedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        });

    private Task RemoveMembersAsync(Guid spaceId) =>
        factory.WithDbAsync(db => db.SpaceMembers.Where(member => member.SpaceId == spaceId).ExecuteDeleteAsync());

    private static async Task<TaskDetailResponse> CreateTaskAsync(HttpClient client, string content, Guid projectId)
    {
        var response = await client.PostAsJsonAsync("/tasks", new { content, projectId });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json))!;
    }

    private static async Task<ProgressEntryResponse> AddAsync(HttpClient client, string url, string content)
    {
        var response = await client.PostAsJsonAsync(url, new { content });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProgressEntryResponse>(MindflowApiFactory.Json))!;
    }

    private static async Task<List<ProgressEntryResponse>> GetLogAsync(HttpClient client, string url) =>
        (await client.GetFromJsonAsync<List<ProgressEntryResponse>>(url, MindflowApiFactory.Json))!;
}

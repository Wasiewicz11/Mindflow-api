using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests;

public class ProjectSummaryApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    [LocalDatabaseFact]
    public async Task Summary_lists_every_project_with_its_logged_time_and_newest_note()
    {
        var (owner, ownerUser) = await CreateClientAsync();
        var (member, memberUser) = await CreateClientAsync();
        var space = await factory.CreateSpaceAsync(ownerUser.Id);
        var api = await factory.CreateProjectAsync(ownerUser.Id, "API", space.Id);
        var web = await factory.CreateProjectAsync(ownerUser.Id, "Web", space.Id);
        var silent = await factory.CreateProjectAsync(ownerUser.Id, "Cichy", space.Id);
        var elsewhere = await factory.CreateProjectAsync(ownerUser.Id, "Gdzie indziej");
        var apiTask = await CreateTaskAsync(owner, "Endpoint", api.Id);
        var webTask = await CreateTaskAsync(owner, "Makieta", web.Id);
        var elsewhereTask = await CreateTaskAsync(owner, "Obok", elsewhere.Id);
        await AddMemberAsync(space.Id, memberUser.Id);
        await LogTaskTimeAsync(owner, apiTask.Id, 90);
        await LogStandaloneTimeAsync(member, api.Id, 30);
        await LogTaskTimeAsync(owner, webTask.Id, 45);
        await LogTaskTimeAsync(owner, elsewhereTask.Id, 600);
        await AddNoteAsync(owner, $"/projects/{api.Id}/log", "API: szkielet");
        var apiLatest = await AddNoteAsync(member, $"/tasks/{apiTask.Id}/log", "API: endpoint gotowy");
        await AddNoteAsync(owner, $"/tasks/{webTask.Id}/log", "Web: makieta");
        var webLatest = await AddNoteAsync(owner, $"/projects/{web.Id}/log", "Web: stanęło na stylach");
        await AddNoteAsync(owner, $"/projects/{elsewhere.Id}/log", "Inna przestrzeń");
        await AddStatusEntryAsync(web.Id, ownerUser.Id);

        var response = await member.GetAsync($"/spaces/{space.Id}/projects/summary");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(["projectId", "loggedMinutes", "latestEntry"], json.RootElement[0].EnumerateObject().Select(property => property.Name));
        var summary = (await response.Content.ReadFromJsonAsync<List<ProjectSummaryResponse>>(MindflowApiFactory.Json))!;
        Assert.Equal([api.Id, web.Id, silent.Id], summary.Select(project => project.ProjectId));
        Assert.Equal([120, 45, 0], summary.Select(project => project.LoggedMinutes));
        Assert.Equal(apiLatest.Id, summary[0].LatestEntry!.Id);
        Assert.Equal("Endpoint", summary[0].LatestEntry!.TaskContent);
        Assert.Equal(memberUser.Id, summary[0].LatestEntry!.AuthorId);
        Assert.Equal(webLatest.Id, summary[1].LatestEntry!.Id);
        Assert.Equal(ProgressEntryKind.Note, summary[1].LatestEntry!.Kind);
        Assert.Null(summary[2].LatestEntry);

        await RemoveMembersAsync(space.Id);
    }

    [LocalDatabaseFact]
    public async Task Summary_leaves_out_time_and_notes_of_trashed_tasks_until_they_return()
    {
        var (client, user) = await CreateClientAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        var mixed = await factory.CreateProjectAsync(user.Id, "Mieszany", space.Id);
        var onlyTask = await factory.CreateProjectAsync(user.Id, "Tylko zadanie", space.Id);
        var mixedTask = await CreateTaskAsync(client, "Do kosza", mixed.Id);
        var onlyTaskTask = await CreateTaskAsync(client, "Też do kosza", onlyTask.Id);
        await LogTaskTimeAsync(client, mixedTask.Id, 60);
        await LogStandaloneTimeAsync(client, mixed.Id, 15);
        await LogTaskTimeAsync(client, onlyTaskTask.Id, 20);
        var projectNote = await AddNoteAsync(client, $"/projects/{mixed.Id}/log", "Wpis projektu");
        var taskNote = await AddNoteAsync(client, $"/tasks/{mixedTask.Id}/log", "Wpis zadania");
        await AddNoteAsync(client, $"/tasks/{onlyTaskTask.Id}/log", "Jedyny wpis");

        (await client.DeleteAsync($"/tasks/{mixedTask.Id}")).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/tasks/{onlyTaskTask.Id}")).EnsureSuccessStatusCode();
        var trashed = await GetSummaryAsync(client, space.Id);
        (await client.PostAsync($"/tasks/{mixedTask.Id}/restore", null)).EnsureSuccessStatusCode();
        var restored = await GetSummaryAsync(client, space.Id);

        Assert.Equal([15, 0], trashed.Select(project => project.LoggedMinutes));
        Assert.Equal(projectNote.Id, trashed[0].LatestEntry!.Id);
        Assert.Null(trashed[1].LatestEntry);
        Assert.Equal(75, restored[0].LoggedMinutes);
        Assert.Equal(taskNote.Id, restored[0].LatestEntry!.Id);
    }

    [LocalDatabaseFact]
    public async Task Summary_is_forbidden_outside_the_space()
    {
        var (owner, ownerUser) = await CreateClientAsync();
        var (stranger, _) = await CreateClientAsync();
        var space = await factory.CreateSpaceAsync(ownerUser.Id);
        var emptySpace = await factory.CreateSpaceAsync(ownerUser.Id, "Pusta");
        var project = await factory.CreateProjectAsync(ownerUser.Id, "Prywatny", space.Id);
        await AddNoteAsync(owner, $"/projects/{project.Id}/log", "Prywatny wpis");

        var foreign = await stranger.GetAsync($"/spaces/{space.Id}/projects/summary");
        var unknown = await owner.GetAsync($"/spaces/{Guid.NewGuid()}/projects/summary");

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, unknown.StatusCode);
        Assert.Empty(await GetSummaryAsync(owner, emptySpace.Id));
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

    private Task AddStatusEntryAsync(Guid projectId, Guid userId) =>
        factory.WithDbAsync(async db =>
        {
            var at = DateTimeOffset.UtcNow.AddMinutes(1);
            db.ProgressEntries.Add(new ProgressEntry
            {
                Id = Guid.NewGuid(),
                ProjectId = projectId,
                Kind = ProgressEntryKind.Status,
                UserId = userId,
                CreatedAt = at,
                UpdatedAt = at
            });
            await db.SaveChangesAsync();
        });

    private static async Task<TaskDetailResponse> CreateTaskAsync(HttpClient client, string content, Guid projectId)
    {
        var response = await client.PostAsJsonAsync("/tasks", new { content, projectId });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TaskDetailResponse>(MindflowApiFactory.Json))!;
    }

    private static async Task LogTaskTimeAsync(HttpClient client, Guid taskId, int durationMinutes) =>
        (await client.PostAsJsonAsync($"/tasks/{taskId}/time-entries", new { durationMinutes })).EnsureSuccessStatusCode();

    private static async Task LogStandaloneTimeAsync(HttpClient client, Guid projectId, int durationMinutes) =>
        (await client.PostAsJsonAsync("/time-entries", new { content = "Spotkanie", projectId, durationMinutes })).EnsureSuccessStatusCode();

    private static async Task<ProgressEntryResponse> AddNoteAsync(HttpClient client, string url, string content)
    {
        var response = await client.PostAsJsonAsync(url, new { content });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProgressEntryResponse>(MindflowApiFactory.Json))!;
    }

    private static async Task<List<ProjectSummaryResponse>> GetSummaryAsync(HttpClient client, Guid spaceId) =>
        (await client.GetFromJsonAsync<List<ProjectSummaryResponse>>($"/spaces/{spaceId}/projects/summary", MindflowApiFactory.Json))!;
}

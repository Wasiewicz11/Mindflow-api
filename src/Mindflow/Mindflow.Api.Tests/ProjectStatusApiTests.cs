using System.Net;
using System.Net.Http.Json;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests;

public class ProjectStatusApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    [LocalDatabaseFact]
    public async Task Status_change_is_saved_and_logged_once_per_change()
    {
        var (client, user, project) = await CreateProjectAsync();

        var initial = await GetProjectAsync(client, project);
        var active = await PatchAsync(client, project, new { status = "Active" });
        var renamed = await PatchAsync(client, project, new { name = "Nowa nazwa", status = "Active" });
        var onHold = await PatchAsync(client, project, new { status = "OnHold" });
        var listed = await GetProjectAsync(client, project);
        var log = await GetLogAsync(client, project.Id);

        Assert.Null(initial.Status);
        Assert.Equal(ProjectStatus.Active, active.Status);
        Assert.Equal("Nowa nazwa", renamed.Name);
        Assert.Equal(ProjectStatus.Active, renamed.Status);
        Assert.Equal(ProjectStatus.OnHold, onHold.Status);
        Assert.Equal(ProjectStatus.OnHold, listed.Status);
        Assert.All(log, entry =>
        {
            Assert.Equal(ProgressEntryKind.Status, entry.Kind);
            Assert.Equal(project.Id, entry.ProjectId);
            Assert.Equal(user.Id, entry.AuthorId);
            Assert.Equal("", entry.Content);
        });
        Assert.Equal([ProjectStatus.OnHold, ProjectStatus.Active], log.Select(entry => entry.Status));
    }

    [LocalDatabaseFact]
    public async Task Clear_status_removes_it_and_logs_the_change()
    {
        var (client, _, project) = await CreateProjectAsync();
        await PatchAsync(client, project, new { status = "Done" });

        var cleared = await PatchAsync(client, project, new { status = "Active", clearStatus = true });
        await PatchAsync(client, project, new { clearStatus = true });
        var log = await GetLogAsync(client, project.Id);

        Assert.Null(cleared.Status);
        Assert.Null((await GetProjectAsync(client, project)).Status);
        Assert.Equal(2, log.Count);
        Assert.Equal(ProgressEntryKind.Status, log[0].Kind);
        Assert.Null(log[0].Status);
        Assert.Equal(ProjectStatus.Done, log[1].Status);
    }

    [LocalDatabaseFact]
    public async Task Status_entries_cannot_be_edited_but_the_author_can_delete_them()
    {
        var (client, _, project) = await CreateProjectAsync();
        await PatchAsync(client, project, new { status = "Active" });
        var entry = (await GetLogAsync(client, project.Id)).Single();

        var put = await client.PutAsJsonAsync($"/projects/{project.Id}/log/{entry.Id}", new { content = "Zmiana" });
        var delete = await client.DeleteAsync($"/projects/{project.Id}/log/{entry.Id}");

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Empty(await GetLogAsync(client, project.Id));
        Assert.Equal(ProjectStatus.Active, (await GetProjectAsync(client, project)).Status);
    }

    [LocalDatabaseFact]
    public async Task Unknown_status_is_rejected()
    {
        var (client, _, project) = await CreateProjectAsync();

        var response = await client.PatchAsJsonAsync($"/spaces/{project.SpaceId}/projects/{project.Id}", new { status = "Paused" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await GetLogAsync(client, project.Id));
    }

    private async Task<(HttpClient Client, User User, Project Project)> CreateProjectAsync()
    {
        var user = await factory.CreateUserAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        var project = await factory.CreateProjectAsync(user.Id, "Dziennik", space.Id);
        return (factory.CreateUserClient(user.Id), user, project);
    }

    private static async Task<Project> PatchAsync(HttpClient client, Project project, object body)
    {
        var response = await client.PatchAsJsonAsync($"/spaces/{project.SpaceId}/projects/{project.Id}", body);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Project>(MindflowApiFactory.Json))!;
    }

    private static async Task<Project> GetProjectAsync(HttpClient client, Project project)
    {
        var projects = await client.GetFromJsonAsync<List<Project>>($"/spaces/{project.SpaceId}/projects", MindflowApiFactory.Json);
        return projects!.Single(item => item.Id == project.Id);
    }

    private static async Task<List<ProgressEntryResponse>> GetLogAsync(HttpClient client, Guid projectId) =>
        (await client.GetFromJsonAsync<List<ProgressEntryResponse>>($"/projects/{projectId}/log", MindflowApiFactory.Json))!;
}

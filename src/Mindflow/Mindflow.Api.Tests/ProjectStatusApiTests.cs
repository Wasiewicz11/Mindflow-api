using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests;

public class ProjectStatusApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    [LocalDatabaseFact]
    public async Task New_project_gets_the_default_template_without_a_status()
    {
        var user = await factory.CreateUserAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        using var client = factory.CreateUserClient(user.Id);

        var responses = await Task.WhenAll(Enumerable.Range(1, 4).Select(index =>
            client.PostAsJsonAsync($"/spaces/{space.Id}/projects", new { name = $"Projekt {index}", color = "#3b82f6" })));
        var body = await responses[0].Content.ReadAsStringAsync();
        var projects = await Task.WhenAll(responses.Select(ReadProjectAsync));
        var templates = await factory.WithDbAsync(db => db.ProjectStatusTemplates
            .Include(template => template.Statuses)
            .Where(template => template.UserId == user.Id)
            .ToListAsync());

        var template = Assert.Single(templates);
        Assert.True(template.IsDefault);
        Assert.Equal("Domyślny", template.Name);
        Assert.Equal(
            [("W toku", "#3b82f6"), ("Wstrzymany", "#f59e0b"), ("Zakończony", "#22c55e")],
            template.Statuses.OrderBy(status => status.SortOrder).Select(status => (status.Name, status.Color)));
        Assert.All(projects, project =>
        {
            Assert.Equal(template.Id, project.StatusTemplateId);
            Assert.Null(project.StatusId);
        });
        using var json = JsonDocument.Parse(body);
        Assert.True(json.RootElement.TryGetProperty("statusTemplateId", out _));
        Assert.True(json.RootElement.TryGetProperty("statusId", out _));
        Assert.False(json.RootElement.TryGetProperty("status", out _));
    }

    [LocalDatabaseFact]
    public async Task Status_change_is_saved_and_logged_with_a_snapshot_once_per_change()
    {
        var (client, user, project) = await CreateProjectAsync();
        var statuses = await StatusesAsync(project.StatusTemplateId);

        var initial = await GetProjectAsync(client, project);
        var active = await PatchAsync(client, project, new { statusId = statuses["W toku"].Id });
        var renamed = await PatchAsync(client, project, new { name = "Nowa nazwa", statusId = statuses["W toku"].Id });
        var onHold = await PatchAsync(client, project, new { statusId = statuses["Wstrzymany"].Id });
        var listed = await GetProjectAsync(client, project);
        var log = await GetLogAsync(client, project.Id);

        Assert.Null(initial.StatusId);
        Assert.Equal(statuses["W toku"].Id, active.StatusId);
        Assert.Equal("Nowa nazwa", renamed.Name);
        Assert.Equal(statuses["W toku"].Id, renamed.StatusId);
        Assert.Equal(statuses["Wstrzymany"].Id, onHold.StatusId);
        Assert.Equal(statuses["Wstrzymany"].Id, listed.StatusId);
        Assert.Equal(project.StatusTemplateId, listed.StatusTemplateId);
        Assert.All(log, entry =>
        {
            Assert.Equal(ProgressEntryKind.Status, entry.Kind);
            Assert.Equal(project.Id, entry.ProjectId);
            Assert.Equal(user.Id, entry.AuthorId);
            Assert.Equal("", entry.Content);
        });
        Assert.Equal(
            [("Wstrzymany", "#f59e0b"), ("W toku", "#3b82f6")],
            log.Select(entry => (entry.StatusName, entry.StatusColor)));
    }

    [LocalDatabaseFact]
    public async Task Clear_status_removes_it_and_logs_the_change()
    {
        var (client, _, project) = await CreateProjectAsync();
        var statuses = await StatusesAsync(project.StatusTemplateId);
        await PatchAsync(client, project, new { statusId = statuses["Zakończony"].Id });

        var cleared = await PatchAsync(client, project, new { statusId = statuses["W toku"].Id, clearStatus = true });
        await PatchAsync(client, project, new { clearStatus = true });
        var log = await GetLogAsync(client, project.Id);

        Assert.Null(cleared.StatusId);
        Assert.Null((await GetProjectAsync(client, project)).StatusId);
        Assert.Equal(2, log.Count);
        Assert.Equal(ProgressEntryKind.Status, log[0].Kind);
        Assert.Null(log[0].StatusName);
        Assert.Null(log[0].StatusColor);
        Assert.Equal("Zakończony", log[1].StatusName);
    }

    [LocalDatabaseFact]
    public async Task Status_entries_cannot_be_edited_but_the_author_can_delete_them()
    {
        var (client, _, project) = await CreateProjectAsync();
        var statuses = await StatusesAsync(project.StatusTemplateId);
        await PatchAsync(client, project, new { statusId = statuses["W toku"].Id });
        var entry = (await GetLogAsync(client, project.Id)).Single();

        var put = await client.PutAsJsonAsync($"/projects/{project.Id}/log/{entry.Id}", new { content = "Zmiana" });
        var delete = await client.DeleteAsync($"/projects/{project.Id}/log/{entry.Id}");

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Empty(await GetLogAsync(client, project.Id));
        Assert.Equal(statuses["W toku"].Id, (await GetProjectAsync(client, project)).StatusId);
    }

    [LocalDatabaseFact]
    public async Task Status_or_template_outside_the_project_is_rejected()
    {
        var (client, _, project) = await CreateProjectAsync();
        var stranger = await factory.CreateUserAsync();
        var strangerProject = await factory.CreateProjectAsync(stranger.Id);
        var strangerStatus = (await StatusesAsync(strangerProject.StatusTemplateId))["W toku"];
        var url = $"/spaces/{project.SpaceId}/projects/{project.Id}";

        var responses = new[]
        {
            await client.PatchAsJsonAsync(url, new { statusId = strangerStatus.Id }),
            await client.PatchAsJsonAsync(url, new { statusId = Guid.NewGuid() }),
            await client.PatchAsJsonAsync(url, new { statusTemplateId = strangerProject.StatusTemplateId }),
            await client.PatchAsJsonAsync(url, new { statusTemplateId = Guid.NewGuid() }),
            await client.PostAsJsonAsync($"/spaces/{project.SpaceId}/projects", new { name = "Cudzy", statusTemplateId = strangerProject.StatusTemplateId })
        };

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));
        var current = await GetProjectAsync(client, project);
        Assert.Equal(project.StatusTemplateId, current.StatusTemplateId);
        Assert.Null(current.StatusId);
        Assert.Empty(await GetLogAsync(client, project.Id));
    }

    private async Task<(HttpClient Client, User User, Project Project)> CreateProjectAsync()
    {
        var user = await factory.CreateUserAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        var project = await factory.CreateProjectAsync(user.Id, "Dziennik", space.Id);
        return (factory.CreateUserClient(user.Id), user, project);
    }

    private Task<Dictionary<string, ProjectStatusOption>> StatusesAsync(Guid templateId) =>
        factory.WithDbAsync(db => db.ProjectStatusOptions
            .Where(status => status.TemplateId == templateId)
            .ToDictionaryAsync(status => status.Name));

    private static async Task<Project> ReadProjectAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Project>(MindflowApiFactory.Json))!;
    }

    private static async Task<Project> PatchAsync(HttpClient client, Project project, object body) =>
        await ReadProjectAsync(await client.PatchAsJsonAsync($"/spaces/{project.SpaceId}/projects/{project.Id}", body));

    private static async Task<Project> GetProjectAsync(HttpClient client, Project project)
    {
        var projects = await client.GetFromJsonAsync<List<Project>>($"/spaces/{project.SpaceId}/projects", MindflowApiFactory.Json);
        return projects!.Single(item => item.Id == project.Id);
    }

    private static async Task<List<ProgressEntryResponse>> GetLogAsync(HttpClient client, Guid projectId) =>
        (await client.GetFromJsonAsync<List<ProgressEntryResponse>>($"/projects/{projectId}/log", MindflowApiFactory.Json))!;
}

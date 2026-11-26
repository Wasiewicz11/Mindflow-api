using System.Net;
using System.Net.Http.Json;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Tests.Infrastructure;

namespace Mindflow.Api.Tests;

public class ProjectStatusTemplatesApiTests(MindflowApiFactory factory) : IClassFixture<MindflowApiFactory>
{
    private const string Url = "/project-status-templates";

    [LocalDatabaseFact]
    public async Task Default_template_is_created_on_first_read()
    {
        var (client, _) = await CreateClientAsync();

        var first = await GetTemplatesAsync(client);
        var second = await GetTemplatesAsync(client);

        var template = Assert.Single(first);
        Assert.Equal("Domyślny", template.Name);
        Assert.True(template.IsDefault);
        Assert.True(template.IsOwn);
        Assert.Equal(
            [("W toku", "#3b82f6"), ("Wstrzymany", "#f59e0b"), ("Zakończony", "#22c55e")],
            template.Statuses.Select(status => (status.Name, status.Color)));
        Assert.Equal(template.Id, Assert.Single(second).Id);
    }

    [LocalDatabaseFact]
    public async Task Templates_are_created_updated_and_listed_with_the_default_first()
    {
        var (client, _) = await CreateClientAsync();

        var zebra = await CreateTemplateAsync(client, "Zebra", ("Start", "#3b82f6"));
        var created = await CreateTemplateAsync(client, "  Klient  ", ("Oferta", "#3B82F6"), ("Realizacja", "#f59e0b"), ("Odbiór", "#22c55e"));
        var updated = await PutTemplateAsync(client, created.Id, new
        {
            name = "Klient B2B",
            statuses = new object[]
            {
                new { id = created.Statuses[1].Id, name = "W realizacji", color = "#14B8A6" },
                new { id = created.Statuses[0].Id, name = "Oferta", color = "#3b82f6" },
                new { name = "Zamknięty", color = "#71717a" }
            }
        });
        var list = await GetTemplatesAsync(client);

        Assert.Equal("Klient", created.Name);
        Assert.False(created.IsDefault);
        Assert.True(created.IsOwn);
        Assert.Equal("#3b82f6", created.Statuses[0].Color);
        Assert.Equal("Klient B2B", updated.Name);
        Assert.Equal(["W realizacji", "Oferta", "Zamknięty"], updated.Statuses.Select(status => status.Name));
        Assert.Equal([created.Statuses[1].Id, created.Statuses[0].Id], updated.Statuses.Take(2).Select(status => status.Id));
        Assert.Equal("#14b8a6", updated.Statuses[0].Color);
        Assert.Equal(["Domyślny", "Klient B2B", "Zebra"], list.Select(template => template.Name));
        Assert.Equal(updated.Statuses.Select(status => status.Id), list[1].Statuses.Select(status => status.Id));
        Assert.Equal(zebra.Id, list[2].Id);
    }

    [LocalDatabaseFact]
    public async Task Invalid_templates_are_rejected()
    {
        var (client, _) = await CreateClientAsync();
        var template = await CreateTemplateAsync(client, "Klient", ("Oferta", "#3b82f6"));
        var status = new { name = "Oferta", color = "#3b82f6" };

        var invalid = new object[]
        {
            new { name = " ", statuses = new[] { status } },
            new { name = new string('a', 41), statuses = new[] { status } },
            new { name = "Klient" },
            new { name = "Klient", statuses = new[] { new { name = "", color = "#3b82f6" } } },
            new { name = "Klient", statuses = new[] { new { name = new string('s', 41), color = "#3b82f6" } } },
            new { name = "Klient", statuses = new[] { new { name = "Oferta", color = "blue" } } },
            new { name = "Klient", statuses = new[] { new { name = "Oferta", color = "#3b82f" } } },
            new { name = "Klient", statuses = new[] { status, new { name = " oferta ", color = "#22c55e" } } },
            new { name = "Klient", statuses = Enumerable.Range(1, 13).Select(index => new { name = $"S{index}", color = "#3b82f6" }) }
        };
        var responses = new List<HttpResponseMessage>();
        foreach (var body in invalid)
        {
            responses.Add(await client.PostAsJsonAsync(Url, body));
            responses.Add(await client.PutAsJsonAsync($"{Url}/{template.Id}", body));
        }
        responses.Add(await client.PutAsJsonAsync($"{Url}/{template.Id}", new { name = "Klient", statuses = new[] { new { id = Guid.NewGuid(), name = "Oferta", color = "#3b82f6" } } }));
        responses.Add(await client.PutAsJsonAsync($"{Url}/{template.Id}", new
        {
            name = "Klient",
            statuses = new[]
            {
                new { id = template.Statuses[0].Id, name = "Oferta", color = "#3b82f6" },
                new { id = template.Statuses[0].Id, name = "Druga", color = "#3b82f6" }
            }
        }));
        var longest = await client.PostAsJsonAsync(Url, new
        {
            name = new string('a', 40),
            statuses = Enumerable.Range(1, 12).Select(index => new { name = $"{index}".PadLeft(40, 's'), color = "#3b82f6" })
        });
        var empty = await client.PostAsJsonAsync(Url, new { name = "Pusty", statuses = Array.Empty<object>() });

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));
        Assert.Equal(HttpStatusCode.OK, longest.StatusCode);
        Assert.Equal(HttpStatusCode.OK, empty.StatusCode);
        var unchanged = (await GetTemplatesAsync(client)).Single(item => item.Id == template.Id);
        Assert.Equal(template.Statuses.Select(item => item.Id), unchanged.Statuses.Select(item => item.Id));
    }

    [LocalDatabaseFact]
    public async Task Only_the_owner_can_change_a_template()
    {
        var (owner, _) = await CreateClientAsync();
        var (stranger, _) = await CreateClientAsync();
        var template = await CreateTemplateAsync(owner, "Klient", ("Oferta", "#3b82f6"));
        var body = new { name = "Przejęty", statuses = Array.Empty<object>() };

        var responses = new[]
        {
            await stranger.PutAsJsonAsync($"{Url}/{template.Id}", body),
            await stranger.PostAsync($"{Url}/{template.Id}/default", null),
            await stranger.DeleteAsync($"{Url}/{template.Id}"),
            await owner.PutAsJsonAsync($"{Url}/{Guid.NewGuid()}", body),
            await owner.PostAsync($"{Url}/{Guid.NewGuid()}/default", null),
            await owner.DeleteAsync($"{Url}/{Guid.NewGuid()}")
        };

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));
        Assert.Equal("Klient", (await GetTemplatesAsync(owner)).Single(item => item.Id == template.Id).Name);
        Assert.DoesNotContain(await GetTemplatesAsync(stranger), item => item.Id == template.Id);
    }

    [LocalDatabaseFact]
    public async Task Default_template_cannot_be_deleted_until_another_one_becomes_default()
    {
        var (client, _) = await CreateClientAsync();
        var original = Assert.Single(await GetTemplatesAsync(client));
        var other = await CreateTemplateAsync(client, "Klient", ("Oferta", "#3b82f6"));

        var deleteDefault = await client.DeleteAsync($"{Url}/{original.Id}");
        var setDefault = await client.PostAsync($"{Url}/{other.Id}/default", null);
        var setAgain = await client.PostAsync($"{Url}/{other.Id}/default", null);
        var afterSwitch = await GetTemplatesAsync(client);
        var deleteOld = await client.DeleteAsync($"{Url}/{original.Id}");
        var afterDelete = await GetTemplatesAsync(client);

        Assert.Equal(HttpStatusCode.Conflict, deleteDefault.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, setDefault.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, setAgain.StatusCode);
        Assert.Equal([(other.Id, true), (original.Id, false)], afterSwitch.Select(item => (item.Id, item.IsDefault)));
        Assert.Equal(HttpStatusCode.NoContent, deleteOld.StatusCode);
        Assert.Equal([other.Id], afterDelete.Select(item => item.Id));
    }

    [LocalDatabaseFact]
    public async Task Deleting_a_template_moves_its_projects_to_the_default_and_logs_cleared_statuses()
    {
        var (client, user) = await CreateClientAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        var template = await CreateTemplateAsync(client, "Klient", ("Oferta", "#3b82f6"), ("Odbiór", "#22c55e"));
        var withStatus = await CreateProjectAsync(client, space.Id, "Ze statusem", template.Id);
        var withoutStatus = await CreateProjectAsync(client, space.Id, "Bez statusu", template.Id);
        await PatchAsync(client, withStatus, new { statusId = template.Statuses[0].Id });

        var delete = await client.DeleteAsync($"{Url}/{template.Id}");
        var defaultTemplate = Assert.Single(await GetTemplatesAsync(client));
        var projects = await GetProjectsAsync(client, space.Id);
        var log = await GetLogAsync(client, withStatus.Id);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.All(projects, project =>
        {
            Assert.Equal(defaultTemplate.Id, project.StatusTemplateId);
            Assert.Null(project.StatusId);
        });
        Assert.Equal([null, "Oferta"], log.Select(entry => entry.StatusName));
        Assert.Equal(ProgressEntryKind.Status, log[0].Kind);
        Assert.Empty(await GetLogAsync(client, withoutStatus.Id));
    }

    [LocalDatabaseFact]
    public async Task Removing_a_status_clears_it_on_projects_without_a_log_entry()
    {
        var (client, user) = await CreateClientAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        var template = await CreateTemplateAsync(client, "Klient", ("Oferta", "#3b82f6"), ("Realizacja", "#f59e0b"));
        var project = await CreateProjectAsync(client, space.Id, "Klient A", template.Id);
        await PatchAsync(client, project, new { statusId = template.Statuses[0].Id });

        var updated = await PutTemplateAsync(client, template.Id, new
        {
            name = "Klient",
            statuses = new[] { new { id = template.Statuses[1].Id, name = "Realizacja", color = "#f59e0b" } }
        });
        var current = Assert.Single(await GetProjectsAsync(client, space.Id));

        Assert.Equal([template.Statuses[1].Id], updated.Statuses.Select(status => status.Id));
        Assert.Equal(template.Id, current.StatusTemplateId);
        Assert.Null(current.StatusId);
        Assert.Equal(["Oferta"], (await GetLogAsync(client, project.Id)).Select(entry => entry.StatusName));
    }

    [LocalDatabaseFact]
    public async Task Changing_the_template_maps_the_status_by_name()
    {
        var (client, user) = await CreateClientAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        var defaultTemplate = Assert.Single(await GetTemplatesAsync(client));
        var template = await CreateTemplateAsync(client, "Klient", ("w toku", "#14b8a6"), ("Odbiór", "#22c55e"));
        var project = await CreateProjectAsync(client, space.Id, "Mapowanie", null);
        await PatchAsync(client, project, new { statusId = defaultTemplate.Statuses[0].Id });

        var mapped = await PatchAsync(client, project, new { statusTemplateId = template.Id });
        var back = await PatchAsync(client, project, new { statusTemplateId = defaultTemplate.Id });
        var picked = await PatchAsync(client, project, new { statusTemplateId = template.Id, statusId = template.Statuses[1].Id });
        var unmapped = await PatchAsync(client, project, new { statusTemplateId = defaultTemplate.Id });
        var log = await GetLogAsync(client, project.Id);

        Assert.Equal((template.Id, template.Statuses[0].Id), (mapped.StatusTemplateId, mapped.StatusId));
        Assert.Equal((defaultTemplate.Id, defaultTemplate.Statuses[0].Id), (back.StatusTemplateId, back.StatusId));
        Assert.Equal((template.Id, template.Statuses[1].Id), (picked.StatusTemplateId, picked.StatusId));
        Assert.Equal(defaultTemplate.Id, unmapped.StatusTemplateId);
        Assert.Null(unmapped.StatusId);
        Assert.Equal(
            [(null, null), ("Odbiór", "#22c55e"), ("W toku", "#3b82f6")],
            log.Select(entry => (entry.StatusName, entry.StatusColor)));
    }

    [LocalDatabaseFact]
    public async Task Member_of_a_shared_space_sees_and_uses_the_owner_template()
    {
        var (owner, ownerUser) = await CreateClientAsync();
        var (member, memberUser) = await CreateClientAsync();
        var (stranger, _) = await CreateClientAsync();
        var space = await factory.CreateSpaceAsync(ownerUser.Id);
        await AddMemberAsync(space.Id, memberUser.Id);
        var template = await CreateTemplateAsync(owner, "Klient", ("Oferta", "#3b82f6"));
        var project = await CreateProjectAsync(owner, space.Id, "Wspólny", template.Id);

        var memberTemplates = await GetTemplatesAsync(member);
        var patched = await PatchAsync(member, project, new { statusTemplateId = template.Id, statusId = template.Statuses[0].Id });
        var memberPut = await member.PutAsJsonAsync($"{Url}/{template.Id}", new { name = "Przejęty", statuses = Array.Empty<object>() });
        var memberProject = await member.PostAsJsonAsync($"/spaces/{space.Id}/projects", new { name = "Członka", statusTemplateId = template.Id });

        Assert.Equal(2, memberTemplates.Count);
        Assert.True(memberTemplates[0].IsOwn);
        var shared = memberTemplates[1];
        Assert.Equal((template.Id, false, false), (shared.Id, shared.IsDefault, shared.IsOwn));
        Assert.Equal(["Oferta"], shared.Statuses.Select(status => status.Name));
        Assert.Equal(template.Statuses[0].Id, patched.StatusId);
        Assert.Equal(HttpStatusCode.NotFound, memberPut.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, memberProject.StatusCode);
        Assert.DoesNotContain(await GetTemplatesAsync(stranger), item => item.Id == template.Id);
    }

    [LocalDatabaseFact]
    public async Task Status_entry_keeps_its_snapshot_after_the_status_is_renamed()
    {
        var (client, user) = await CreateClientAsync();
        var space = await factory.CreateSpaceAsync(user.Id);
        var template = await CreateTemplateAsync(client, "Klient", ("Oferta", "#3b82f6"));
        var project = await CreateProjectAsync(client, space.Id, "Snapshot", template.Id);
        await PatchAsync(client, project, new { statusId = template.Statuses[0].Id });

        await PutTemplateAsync(client, template.Id, new
        {
            name = "Klient",
            statuses = new[] { new { id = template.Statuses[0].Id, name = "Wycena", color = "#f59e0b" } }
        });
        var entry = Assert.Single(await GetLogAsync(client, project.Id));
        var current = Assert.Single(await GetProjectsAsync(client, space.Id));

        Assert.Equal(("Oferta", "#3b82f6"), (entry.StatusName, entry.StatusColor));
        Assert.Equal(template.Statuses[0].Id, current.StatusId);
        Assert.Equal("Wycena", (await GetTemplatesAsync(client)).Single(item => item.Id == template.Id).Statuses[0].Name);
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

    private static async Task<ProjectStatusTemplateResponse> CreateTemplateAsync(HttpClient client, string name, params (string Name, string Color)[] statuses)
    {
        var response = await client.PostAsJsonAsync(Url, new { name, statuses = statuses.Select(status => new { name = status.Name, color = status.Color }) });
        return await ReadAsync<ProjectStatusTemplateResponse>(response);
    }

    private static async Task<ProjectStatusTemplateResponse> PutTemplateAsync(HttpClient client, Guid id, object body) =>
        await ReadAsync<ProjectStatusTemplateResponse>(await client.PutAsJsonAsync($"{Url}/{id}", body));

    private static async Task<List<ProjectStatusTemplateResponse>> GetTemplatesAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<List<ProjectStatusTemplateResponse>>(Url, MindflowApiFactory.Json))!;

    private static async Task<Project> CreateProjectAsync(HttpClient client, Guid spaceId, string name, Guid? statusTemplateId) =>
        await ReadAsync<Project>(await client.PostAsJsonAsync($"/spaces/{spaceId}/projects", new { name, statusTemplateId }));

    private static async Task<Project> PatchAsync(HttpClient client, Project project, object body) =>
        await ReadAsync<Project>(await client.PatchAsJsonAsync($"/spaces/{project.SpaceId}/projects/{project.Id}", body));

    private static async Task<List<Project>> GetProjectsAsync(HttpClient client, Guid spaceId) =>
        (await client.GetFromJsonAsync<List<Project>>($"/spaces/{spaceId}/projects", MindflowApiFactory.Json))!;

    private static async Task<List<ProgressEntryResponse>> GetLogAsync(HttpClient client, Guid projectId) =>
        (await client.GetFromJsonAsync<List<ProgressEntryResponse>>($"/projects/{projectId}/log", MindflowApiFactory.Json))!;

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(MindflowApiFactory.Json))!;
    }
}

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Ai.Dictation;

namespace Mindflow.Api.Tests.Infrastructure;

public class AgentApiFactory : AiApiFactory
{
    public FakeDictationEngine Engine { get; } = new();

    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>(base.Settings)
    {
        ["Ai:Dictation:DailyLimit"] = "50"
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IDictationEngine>();
            services.AddSingleton<IDictationEngine>(Engine);
        });
    }

    public async Task<User> CreateAgentUserAsync(bool agentEnabled = true)
    {
        var user = await CreateUserAsync();
        await WithDbAsync(async db =>
        {
            db.UserAiSettings.Add(new UserAiSettings
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                Provider = AiProvider.Gemini,
                AgentEnabled = agentEnabled,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        });
        return user;
    }

    public Task<AiAgentRun> GetRunAsync(Guid runId) =>
        WithDbAsync(db => db.AiAgentRuns.AsNoTracking().SingleAsync(r => r.Id == runId));
}

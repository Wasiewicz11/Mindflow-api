using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Mindflow.Api.Data;
using Mindflow.Api.Exceptions;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Repositories;
using Mindflow.Api.Services.Ai.Dictation;
using Mindflow.Api.Services.Ai.Providers;

namespace Mindflow.Api.Services.Ai.Agent;

public class AgentService(
    MindflowDbContext db,
    IUserAiSettingsRepository settingsRepository,
    IAiCredentialResolver resolver,
    IEnumerable<IDictationEngine> engines,
    IDictationQuota quota,
    AgentContextBuilder contextBuilder,
    ICurrentUserService currentUser,
    IOptions<AiOptions> options,
    ILogger<AgentService> logger) : IAgentService
{
    public const int MaxActions = 30;
    public const int MaxCommand = 5000;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly DictationOptions _options = options.Value.Dictation;

    public async Task<AgentPlanResponse> PlanAsync(DictationInput input, Guid? previousRunId, CancellationToken ct = default)
    {
        var userId = await EnsureEnabledAsync(ct);
        Validate(input);
        var previous = previousRunId is Guid id ? await FindAsync(userId, id, ct) : null;

        var resolved = (await resolver.ResolveAsync(userId, ct)).FirstOrDefault()
            ?? throw new ServiceUnavailableException("AI nie jest skonfigurowane. Dodaj klucz w Ustawieniach → AI.");
        var reservation = await quota.ReserveAsync(userId, resolved, ct);
        var credentials = reservation.Credentials;
        var engine = engines.FirstOrDefault(e => e.Provider == credentials.Provider)
            ?? throw new ServiceUnavailableException("Ten dostawca AI nie obsługuje agenta.");

        var context = await contextBuilder.BuildAsync(userId, ct);
        var prompts = new AgentPrompts(context, previous is null ? null : new AgentPreviousCommand(previous.Command, previous.Summary));
        var started = Stopwatch.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

        DictationEngineResult result;
        try
        {
            result = await engine.RunAsync(credentials, input, new DictationContext(context.Today, context.Now, context.Zone.Id, []), prompts, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw AiProviderErrors.Timeout();
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Agent call to {Provider} failed with {Error}.", credentials.Provider, ex.StatusCode);
            throw new AiProviderException("Nie udało się połączyć z dostawcą AI.", StatusCodes.Status502BadGateway);
        }

        var draft = AgentPlanParser.Parse(result.Json, context, MaxActions);
        var transcript = input.IsAudio ? (result.Transcript ?? draft.Transcript).Trim() : DictationInputRules.CleanText(input.Text);
        var run = new AiAgentRun
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            CreatedAt = DateTimeOffset.UtcNow,
            Status = AiAgentRunStatus.Proposed,
            InputKind = input.IsAudio ? AiAgentInputKind.Audio : AiAgentInputKind.Text,
            Command = Clip(transcript, MaxCommand),
            Summary = Clip(draft.Summary, 2000),
            Provider = credentials.Provider,
            Model = Clip(result.Model, 100),
            PlanJson = JsonSerializer.Serialize(new AgentPlan(draft.Actions, context.RefMap()), Json),
            PreviousRunId = previous?.Id
        };
        db.AiAgentRuns.Add(run);
        if (previous is { Status: AiAgentRunStatus.Proposed }) previous.Status = AiAgentRunStatus.Discarded;
        await db.SaveChangesAsync(ct);

        logger.LogInformation(
            "Agent plan via {Provider}/{Model} ({Source}, lite: {Lite}): {Actions} actions, {Warnings} warnings, {Tasks} tasks and {Projects} projects in context, {ElapsedMs} ms.",
            credentials.Provider, result.Model, credentials.Source, reservation.Lite, draft.Actions.Count, draft.Warnings.Count,
            context.Tasks.Count, context.Projects.Count, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);

        return new AgentPlanResponse(
            run.Id,
            transcript,
            draft.Summary,
            draft.Actions.Select(a => new AgentActionResponse(a.Id, a.Kind, a.Title, a.TaskId, a.ProjectId, a.DependsOn, a.Changes)).ToList(),
            draft.Warnings,
            credentials.Provider,
            result.Model,
            AiSettingsService.SourceName(credentials.Source),
            reservation.Usage,
            reservation.Lite);
    }

    public async Task DiscardAsync(Guid runId, CancellationToken ct = default)
    {
        var userId = await EnsureEnabledAsync(ct);
        var run = await FindAsync(userId, runId, ct);
        if (run.Status != AiAgentRunStatus.Proposed) return;

        run.Status = AiAgentRunStatus.Discarded;
        await db.SaveChangesAsync(ct);
    }

    private async Task<Guid> EnsureEnabledAsync(CancellationToken ct)
    {
        var userId = await currentUser.GetCurrentUserIdAsync();
        var settings = await settingsRepository.GetByUserIdAsync(userId, ct);
        return settings?.AgentEnabled == true
            ? userId
            : throw new ForbiddenException("Agent AI jest wyłączony. Włącz go w Ustawieniach → AI.");
    }

    private async Task<AiAgentRun> FindAsync(Guid userId, Guid runId, CancellationToken ct) =>
        await db.AiAgentRuns.FirstOrDefaultAsync(r => r.Id == runId && r.UserId == userId, ct)
        ?? throw new NotFoundException("Nie znaleziono polecenia agenta.");

    private void Validate(DictationInput input)
    {
        if (input.IsAudio)
        {
            DictationInputRules.Validate(input, _options);
            return;
        }

        var text = DictationInputRules.CleanText(input.Text);
        if (text.Length == 0)
            throw new BadRequestException("Napisz albo nagraj polecenie.");
        if (text.Length > MaxCommand)
            throw new BadRequestException($"Polecenie może mieć najwyżej {MaxCommand} znaków.");
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
}

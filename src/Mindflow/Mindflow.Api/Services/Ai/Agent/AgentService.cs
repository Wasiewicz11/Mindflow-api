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
    AgentPlanExecutor executor,
    ICurrentUserService currentUser,
    IOptions<AiOptions> options,
    ILogger<AgentService> logger) : IAgentService
{
    public const int MaxActions = 30;
    public const int MaxCommand = 5000;
    public const int MaxConversations = 100;
    private const int MaxConversationRuns = 500;
    private static readonly TimeSpan ProposalLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan UndoWindow = TimeSpan.FromHours(24);
    private static readonly TimeSpan ConversationWindow = TimeSpan.FromDays(90);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly DictationOptions _options = options.Value.Dictation;

    public async Task<AgentPlanResponse> PlanAsync(DictationInput input, Guid? previousRunId, AgentMode mode, CancellationToken ct = default)
    {
        var userId = await EnsureEnabledAsync(ct);
        Validate(input);
        var previous = previousRunId is Guid id ? await FindAsync(userId, id, ct) : null;
        var history = previous is null ? null : await HistoryAsync(userId, previous, ct);

        var resolved = (await resolver.ResolveAsync(userId, ct)).FirstOrDefault()
            ?? throw new ServiceUnavailableException("AI nie jest skonfigurowane. Dodaj klucz w Ustawieniach → AI.");
        var reservation = await quota.ReserveAsync(userId, resolved, ct);
        var credentials = reservation.Credentials;
        var engine = engines.FirstOrDefault(e => e.Provider == credentials.Provider)
            ?? throw new ServiceUnavailableException("Ten dostawca AI nie obsługuje agenta.");

        var analysis = mode == AgentMode.Analysis;
        var context = await contextBuilder.BuildAsync(userId, ct, allOverdue: analysis);
        var prompts = new AgentPrompts(context, history, mode);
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
            throw new AiProviderException("AI nie odpowiedziało na czas. Spróbuj jeszcze raz.", StatusCodes.Status504GatewayTimeout, retryable: true);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Agent call to {Provider} failed with {Error}.", credentials.Provider, ex.StatusCode);
            throw new AiProviderException("Nie udało się połączyć z dostawcą AI.", StatusCodes.Status502BadGateway);
        }

        var draft = AgentPlanParser.Parse(result.Json, context, analysis ? AgentPrompts.MaxAnalysisActions : MaxActions, mode);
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
            PlanJson = JsonSerializer.Serialize(new AgentPlan(draft.Actions, context.RefMap(), draft.Warnings, draft.Report), Json),
            PreviousRunId = previous?.Id
        };
        db.AiAgentRuns.Add(run);
        if (previous is { Status: AiAgentRunStatus.Proposed }) previous.Status = AiAgentRunStatus.Discarded;
        await db.SaveChangesAsync(ct);

        logger.LogInformation(
            "Agent {Mode} via {Provider}/{Model} ({Source}, lite: {Lite}): {Actions} actions, {Findings} findings, {Warnings} warnings, {Tasks} tasks and {Projects} projects in context, {ElapsedMs} ms.",
            mode, credentials.Provider, result.Model, credentials.Source, reservation.Lite, draft.Actions.Count, draft.Report?.Items.Count ?? 0, draft.Warnings.Count,
            context.Tasks.Count, context.Projects.Count, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);

        return new AgentPlanResponse(
            run.Id,
            transcript,
            draft.Summary,
            draft.Actions.Select(ToResponse).ToList(),
            draft.Warnings,
            credentials.Provider,
            result.Model,
            AiSettingsService.SourceName(credentials.Source),
            reservation.Usage,
            reservation.Lite,
            draft.Report);
    }

    public async Task DiscardAsync(Guid runId, CancellationToken ct = default)
    {
        var userId = await EnsureEnabledAsync(ct);
        var run = await FindAsync(userId, runId, ct);
        if (run.Status != AiAgentRunStatus.Proposed) return;

        run.Status = AiAgentRunStatus.Discarded;
        await db.SaveChangesAsync(ct);
    }

    public async Task<AgentApplyResponse> ApplyAsync(Guid runId, AgentApplyRequest request, CancellationToken ct = default)
    {
        var userId = await EnsureEnabledAsync(ct);
        var run = await FindAsync(userId, runId, ct);
        if (request.ActionIds.Count == 0)
            throw new BadRequestException("Zaznacz co najmniej jedną zmianę.");

        var now = DateTimeOffset.UtcNow;
        var claimed = run.CreatedAt >= now - ProposalLifetime && await db.AiAgentRuns
            .Where(r => r.Id == run.Id && r.Status == AiAgentRunStatus.Proposed)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, AiAgentRunStatus.Applied)
                .SetProperty(r => r.AppliedAt, now), ct) == 1;
        if (!claimed)
            throw new ConflictException("Propozycja wygasła, wyślij polecenie jeszcze raz");

        var plan = JsonSerializer.Deserialize<AgentPlan>(run.PlanJson, Json)!;
        var results = await executor.ApplyAsync(plan, request.ActionIds.ToHashSet(), CancellationToken.None);
        await SaveResultsAsync(run.Id, new AgentRunResults(results));
        LogResults("applied", results);

        return new AgentApplyResponse(run.Id, results, results.Any(r => r.Status == AgentActionResultStatus.Applied));
    }

    public async Task<AgentUndoResponse> UndoAsync(Guid runId, CancellationToken ct = default)
    {
        var userId = await EnsureEnabledAsync(ct);
        var run = await FindAsync(userId, runId, ct);

        var now = DateTimeOffset.UtcNow;
        var claimed = run.AppliedAt >= now - UndoWindow && run.ResultsJson is not null && await db.AiAgentRuns
            .Where(r => r.Id == run.Id && r.Status == AiAgentRunStatus.Applied)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, AiAgentRunStatus.Undone)
                .SetProperty(r => r.UndoneAt, now), ct) == 1;
        if (!claimed)
            throw new ConflictException("Tych zmian nie można już cofnąć.");

        var plan = JsonSerializer.Deserialize<AgentPlan>(run.PlanJson, Json)!;
        var stored = JsonSerializer.Deserialize<AgentRunResults>(run.ResultsJson!, Json)!;
        var results = await executor.UndoAsync(plan, stored.Applied, CancellationToken.None);
        await SaveResultsAsync(run.Id, stored with { Undone = results });
        LogResults("undone", results);

        return new AgentUndoResponse(results);
    }

    public async Task<IReadOnlyList<AgentConversationResponse>> ListConversationsAsync(int limit, CancellationToken ct = default)
    {
        var userId = await EnsureEnabledAsync(ct);
        if (limit is < 1 or > MaxConversations)
            throw new BadRequestException($"Limit musi być od 1 do {MaxConversations}.");

        return AgentConversations.Group(await RecentRunsAsync(userId, ct))
            .Select(conversation => AgentConversations.Summarize(conversation.Key, conversation))
            .OrderByDescending(conversation => conversation.UpdatedAt)
            .Take(limit)
            .ToList();
    }

    public async Task<AgentConversationDetailResponse> GetConversationAsync(Guid conversationId, CancellationToken ct = default)
    {
        var userId = await EnsureEnabledAsync(ct);
        var ids = await ConversationRunIdsAsync(userId, conversationId, ct);
        var runs = await db.AiAgentRuns.AsNoTracking()
            .Where(r => r.UserId == userId && ids.Contains(r.Id))
            .OrderBy(r => r.CreatedAt)
            .ToListAsync(ct);

        var now = DateTimeOffset.UtcNow;
        return new AgentConversationDetailResponse(conversationId, runs.Select(run => ToTurn(run, now)).ToList());
    }

    public async Task DeleteConversationAsync(Guid conversationId, CancellationToken ct = default)
    {
        var userId = await EnsureEnabledAsync(ct);
        var ids = await ConversationRunIdsAsync(userId, conversationId, ct);
        var deleted = await db.AiAgentRuns.Where(r => r.UserId == userId && ids.Contains(r.Id)).ExecuteDeleteAsync(ct);
        logger.LogInformation("Agent conversation deleted with {Runs} runs.", deleted);
    }

    private Task<List<AiAgentRun>> RecentRunsAsync(Guid userId, CancellationToken ct)
    {
        var since = DateTimeOffset.UtcNow - ConversationWindow;
        return db.AiAgentRuns.AsNoTracking()
            .Where(r => r.UserId == userId && r.CreatedAt >= since)
            .OrderByDescending(r => r.CreatedAt)
            .Take(MaxConversationRuns)
            .Select(r => new AiAgentRun
            {
                Id = r.Id,
                UserId = r.UserId,
                CreatedAt = r.CreatedAt,
                Status = r.Status,
                InputKind = r.InputKind,
                Command = r.Command,
                ResultsJson = r.ResultsJson,
                AppliedAt = r.AppliedAt,
                UndoneAt = r.UndoneAt,
                PreviousRunId = r.PreviousRunId
            })
            .ToListAsync(ct);
    }

    private async Task<List<Guid>> ConversationRunIdsAsync(Guid userId, Guid conversationId, CancellationToken ct)
    {
        var ids = AgentConversations.Group(await RecentRunsAsync(userId, ct))[conversationId].Select(r => r.Id).ToList();
        return ids.Count > 0 ? ids : throw new NotFoundException("Nie znaleziono rozmowy z agentem.");
    }

    private static AgentConversationTurnResponse ToTurn(AiAgentRun run, DateTimeOffset now)
    {
        var plan = JsonSerializer.Deserialize<AgentPlan>(run.PlanJson, Json)!;
        var results = run.ResultsJson is null ? null : JsonSerializer.Deserialize<AgentRunResults>(run.ResultsJson, Json);
        return new AgentConversationTurnResponse(
            run.Id,
            run.CreatedAt,
            run.Command,
            run.InputKind,
            run.Summary,
            run.Status,
            plan.Actions.Select(ToResponse).ToList(),
            plan.Warnings ?? [],
            results?.Applied,
            results?.Undone,
            run.Status == AiAgentRunStatus.Proposed && run.CreatedAt >= now - ProposalLifetime,
            run.Status == AiAgentRunStatus.Applied && run.AppliedAt >= now - UndoWindow
                && results?.Applied.Any(r => r.Status == AgentActionResultStatus.Applied) == true,
            plan.Report);
    }

    private static AgentActionResponse ToResponse(AgentAction action) =>
        new(action.Id, action.Kind, action.Title, action.TaskId, action.ProjectId, action.DependsOn, action.Changes);

    private async Task SaveResultsAsync(Guid runId, AgentRunResults results)
    {
        var json = JsonSerializer.Serialize(results, Json);
        await db.AiAgentRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.ResultsJson, json));
    }

    private void LogResults(string stage, IReadOnlyList<AgentActionResult> results) =>
        logger.LogInformation("Agent run {Stage}: {Applied} applied, {Skipped} skipped, {Failed} failed.",
            stage,
            results.Count(r => r.Status == AgentActionResultStatus.Applied),
            results.Count(r => r.Status == AgentActionResultStatus.Skipped),
            results.Count(r => r.Status == AgentActionResultStatus.Failed));

    private async Task<Guid> EnsureEnabledAsync(CancellationToken ct)
    {
        var userId = await currentUser.GetCurrentUserIdAsync();
        var settings = await settingsRepository.GetByUserIdAsync(userId, ct);
        return settings?.AgentEnabled == true
            ? userId
            : throw new ForbiddenException("Agent AI jest wyłączony. Włącz go w Ustawieniach → AI.");
    }

    private async Task<AgentHistory> HistoryAsync(Guid userId, AiAgentRun previous, CancellationToken ct)
    {
        var runs = new List<AiAgentRun> { previous };
        while (runs.Count < AgentHistory.MaxTurns
               && runs[^1].PreviousRunId is Guid earlierId
               && await db.AiAgentRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == earlierId && r.UserId == userId, ct) is { } earlier)
            runs.Add(earlier);

        runs.Reverse();
        return new AgentHistory(runs.Select(AgentConversations.Turn).ToList(), previous.Status == AiAgentRunStatus.Proposed);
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

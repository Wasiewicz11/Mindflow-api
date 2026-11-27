using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services.Ai.Dictation;

namespace Mindflow.Api.Services.Ai.Agent;

public interface IAgentService
{
    /// <summary>Asks the model for a proposal and stores it; nothing else in the database changes.</summary>
    Task<AgentPlanResponse> PlanAsync(DictationInput input, Guid? previousRunId, CancellationToken ct = default);
    Task DiscardAsync(Guid runId, CancellationToken ct = default);
    /// <summary>Runs the selected actions of a fresh proposal in plan order through the regular services.</summary>
    Task<AgentApplyResponse> ApplyAsync(Guid runId, AgentApplyRequest request, CancellationToken ct = default);
    Task<AgentUndoResponse> UndoAsync(Guid runId, CancellationToken ct = default);
}

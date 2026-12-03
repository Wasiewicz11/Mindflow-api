using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Ai.Dictation;

namespace Mindflow.Api.Services.Ai.Agent;

public interface IAgentService
{
    /// <summary>Asks the model for a proposal (and in analysis also a report) and stores it; nothing else in the database changes.</summary>
    Task<AgentPlanResponse> PlanAsync(DictationInput input, Guid? previousRunId, AgentMode mode, CancellationToken ct = default);
    Task DiscardAsync(Guid runId, CancellationToken ct = default);
    /// <summary>Runs the selected actions of a fresh proposal in plan order through the regular services.</summary>
    Task<AgentApplyResponse> ApplyAsync(Guid runId, AgentApplyRequest request, CancellationToken ct = default);
    Task<AgentUndoResponse> UndoAsync(Guid runId, CancellationToken ct = default);
    /// <summary>Conversations built from the user's recent runs, most recently active first.</summary>
    Task<IReadOnlyList<AgentConversationResponse>> ListConversationsAsync(int limit, CancellationToken ct = default);
    Task<AgentConversationDetailResponse> GetConversationAsync(Guid conversationId, CancellationToken ct = default);
    /// <summary>Deletes every run of the conversation, after which its changes can no longer be undone.</summary>
    Task DeleteConversationAsync(Guid conversationId, CancellationToken ct = default);
}

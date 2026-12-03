using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Ai.Agent;

namespace Mindflow.Api.Models.Dtos;

public record AgentPlanRequest([Required, MaxLength(5000)] string Text, Guid? PreviousRunId, AgentMode Mode = AgentMode.Plan);

public record AgentActionResponse(
    int Id,
    AgentActionKind Kind,
    string Title,
    Guid? TaskId,
    Guid? ProjectId,
    int? DependsOn,
    IReadOnlyList<AgentChange> Changes);

public record AgentPlanResponse(
    Guid RunId,
    string Transcript,
    string Summary,
    IReadOnlyList<AgentActionResponse> Actions,
    IReadOnlyList<string> Warnings,
    AiProvider Provider,
    string Model,
    string Source,
    AiUsageResponse Usage,
    bool Lite,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentReport? Report = null);

public record AgentApplyRequest([Required] IReadOnlyList<int> ActionIds);

public record AgentActionResult(
    int Id,
    AgentActionResultStatus Status,
    string? Message,
    Guid? TaskId,
    Guid? ProjectId,
    Guid? BlockId,
    Guid? EntryId);

public record AgentApplyResponse(Guid RunId, IReadOnlyList<AgentActionResult> Results, bool CanUndo);

public record AgentUndoResponse(IReadOnlyList<AgentActionResult> Results);

public record AgentConversationResponse(Guid Id, string Title, DateTimeOffset UpdatedAt, Guid LastRunId, int Turns, int AppliedChanges);

public record AgentConversationTurnResponse(
    Guid RunId,
    DateTimeOffset CreatedAt,
    string Command,
    AiAgentInputKind InputKind,
    string Summary,
    AiAgentRunStatus Status,
    IReadOnlyList<AgentActionResponse> Actions,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<AgentActionResult>? Results,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<AgentActionResult>? UndoResults,
    bool CanApply,
    bool CanUndo,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentReport? Report = null);

public record AgentConversationDetailResponse(Guid Id, IReadOnlyList<AgentConversationTurnResponse> Turns);

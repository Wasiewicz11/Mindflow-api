using System.ComponentModel.DataAnnotations;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Ai.Agent;

namespace Mindflow.Api.Models.Dtos;

public record AgentPlanRequest([Required, MaxLength(5000)] string Text, Guid? PreviousRunId);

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
    bool Lite);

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

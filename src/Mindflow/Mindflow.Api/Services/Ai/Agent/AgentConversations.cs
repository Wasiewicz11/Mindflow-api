using System.Text.Json;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Enums;

namespace Mindflow.Api.Services.Ai.Agent;

/// <summary>Reads agent runs as turns of a conversation.</summary>
public static class AgentConversations
{
    public static AgentTurn Turn(AiAgentRun run)
    {
        var proposed = JsonSerializer.Deserialize<AgentPlan>(run.PlanJson, AgentService.Json)?.Actions?.Count ?? 0;
        return new AgentTurn(run.Command, run.Summary, Outcome(run, proposed));
    }

    /// <summary>Actions of the run that were applied and are still in place.</summary>
    public static int AppliedChanges(AiAgentRun run)
    {
        if (run.ResultsJson is null) return 0;

        var results = JsonSerializer.Deserialize<AgentRunResults>(run.ResultsJson, AgentService.Json)!;
        var undone = (results.Undone ?? []).Where(r => r.Status == AgentActionResultStatus.Applied).Select(r => r.Id).ToHashSet();
        return results.Applied.Count(r => r.Status == AgentActionResultStatus.Applied && !undone.Contains(r.Id));
    }

    private static string Outcome(AiAgentRun run, int proposed) => proposed == 0
        ? "bez propozycji zmian"
        : run.Status switch
        {
            AiAgentRunStatus.Applied => $"zatwierdzono {AppliedChanges(run)} z {proposed} {(proposed == 1 ? "zmiany" : "zmian")}",
            AiAgentRunStatus.Discarded => "odrzucono",
            AiAgentRunStatus.Undone => "cofnięto",
            _ => "czeka na zatwierdzenie"
        };
}

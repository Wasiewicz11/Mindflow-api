using System.Text.Json;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;

namespace Mindflow.Api.Services.Ai.Agent;

/// <summary>Reads agent runs as turns of a conversation.</summary>
public static class AgentConversations
{
    public const int MaxTitle = 80;

    /// <summary>Groups runs chained by <c>PreviousRunId</c>; the key is the first run whose predecessor is not among them.</summary>
    public static ILookup<Guid, AiAgentRun> Group(IReadOnlyCollection<AiAgentRun> runs)
    {
        var byId = runs.ToDictionary(r => r.Id);
        var roots = new Dictionary<Guid, Guid>();

        Guid RootOf(AiAgentRun run)
        {
            if (roots.TryGetValue(run.Id, out var root)) return root;

            roots[run.Id] = run.Id;
            root = run.PreviousRunId is Guid previous && byId.TryGetValue(previous, out var parent) ? RootOf(parent) : run.Id;
            return roots[run.Id] = root;
        }

        return runs.ToLookup(RootOf);
    }

    public static AgentConversationResponse Summarize(Guid id, IEnumerable<AiAgentRun> conversation)
    {
        var runs = conversation.OrderBy(r => r.CreatedAt).ToList();
        return new AgentConversationResponse(
            id,
            Title(runs.First(r => r.Id == id)),
            runs.Max(LastActivity),
            runs[^1].Id,
            runs.Count,
            runs.Sum(AppliedChanges));
    }

    public static string Title(AiAgentRun first)
    {
        var text = string.Join(' ', first.Command.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0) return "Polecenie głosowe";
        if (text.Length <= MaxTitle) return text;

        var cut = char.IsHighSurrogate(text[MaxTitle - 2]) ? MaxTitle - 2 : MaxTitle - 1;
        return text[..cut].TrimEnd() + "…";
    }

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

    private static DateTimeOffset LastActivity(AiAgentRun run) =>
        new[] { run.CreatedAt, run.AppliedAt ?? run.CreatedAt, run.UndoneAt ?? run.CreatedAt }.Max();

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

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Models.Enums;
using Mindflow.Api.Services.Ai;
using Mindflow.Api.Services.Ai.Agent;
using Mindflow.Api.Services.Ai.Dictation;
using Mindflow.Api.Services.Ai.Providers;

namespace Mindflow.Api.Controllers;

[ApiController]
[Route("ai/agent")]
[Authorize]
public class AgentController(IAgentService agentService) : ControllerBase
{
    private const long MaxUploadBytes = 9 * 1024 * 1024;

    [HttpPost("plan")]
    [Consumes("application/json")]
    [EnableRateLimiting(AiRateLimits.Policy)]
    public async Task<IActionResult> PlanFromText([FromBody] AgentPlanRequest request, CancellationToken ct)
        => Ok(await agentService.PlanAsync(new DictationInput(request.Text, null, null), request.PreviousRunId, request.Mode, ct));

    [HttpPost("plan")]
    [Consumes("multipart/form-data")]
    [EnableRateLimiting(AiRateLimits.Policy)]
    [RequestSizeLimit(MaxUploadBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadBytes)]
    public async Task<IActionResult> PlanFromAudio(IFormFile audio, [FromForm] Guid? previousRunId, CancellationToken ct, [FromForm] AgentMode mode = AgentMode.Plan)
    {
        if (audio.Length == 0)
            return BadRequest(new { error = "Nagranie jest puste." });

        await using var stream = audio.OpenReadStream();
        using var buffer = new MemoryStream((int)audio.Length);
        await stream.CopyToAsync(buffer, ct);

        var input = new DictationInput(null, buffer.ToArray(), AudioFormats.Normalize(audio.ContentType));
        return Ok(await agentService.PlanAsync(input, previousRunId, mode, ct));
    }

    [HttpPost("runs/{runId:guid}/apply")]
    public async Task<IActionResult> Apply(Guid runId, [FromBody] AgentApplyRequest request, CancellationToken ct)
        => Ok(await agentService.ApplyAsync(runId, request, ct));

    [HttpPost("runs/{runId:guid}/undo")]
    public async Task<IActionResult> Undo(Guid runId, CancellationToken ct)
        => Ok(await agentService.UndoAsync(runId, ct));

    [HttpPost("runs/{runId:guid}/discard")]
    public async Task<IActionResult> Discard(Guid runId, CancellationToken ct)
    {
        await agentService.DiscardAsync(runId, ct);
        return NoContent();
    }

    [HttpGet("conversations")]
    public async Task<IActionResult> Conversations(CancellationToken ct, [FromQuery] int limit = 30)
        => Ok(await agentService.ListConversationsAsync(limit, ct));

    [HttpGet("conversations/{conversationId:guid}")]
    public async Task<IActionResult> Conversation(Guid conversationId, CancellationToken ct)
        => Ok(await agentService.GetConversationAsync(conversationId, ct));

    [HttpDelete("conversations/{conversationId:guid}")]
    public async Task<IActionResult> DeleteConversation(Guid conversationId, CancellationToken ct)
    {
        await agentService.DeleteConversationAsync(conversationId, ct);
        return NoContent();
    }
}

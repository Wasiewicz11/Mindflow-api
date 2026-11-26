using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services;

namespace Mindflow.Api.Controllers;

[ApiController]
[Authorize]
public class ProgressLogController(IProgressLogService progressLog) : ControllerBase
{
    [HttpGet("projects/{projectId:guid}/log")]
    public async Task<ActionResult<IReadOnlyList<ProgressEntryResponse>>> GetForProject(Guid projectId, CancellationToken ct) =>
        Ok(await progressLog.GetAsync(ProgressLogTarget.ForProject(projectId), ct));

    [HttpPost("projects/{projectId:guid}/log")]
    public async Task<ActionResult<ProgressEntryResponse>> AddToProject(Guid projectId, ProgressEntryRequest request, CancellationToken ct) =>
        CreatedAtAction(
            nameof(GetForProject),
            new { projectId },
            await progressLog.AddAsync(ProgressLogTarget.ForProject(projectId), request, ct));

    [HttpPut("projects/{projectId:guid}/log/{entryId:guid}")]
    public async Task<ActionResult<ProgressEntryResponse>> UpdateInProject(
        Guid projectId,
        Guid entryId,
        ProgressEntryRequest request,
        CancellationToken ct) =>
        Ok(await progressLog.UpdateAsync(ProgressLogTarget.ForProject(projectId), entryId, request, ct));

    [HttpDelete("projects/{projectId:guid}/log/{entryId:guid}")]
    public async Task<IActionResult> DeleteInProject(Guid projectId, Guid entryId, CancellationToken ct)
    {
        await progressLog.DeleteAsync(ProgressLogTarget.ForProject(projectId), entryId, ct);
        return NoContent();
    }

    [HttpGet("tasks/{taskId:guid}/log")]
    public async Task<ActionResult<IReadOnlyList<ProgressEntryResponse>>> GetForTask(Guid taskId, CancellationToken ct) =>
        Ok(await progressLog.GetAsync(ProgressLogTarget.ForTask(taskId), ct));

    [HttpPost("tasks/{taskId:guid}/log")]
    public async Task<ActionResult<ProgressEntryResponse>> AddToTask(Guid taskId, ProgressEntryRequest request, CancellationToken ct) =>
        CreatedAtAction(
            nameof(GetForTask),
            new { taskId },
            await progressLog.AddAsync(ProgressLogTarget.ForTask(taskId), request, ct));

    [HttpPut("tasks/{taskId:guid}/log/{entryId:guid}")]
    public async Task<ActionResult<ProgressEntryResponse>> UpdateInTask(
        Guid taskId,
        Guid entryId,
        ProgressEntryRequest request,
        CancellationToken ct) =>
        Ok(await progressLog.UpdateAsync(ProgressLogTarget.ForTask(taskId), entryId, request, ct));

    [HttpDelete("tasks/{taskId:guid}/log/{entryId:guid}")]
    public async Task<IActionResult> DeleteInTask(Guid taskId, Guid entryId, CancellationToken ct)
    {
        await progressLog.DeleteAsync(ProgressLogTarget.ForTask(taskId), entryId, ct);
        return NoContent();
    }
}

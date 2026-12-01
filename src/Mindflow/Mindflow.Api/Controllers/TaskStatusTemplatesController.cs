using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services;

namespace Mindflow.Api.Controllers;

[ApiController]
[Route("task-status-templates")]
[Authorize]
public class TaskStatusTemplatesController(ITaskStatusTemplateService templates) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<TaskStatusTemplateResponse>>> GetAll(CancellationToken ct) =>
        Ok(await templates.GetAsync(ct));

    [HttpPost]
    public async Task<ActionResult<TaskStatusTemplateResponse>> Create(TaskStatusTemplateRequest request, CancellationToken ct) =>
        Ok(await templates.CreateAsync(request, ct));

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<TaskStatusTemplateResponse>> Update(Guid id, TaskStatusTemplateRequest request, CancellationToken ct) =>
        Ok(await templates.UpdateAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await templates.DeleteAsync(id, ct);
        return NoContent();
    }
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services;

namespace Mindflow.Api.Controllers;

[ApiController]
[Route("project-status-templates")]
[Authorize]
public class ProjectStatusTemplatesController(IProjectStatusTemplateService templates) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ProjectStatusTemplateResponse>>> GetAll(CancellationToken ct) =>
        Ok(await templates.GetAsync(ct));

    [HttpPost]
    public async Task<ActionResult<ProjectStatusTemplateResponse>> Create(ProjectStatusTemplateRequest request, CancellationToken ct) =>
        Ok(await templates.CreateAsync(request, ct));

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ProjectStatusTemplateResponse>> Update(Guid id, ProjectStatusTemplateRequest request, CancellationToken ct) =>
        Ok(await templates.UpdateAsync(id, request, ct));

    [HttpPost("{id:guid}/default")]
    public async Task<IActionResult> SetDefault(Guid id, CancellationToken ct)
    {
        await templates.SetDefaultAsync(id, ct);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await templates.DeleteAsync(id, ct);
        return NoContent();
    }
}

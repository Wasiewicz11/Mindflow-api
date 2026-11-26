using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services;

namespace Mindflow.Api.Controllers;

[ApiController]
[Route("spaces/{spaceId:guid}/projects/summary")]
[Authorize]
public class ProjectSummaryController(IProjectSummaryService projectSummary) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ProjectSummaryResponse>>> Get(Guid spaceId, CancellationToken ct) =>
        Ok(await projectSummary.GetInSpaceAsync(spaceId, ct));
}

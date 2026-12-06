using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services;
using Mindflow.Api.Services.Reminders;

namespace Mindflow.Api.Controllers;

[ApiController]
[Route("tasks/{taskId:guid}/reminders")]
[Authorize]
public class TaskRemindersController(
    ICurrentUserService currentUserService,
    ICustomReminderService reminderService) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<TaskReminderResponse>>> GetAll(Guid taskId, CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var reminders = await reminderService.ListAsync(userId, taskId, ct);
        if (reminders is null) return NotFound();
        return Ok(reminders);
    }

    [HttpPost]
    public async Task<ActionResult<TaskReminderResponse>> Create(Guid taskId, CreateTaskReminderRequest request, CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var created = await reminderService.CreateAsync(userId, taskId, request, ct);
        if (created is null) return NotFound();
        return Created($"/tasks/{taskId}/reminders/{created.Id}", created);
    }

    [HttpDelete("{reminderId:guid}")]
    public async Task<IActionResult> Delete(Guid taskId, Guid reminderId, CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        if (!await reminderService.DeleteAsync(userId, taskId, reminderId, ct)) return NotFound();
        return NoContent();
    }
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services;
using Mindflow.Api.Services.Email;
using Mindflow.Api.Services.GoogleCalendar;

namespace Mindflow.Api.Controllers;

[ApiController]
[Route("integrations/google/gmail")]
public class GmailController(
    IGmailConnectionService connectionService,
    IOAuthStateProtector stateProtector,
    ICurrentUserService currentUserService,
    IConfiguration configuration,
    ILogger<GmailController> logger) : ControllerBase
{
    [Authorize]
    [HttpGet("connect")]
    public async Task<ActionResult<GmailConnectResponse>> Connect()
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        return Ok(new GmailConnectResponse(connectionService.BeginConnect(userId)));
    }

    [AllowAnonymous]
    [HttpGet("callback")]
    public async Task<IActionResult> Callback(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            logger.LogWarning("Gmail consent ended with error {Error}.", error);
            return Redirect(ReturnUrl("error"));
        }

        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state) || !stateProtector.TryRead(state, out var userId))
        {
            logger.LogWarning("Gmail callback arrived without a code or with an invalid state.");
            return Redirect(ReturnUrl("error"));
        }

        try
        {
            var connected = await connectionService.CompleteConnectAsync(userId, code, ct);
            return Redirect(ReturnUrl(connected ? "connected" : "error"));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Gmail connect callback failed for user {UserId}.", userId);
            return Redirect(ReturnUrl("error"));
        }
    }

    [Authorize]
    [HttpDelete]
    public async Task<IActionResult> Disconnect(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await connectionService.DisconnectAsync(userId, ct);
        return NoContent();
    }

    private string ReturnUrl(string status) => $"{GmailOptions.FrontendReturnUrl(configuration)}/?gmail={status}";
}

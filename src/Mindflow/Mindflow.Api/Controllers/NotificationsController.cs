using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Mindflow.Api.Models.Dtos;
using Mindflow.Api.Services;
using Mindflow.Api.Services.Email;

namespace Mindflow.Api.Controllers;

[ApiController]
[Route("notifications")]
[Authorize]
public class NotificationsController(
    ICurrentUserService currentUserService,
    INotificationService notificationService,
    IEmailSettingsService emailSettingsService) : ControllerBase
{
    [HttpGet("settings")]
    public async Task<ActionResult<NotificationSettingsResponse>> GetSettings(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        return Ok(await notificationService.GetSettingsAsync(userId, ct));
    }

    [HttpPut("settings")]
    public async Task<ActionResult<NotificationSettingsResponse>> UpdateSettings(
        UpdateNotificationSettingsRequest request,
        CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        return Ok(await notificationService.UpdateSettingsAsync(userId, request, ct));
    }

    [HttpGet("email")]
    public async Task<ActionResult<EmailSettingsResponse>> GetEmailSettings(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        return Ok(await emailSettingsService.GetAsync(userId, ct));
    }

    [HttpPut("email")]
    public async Task<ActionResult<EmailSettingsResponse>> UpdateEmailSettings(UpdateEmailSettingsRequest request, CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        return Ok(await emailSettingsService.SaveAsync(userId, request, ct));
    }

    [HttpDelete("email")]
    public async Task<IActionResult> DeleteEmailSettings(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await emailSettingsService.DeleteAsync(userId, ct);
        return NoContent();
    }

    [HttpPost("email/test")]
    [EnableRateLimiting(EmailRateLimits.TestPolicy)]
    public async Task<IActionResult> SendTestEmail(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await emailSettingsService.SendTestAsync(userId, ct);
        return NoContent();
    }

    [HttpPost("subscriptions")]
    public async Task<IActionResult> Subscribe(PushNotificationSubscriptionRequest request, CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await notificationService.SubscribeAsync(userId, request, ct);
        return NoContent();
    }

    [HttpGet("subscriptions")]
    public async Task<ActionResult<IReadOnlyList<PushNotificationSubscriptionResponse>>> GetSubscriptions(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        return Ok(await notificationService.GetSubscriptionsAsync(userId, ct));
    }

    [HttpDelete("subscriptions")]
    public async Task<IActionResult> Unsubscribe(DeletePushNotificationSubscriptionRequest request, CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await notificationService.UnsubscribeAsync(userId, request.Endpoint, ct);
        return NoContent();
    }

    [HttpDelete("subscriptions/{subscriptionId:guid}")]
    public async Task<IActionResult> Unsubscribe(Guid subscriptionId, CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await notificationService.UnsubscribeAsync(userId, subscriptionId, ct);
        return NoContent();
    }

    [HttpGet("inbox")]
    public async Task<ActionResult<IReadOnlyList<NotificationInboxItemResponse>>> GetInbox(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        return Ok(await notificationService.GetInboxItemsAsync(userId, ct));
    }

    [HttpGet("inbox/page")]
    public async Task<ActionResult<NotificationInboxPageResponse>> GetInboxPage(
        CancellationToken ct,
        [FromQuery] int limit = 30,
        [FromQuery] int offset = 0)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        return Ok(await notificationService.GetInboxPageAsync(userId, limit, offset, ct));
    }

    [HttpGet("inbox/unread-count")]
    public async Task<ActionResult<NotificationInboxUnreadCountResponse>> GetUnreadCount(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        return Ok(new NotificationInboxUnreadCountResponse(await notificationService.CountUnreadInboxItemsAsync(userId, ct)));
    }

    [HttpPut("inbox/read-all")]
    public async Task<IActionResult> MarkAllInboxItemsRead(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await notificationService.MarkAllInboxItemsReadAsync(userId, ct);
        return NoContent();
    }

    [HttpPut("inbox/unread-all")]
    public async Task<IActionResult> MarkAllInboxItemsUnread(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await notificationService.MarkAllInboxItemsUnreadAsync(userId, ct);
        return NoContent();
    }

    [HttpPut("inbox/{notificationId:guid}/read")]
    public async Task<IActionResult> MarkInboxItemRead(Guid notificationId, CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await notificationService.MarkInboxItemReadAsync(userId, notificationId, ct);
        return NoContent();
    }

    [HttpPut("inbox/{notificationId:guid}/unread")]
    public async Task<IActionResult> MarkInboxItemUnread(Guid notificationId, CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await notificationService.MarkInboxItemUnreadAsync(userId, notificationId, ct);
        return NoContent();
    }

    [HttpDelete("inbox/{notificationId:guid}")]
    public async Task<IActionResult> DeleteInboxItem(Guid notificationId, CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        await notificationService.DeleteInboxItemAsync(userId, notificationId, ct);
        return NoContent();
    }

    [HttpDelete("inbox")]
    public async Task<ActionResult<NotificationInboxDeleteResponse>> DeleteAllInboxItems(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        var deleted = await notificationService.DeleteAllInboxItemsAsync(userId, ct);
        return Ok(new NotificationInboxDeleteResponse(deleted));
    }

    [HttpPost("test")]
    public async Task<ActionResult<NotificationTestResponse>> SendTest(CancellationToken ct)
    {
        var userId = await currentUserService.GetCurrentUserIdAsync();
        return Ok(await notificationService.SendTestAsync(userId, ct));
    }
}

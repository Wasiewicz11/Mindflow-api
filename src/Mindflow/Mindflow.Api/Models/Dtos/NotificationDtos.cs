using System.ComponentModel.DataAnnotations;

namespace Mindflow.Api.Models.Dtos;

public record NotificationSettingsResponse(
    bool Enabled,
    bool MorningBriefEnabled,
    string MorningBriefTime,
    bool MiddayBriefEnabled,
    string MiddayBriefTime,
    bool EveningSummaryEnabled,
    string EveningSummaryTime,
    bool BlockRemindersEnabled,
    int BlockReminderMinutes,
    int SubscriptionCount,
    bool EmailRemindersEnabled,
    bool EmailConfigured,
    bool TelegramRemindersEnabled);

public record UpdateNotificationSettingsRequest(
    bool Enabled,
    bool MorningBriefEnabled,
    [Required, StringLength(5, MinimumLength = 5)] string MorningBriefTime,
    bool MiddayBriefEnabled,
    [Required, StringLength(5, MinimumLength = 5)] string MiddayBriefTime,
    bool EveningSummaryEnabled,
    [Required, StringLength(5, MinimumLength = 5)] string EveningSummaryTime,
    bool BlockRemindersEnabled,
    [Range(1, 60)] int BlockReminderMinutes,
    bool? EmailRemindersEnabled = null,
    bool? TelegramRemindersEnabled = null);

public record PushNotificationSubscriptionRequest(
    [Required, StringLength(2048)] string Endpoint,
    [Required, StringLength(255)] string P256dh,
    [Required, StringLength(255)] string Auth,
    [Required, StringLength(100)] string TimeZone,
    [StringLength(120)] string? DeviceName);

public record PushNotificationSubscriptionResponse(
    Guid Id,
    string Endpoint,
    string DeviceName,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public record DeletePushNotificationSubscriptionRequest(
    [Required, StringLength(2048)] string Endpoint);

public record NotificationTestResponse(bool Sent);

public record NotificationInboxItemResponse(
    Guid Id,
    string Kind,
    string Title,
    string Body,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt);

public record NotificationInboxPageResponse(
    IReadOnlyList<NotificationInboxItemResponse> Items,
    int Total,
    int Unread);

public record NotificationInboxUnreadCountResponse(int Unread);

public record NotificationInboxDeleteResponse(int Deleted);

public record NotificationJobResponse(
    int BriefsSent,
    int BlockRemindersSent,
    int TaskRemindersSent,
    int EveningSummariesSent,
    int CustomRemindersSent);

public record ReminderActionRequest(
    [Required, StringLength(512)] string Token,
    [Required, StringLength(16)] string Action);

public record ReminderActionResponse(string Action, Guid TaskId, string TaskTitle, DateTimeOffset? SnoozedUntil);

public record TelegramStatusResponse(bool Configured, bool Connected, string? Username);

public record TelegramLinkResponse(string Url);

public record GmailConnectResponse(string Url);

public record EmailSettingsResponse(
    bool OwnServer,
    string? Host,
    int? Port,
    bool? UseSsl,
    string? Username,
    bool HasPassword,
    string? From,
    string? Recipient,
    string? EffectiveRecipient,
    bool ServerFallback,
    bool GmailAvailable = false,
    string? GmailAddress = null);

public record UpdateEmailSettingsRequest(
    [Required, StringLength(255)] string Host,
    [Range(1, 65535)] int Port,
    bool UseSsl,
    [StringLength(255)] string? Username,
    [StringLength(1024)] string? Password,
    [Required, StringLength(320)] string From,
    [StringLength(320)] string? Recipient);

using System.ComponentModel.DataAnnotations;
using Mindflow.Api.Models.Enums;
using TaskStatus = Mindflow.Api.Models.Enums.TaskStatus;

namespace Mindflow.Api.Models.Dtos;

public record IntegrationSettingsResponse(
    bool Enabled,
    IReadOnlyList<IntegrationTokenResponse> Tokens);

public record UpdateIntegrationSettingsRequest(bool Enabled);

public record CreateIntegrationTokenRequest(
    string Name,
    IReadOnlyCollection<IntegrationTokenScope> Scopes,
    DateTimeOffset ExpiresAt,
    Guid? SpaceId = null,
    Guid? DefaultProjectId = null);

public record IntegrationTokenResponse(
    Guid Id,
    string Name,
    string TokenPrefix,
    IReadOnlyCollection<IntegrationTokenScope> Scopes,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? LastUsedAt,
    bool IsRevoked,
    DateTimeOffset? RevokedAt,
    string? ClientId,
    string? ClientName,
    Guid? DefaultProjectId,
    Guid? SpaceId = null,
    string? SpaceName = null);

public record CreateIntegrationTokenResponse(
    Guid Id,
    string Name,
    string TokenPrefix,
    IReadOnlyCollection<IntegrationTokenScope> Scopes,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    string Token,
    Guid? SpaceId = null,
    Guid? DefaultProjectId = null);

public record IntegrationSpaceResponse(
    Guid Id,
    string Name,
    string Color,
    SpaceRole Role,
    DateTimeOffset CreatedAt);

public record IntegrationProjectResponse(
    Guid Id,
    string Name,
    string Color,
    Guid? SpaceId,
    DateTimeOffset CreatedAt);

public record IntegrationCreateProjectRequest(
    [Required, MaxLength(40)] string Name,
    [RegularExpression("^#[0-9A-Fa-f]{6}$")] string? Color,
    Guid? SpaceId);

public record IntegrationUpdateProjectRequest(
    [MaxLength(40)] string? Name,
    [RegularExpression("^#[0-9A-Fa-f]{6}$")] string? Color);

public record IntegrationProjectTaskStatusesResponse(
    Guid? TemplateId,
    string? TemplateName,
    IReadOnlyList<TaskStatusOptionResponse> Statuses);

public record IntegrationChangeActor(string Type, bool IsCurrentKey);

public record IntegrationChangeTaskSnapshot(
    Guid Id,
    string Content,
    TaskStatus Status,
    bool IsCompleted,
    Guid? ProjectId,
    TaskPriority Priority,
    DateOnly? DueDate,
    decimal? EstimatedHours,
    Guid? StatusOptionId,
    string? StatusName,
    string? StatusColor);

public record IntegrationChangeProjectSnapshot(
    Guid Id,
    string Name,
    string Color,
    Guid? SpaceId);

public record IntegrationChangeResponse(
    string Cursor,
    Guid Id,
    TaskActivityEventType Type,
    Guid? TaskId,
    Guid? ProjectId,
    Guid? SpaceId,
    DateTimeOffset OccurredAt,
    IntegrationChangeActor Actor,
    IntegrationChangeTaskSnapshot? Task,
    IntegrationChangeProjectSnapshot? Project);

public record IntegrationChangesPageResponse(
    IReadOnlyList<IntegrationChangeResponse> Items,
    string NextCursor,
    bool HasMore);

public record IntegrationPageQuery(int Limit, int Offset);

public record IntegrationProjectPageResponse(
    IReadOnlyList<IntegrationProjectResponse> Items,
    int Total,
    int Limit,
    int Offset);

public record IntegrationTimeEntryPageResponse(
    IReadOnlyList<TaskTimeEntryResponse> Items,
    int Total,
    int Limit,
    int Offset);

public record IntegrationTaskQuery(
    Guid? ProjectId,
    TaskStatus? Status,
    bool? IsCompleted,
    DateOnly? DueBefore,
    DateTimeOffset? CreatedAfter,
    int Limit,
    int Offset);

public record IntegrationTaskPageResponse(
    IReadOnlyList<TaskListResponse> Items,
    int Total,
    int Limit,
    int Offset);

public record UpsertExternalTaskRequest(
    [MaxLength(1000)] string? Content,
    [MaxLength(10000)] string? Description,
    TaskPriority? Priority,
    TaskStatus? Status,
    DateOnly? DueDate,
    TimeOnly? DueTime,
    [Range(0.01, 1000)] decimal? EstimatedHours,
    Guid? ProjectId,
    IReadOnlyCollection<string>? Tags,
    [MaxLength(2048)] string? ExternalUrl);

public record IntegrationAuthorizationPreviewResponse(
    string ClientId,
    string Name,
    IReadOnlyCollection<IntegrationTokenScope> Scopes,
    string RedirectUri);

public record IntegrationAuthorizationRequest(
    string ClientId,
    string RedirectUri,
    IReadOnlyCollection<IntegrationTokenScope> Scopes,
    [MaxLength(1024)] string? State,
    string CodeChallenge,
    string CodeChallengeMethod,
    Guid? DefaultProjectId);

public record IntegrationAuthorizationResponse(string RedirectUrl);

public record IntegrationScopeDoc(
    string Scope,
    string Permission,
    string Allows);

public record IntegrationEndpointDoc(
    string Method,
    string Path,
    string Scope,
    string Description);

public record IntegrationAuthDoc(
    string Type,
    string AuthorizationHeader);

public record IntegrationDocsResponse(
    string Name,
    IntegrationAuthDoc Authentication,
    IReadOnlyList<IntegrationScopeDoc> Scopes,
    IReadOnlyList<IntegrationEndpointDoc> Endpoints);

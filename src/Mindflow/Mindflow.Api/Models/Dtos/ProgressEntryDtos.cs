using System.ComponentModel.DataAnnotations;
using Mindflow.Api.Models.Enums;

namespace Mindflow.Api.Models.Dtos;

public record ProgressEntryRequest([MaxLength(10000)] string? Content);

public record ProgressEntryResponse(
    Guid Id,
    ProgressEntryKind Kind,
    Guid? ProjectId,
    Guid? TaskId,
    string? TaskContent,
    string Content,
    ProjectStatus? Status,
    Guid AuthorId,
    string AuthorName,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

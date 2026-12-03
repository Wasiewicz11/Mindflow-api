using System.ComponentModel.DataAnnotations;
using Mindflow.Api.Models.Enums;

namespace Mindflow.Api.Models.Dtos;

public record NoteListItemResponse(
    Guid Id,
    string Title,
    string Preview,
    IReadOnlyList<string> Tags,
    Guid? ProjectId,
    NoteSource Source,
    NoteStatus Status,
    bool IsNew,
    DateOnly? EventDate,
    DateOnly? JournalDate,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int PendingSuggestions,
    Guid? SpaceId = null);

public record NoteResponse(
    Guid Id,
    string Title,
    string Content,
    string Preview,
    IReadOnlyList<string> Tags,
    Guid? ProjectId,
    NoteSource Source,
    NoteStatus Status,
    bool IsNew,
    DateOnly? EventDate,
    DateOnly? JournalDate,
    string? Transcript,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<NoteSuggestionResponse> Suggestions,
    Guid? SpaceId = null);

public record JournalDayResponse(DateOnly Date, Guid NoteId, string Preview, DateTimeOffset UpdatedAt);

public record NoteSuggestionResponse(
    Guid Id,
    string Title,
    string? Description,
    DateOnly? DueDate,
    TimeOnly? DueTime,
    TaskPriority Priority,
    Guid? ProjectId,
    string? ProjectName,
    IReadOnlyList<string> Subtasks,
    NoteSuggestionStatus Status,
    Guid? TaskId);

public record AcceptNoteSuggestionRequest(
    [MaxLength(200)] string? Title = null,
    [MaxLength(10000)] string? Description = null,
    DateOnly? DueDate = null,
    TimeOnly? DueTime = null,
    TaskPriority? Priority = null,
    Guid? ProjectId = null,
    IReadOnlyList<string>? Subtasks = null,
    bool ClearDueDate = false,
    bool ClearProject = false);

public record SaveNoteRequest(
    [MaxLength(200)] string? Title,
    [MaxLength(100_000)] string? Content,
    IReadOnlyList<string>? Tags,
    Guid? ProjectId,
    Guid? SpaceId = null,
    DateOnly? EventDate = null);

public record ImportNoteItem(
    [Required, MaxLength(64)] string ClientId,
    [MaxLength(200)] string? Title,
    [MaxLength(100_000)] string? Content,
    IReadOnlyList<string>? Tags,
    string? Source,
    Guid? ProjectId,
    DateTimeOffset? CreatedAt);

public record ImportNotesRequest([Required, MaxLength(500)] IReadOnlyList<ImportNoteItem> Notes);

public record ImportNotesResponse(int Imported, int Skipped);

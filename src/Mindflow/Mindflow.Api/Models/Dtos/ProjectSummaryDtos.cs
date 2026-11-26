namespace Mindflow.Api.Models.Dtos;

/// <summary>A project of a space at a glance: all logged time and the newest note on its timeline.</summary>
public record ProjectSummaryResponse(Guid ProjectId, int LoggedMinutes, ProgressEntryResponse? LatestEntry);

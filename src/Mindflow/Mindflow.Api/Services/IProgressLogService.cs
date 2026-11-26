using Mindflow.Api.Models;
using Mindflow.Api.Models.Dtos;

namespace Mindflow.Api.Services;

public interface IProgressLogService
{
    Task<IReadOnlyList<ProgressEntryResponse>> GetAsync(ProgressLogTarget target, CancellationToken ct = default);
    Task<ProgressEntryResponse> AddAsync(ProgressLogTarget target, ProgressEntryRequest request, CancellationToken ct = default);
    Task<ProgressEntryResponse> UpdateAsync(ProgressLogTarget target, Guid entryId, ProgressEntryRequest request, CancellationToken ct = default);
    Task DeleteAsync(ProgressLogTarget target, Guid entryId, CancellationToken ct = default);
}

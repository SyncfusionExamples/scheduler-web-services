using SchedulerService.Api.Contracts;
using SchedulerService.Api.Models;

namespace SchedulerService.Api.Services;

public interface IEventService
{
    /// <summary>
    /// Events the Scheduler needs to draw [startUtc, endUtc): overlapping single events and edited occurrences,
    /// recurring series that have started and may still have an occurrence reaching the range (UNTIL / COUNT
    /// estimate plus the event duration), and the parent series of every edited occurrence returned.
    /// <paramref name="resourceIds"/> (optional) keeps events whose ResourceID1/2/3 matches an Id of that level.
    /// </summary>
    Task<List<ScheduleEvent>> GetRangeAsync(
        DateTime startUtc,
        DateTime endUtc,
        IReadOnlyCollection<int>? resourceIds,
        CancellationToken cancellationToken = default);

    Task<ScheduleEvent?> GetByIdAsync(int id, CancellationToken cancellationToken = default);

    /// <summary>Validates and applies added → changed → deleted in one SaveChanges. Nothing is saved if any item fails.</summary>
    Task<BatchResult> SaveAsync(BatchChanges changes, CancellationToken cancellationToken = default);

    Task<List<Resource>> GetResourcesAsync(int? level, CancellationToken cancellationToken = default);
}

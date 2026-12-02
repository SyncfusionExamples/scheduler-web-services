using System.Text.Json.Serialization;
using SchedulerService.Api.Models;

namespace SchedulerService.Api.Contracts;

/// <summary>
/// Changes to apply in one transaction. Ids of added events are temporary client keys (numbers or GUIDs);
/// changed and deleted events are identified by their numeric server Id.
/// </summary>
public sealed record BatchChanges(
    IReadOnlyList<EventInput> Added,
    IReadOnlyList<EventInput> Changed,
    IReadOnlyList<int> DeletedIds);

/// <summary>
/// Saved records, in the shape UrlAdaptor reads after a batch save.
/// DeletedRecords also includes edited occurrences removed together with their series.
/// </summary>
public sealed class BatchResult
{
    [JsonPropertyName("addedRecords")]
    public List<ScheduleEvent> AddedRecords { get; } = [];

    [JsonPropertyName("changedRecords")]
    public List<ScheduleEvent> ChangedRecords { get; } = [];

    [JsonPropertyName("deletedRecords")]
    public List<ScheduleEvent> DeletedRecords { get; } = [];
}

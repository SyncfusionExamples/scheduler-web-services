using Microsoft.EntityFrameworkCore;
using SchedulerService.Api.Contracts;
using SchedulerService.Api.Data;
using SchedulerService.Api.Infrastructure;
using SchedulerService.Api.Models;

namespace SchedulerService.Api.Services;

public sealed class EventService(
    SchedulerDbContext db,
    TimeProvider timeProvider,
    EventIdAllocator idAllocator,
    EventSpanTracker spanTracker) : IEventService
{
    private const int MaxSubjectLength = 200;
    private const int MaxLocationLength = 200;
    private const int MaxDescriptionLength = 4000;

    // Added to a series' estimated end: covers a date-only UNTIL read in a time zone behind UTC (up to 12 h)
    // and daylight-saving shifts between the series start and its last occurrence.
    private static readonly TimeSpan SeriesEndMargin = TimeSpan.FromDays(1);

    // The in-memory database has no transactions or identity column, so writes are serialised.
    // This keeps server-assigned Ids unique and makes each batch all-or-nothing.
    private static readonly SemaphoreSlim WriteGate = new(1, 1);

    /// <summary>Runs <paramref name="action"/> while no batch can save (used when the data is regenerated).</summary>
    public static async Task RunExclusiveAsync(Func<Task> action, CancellationToken cancellationToken = default)
    {
        await WriteGate.WaitAsync(cancellationToken);
        try
        {
            await action();
        }
        finally
        {
            WriteGate.Release();
        }
    }

    public async Task<List<ScheduleEvent>> GetRangeAsync(
        DateTime startUtc,
        DateTime endUtc,
        IReadOnlyCollection<int>? resourceIds,
        CancellationToken cancellationToken = default)
    {
        var start = UtcDateTimeConverter.ToUtc(startUtc);
        var end = UtcDateTimeConverter.ToUtc(endUtc);
        if (end <= start)
        {
            throw new SchedulerValidationException("EndDate must be after StartDate.");
        }

        // Each Id is matched against the ResourceIDn field of its own level (the Scheduler sends the last
        // grouped level, e.g. agents 101,102 → ResourceID3). An Id with no Resource row is matched on any level.
        var levels = resourceIds is { Count: > 0 }
            ? await GroupResourceIdsByLevelAsync(resourceIds, cancellationToken)
            : ((List<int> Level1, List<int> Level2, List<int> Level3)?)null;

        IQueryable<ScheduleEvent> ForResources(IQueryable<ScheduleEvent> query)
        {
            if (levels is not { } l)
            {
                return query;
            }
            var (level1, level2, level3) = l;
            return query.Where(e =>
                (e.ResourceID1 != null && level1.Contains(e.ResourceID1.Value)) ||
                (e.ResourceID2 != null && level2.Contains(e.ResourceID2.Value)) ||
                (e.ResourceID3 != null && level3.Contains(e.ResourceID3.Value)));
        }

        // Reads never modify rows, so change tracking is skipped (it roughly doubles the cost of large reads).
        var events = db.ScheduleEvents.AsNoTracking().Where(e => e.StartTime != null && e.EndTime != null);
        List<ScheduleEvent> rows;
        if (IsInMemoryProvider)
        {
            // No indexes: one combined condition, so the table is scanned once.
            rows = await ForResources(events.Where(e =>
                // Single events and edited occurrences that overlap the range (catches multi-day events).
                ((e.RecurrenceRule == null || e.RecurrenceRule == "") && e.StartTime < end && e.EndTime >= start) ||
                // Series masters that have started; occurrences are expanded by the Scheduler.
                (e.RecurrenceRule != null && e.RecurrenceRule != "" && e.StartTime < end)))
                .ToListAsync(cancellationToken);
        }
        else
        {
            // Indexed database: two queries that can each use an index (one combined OR cannot).
            // Single events: StartTime is bounded on both sides via the longest stored event, so only the
            // index range near the view is read.
            var singles = events.Where(e =>
                (e.RecurrenceRule == null || e.RecurrenceRule == "") && e.StartTime < end && e.EndTime >= start);
            if (spanTracker.MaxSpan is { } longest && start - DateTime.MinValue > longest)
            {
                var earliestStart = start - longest;
                singles = singles.Where(e => e.StartTime >= earliestStart);
            }

            // Series masters: "RecurrenceRule > ''" (not "<> ''") lets SQLite use the RecurrenceRule index.
            var series = events.Where(e => string.Compare(e.RecurrenceRule, "") > 0 && e.StartTime < end);

            rows = await ForResources(singles).ToListAsync(cancellationToken);
            rows.AddRange(await ForResources(series).ToListAsync(cancellationToken));
        }

        // Drop series that ended before the range. Done after the query because RRULE parsing
        // cannot be translated by the database provider.
        var result = rows.Where(e => string.IsNullOrEmpty(e.RecurrenceRule) || SeriesMayReach(e, start)).ToList();

        // An edited occurrence is useless to the Scheduler without its series ("edit series", "delete series"),
        // even when the series itself was filtered out (ended earlier, or another resource).
        var returnedIds = result.Select(e => e.Id).ToHashSet();
        var missingParentIds = result
            .Where(e => e.RecurrenceID is { } parentId && !returnedIds.Contains(parentId))
            .Select(e => e.RecurrenceID!.Value)
            .Distinct()
            .ToList();
        if (missingParentIds.Count > 0)
        {
            result.AddRange(await db.ScheduleEvents
                .AsNoTracking()
                .Where(e => missingParentIds.Contains(e.Id))
                .ToListAsync(cancellationToken));
        }

        return result.OrderBy(e => e.StartTime).ThenBy(e => e.Id).ToList();
    }

    private async Task<(List<int> Level1, List<int> Level2, List<int> Level3)> GroupResourceIdsByLevelAsync(
        IReadOnlyCollection<int> resourceIds,
        CancellationToken cancellationToken)
    {
        var ids = resourceIds.Distinct().ToList();
        var levels = await db.Resources
            .AsNoTracking()
            .Where(r => ids.Contains(r.Id))
            .Select(r => new { r.Id, r.Level })
            .ToDictionaryAsync(r => r.Id, r => r.Level, cancellationToken);

        List<int> level1 = [], level2 = [], level3 = [];
        foreach (var id in ids)
        {
            switch (levels.TryGetValue(id, out var level) ? level : 0)
            {
                case 1: level1.Add(id); break;
                case 2: level2.Add(id); break;
                case 3: level3.Add(id); break;
                default:
                    level1.Add(id);
                    level2.Add(id);
                    level3.Add(id);
                    break;
            }
        }

        return (level1, level2, level3);
    }

    /// <summary>
    /// True unless the series certainly ended before <paramref name="rangeStart"/>: its last occurrence starts no
    /// later than the UNTIL/COUNT estimate and lasts as long as the first one.
    /// </summary>
    private static bool SeriesMayReach(ScheduleEvent series, DateTime rangeStart)
    {
        var firstStart = series.StartTime!.Value;
        var lastStart = RecurrenceRuleHelper.EstimateLastOccurrenceStart(series.RecurrenceRule, firstStart);
        if (lastStart is null)
        {
            return true;
        }

        var duration = series.EndTime!.Value - firstStart;
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        return lastStart.Value + duration + SeriesEndMargin >= rangeStart;
    }

    private bool IsInMemoryProvider
        => string.Equals(db.Database.ProviderName, "Microsoft.EntityFrameworkCore.InMemory", StringComparison.Ordinal);

    public Task<ScheduleEvent?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
        => db.ScheduleEvents.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

    public Task<List<Resource>> GetResourcesAsync(int? level, CancellationToken cancellationToken = default)
    {
        var query = db.Resources.AsNoTracking();
        if (level is not null)
        {
            query = query.Where(r => r.Level == level);
        }
        return query.OrderBy(r => r.Level).ThenBy(r => r.Id).ToListAsync(cancellationToken);
    }

    public async Task<BatchResult> SaveAsync(BatchChanges changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);

        await WriteGate.WaitAsync(cancellationToken);
        try
        {
            return await SaveCoreAsync(changes, cancellationToken);
        }
        finally
        {
            WriteGate.Release();
        }
    }

    private async Task<BatchResult> SaveCoreAsync(BatchChanges changes, CancellationToken cancellationToken)
    {
        var deleteIds = changes.DeletedIds.Distinct().ToHashSet();

        // Changed events must already be saved, so their Id must be a server Id (not a GUID).
        var changedItems = new List<(int Id, EventInput Item)>();
        foreach (var item in changes.Changed)
        {
            if (!item.TryGetServerId(out var id))
            {
                throw new EventNotFoundException(item.Id ?? "(none)");
            }
            // An event that is both changed and deleted in one batch is simply deleted.
            if (!deleteIds.Contains(id))
            {
                changedItems.Add((id, item));
            }
        }

        // ---- 1. Load every existing row the batch touches -------------------------------------------------
        var touchedIds = changedItems.Select(c => c.Id).Concat(deleteIds).Distinct().ToList();
        var existing = touchedIds.Count == 0
            ? new Dictionary<int, ScheduleEvent>()
            : (await db.ScheduleEvents.Where(e => touchedIds.Contains(e.Id)).ToListAsync(cancellationToken))
                .ToDictionary(e => e.Id);

        // ---- 2. Validate everything before changing anything ----------------------------------------------
        foreach (var item in changes.Added)
        {
            ValidateFields(item);
        }

        foreach (var (id, item) in changedItems)
        {
            if (!existing.TryGetValue(id, out var stored))
            {
                throw new EventNotFoundException(id);
            }
            if (stored.IsReadOnly == true)
            {
                throw new EventReadOnlyException(id);
            }
            ValidateFields(item);
        }

        foreach (var id in deleteIds)
        {
            if (!existing.TryGetValue(id, out var stored))
            {
                throw new EventNotFoundException(id);
            }
            if (stored.IsReadOnly == true)
            {
                throw new EventReadOnlyException(id);
            }
        }

        // ---- 3. Assign real Ids to added events and map their temporary client keys ---------------------
        // Keys may be numbers or GUIDs. Another item in the same batch can point at them through
        // RecurrenceID / FollowingID (e.g. a new series and an edited occurrence of it).
        var placeholderMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var newIds = new List<int>(changes.Added.Count);
        foreach (var item in changes.Added)
        {
            var newId = idAllocator.Next(() => db.ScheduleEvents.Max(e => (int?)e.Id) ?? 0);
            newIds.Add(newId);
            var key = item.Id?.Trim();
            if (!string.IsNullOrEmpty(key) && key != "0")
            {
                placeholderMap.TryAdd(key, newId);
            }
        }

        // ---- 4. Resolve and check RecurrenceID / FollowingID references -----------------------------------
        // Added events: every reference must resolve. Changed events: only references that changed are checked,
        // so an older dangling reference never blocks an unrelated edit.
        var referencesToCheck = new HashSet<int>();
        void Check(string? reference, string field, EventInput owner)
        {
            switch (ResolveReference(reference, placeholderMap))
            {
                case ReferenceKind.Unknown:
                    throw new SchedulerValidationException(
                        $"{owner.Describe()}: {field} '{reference}' is neither a saved event Id nor the key of an event added in this batch.");
                case ReferenceKind.ServerId:
                    referencesToCheck.Add(EventInput.TryParseServerId(reference, out var id) ? id : 0);
                    break;
            }
        }

        foreach (var item in changes.Added)
        {
            Check(item.RecurrenceID, nameof(item.RecurrenceID), item);
            Check(item.FollowingID, nameof(item.FollowingID), item);
        }
        foreach (var (id, item) in changedItems)
        {
            var stored = existing[id];
            if (!SameReference(item.RecurrenceID, stored.RecurrenceID))
            {
                Check(item.RecurrenceID, nameof(item.RecurrenceID), item);
            }
            if (!SameReference(item.FollowingID, stored.FollowingID))
            {
                Check(item.FollowingID, nameof(item.FollowingID), item);
            }
        }

        if (referencesToCheck.Count > 0)
        {
            var referenceIds = referencesToCheck.ToList();
            var found = await db.ScheduleEvents
                .AsNoTracking()
                .Where(e => referenceIds.Contains(e.Id))
                .Select(e => e.Id)
                .ToListAsync(cancellationToken);
            var missing = referenceIds.Except(found).OrderBy(id => id).ToList();
            if (missing.Count > 0)
            {
                throw new SchedulerValidationException(
                    $"RecurrenceID / FollowingID refers to event(s) that do not exist: {string.Join(", ", missing)}.");
            }
        }

        // ---- 5. Apply: added → changed → deleted ---------------------------------------------------------
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var result = new BatchResult();

        for (var i = 0; i < changes.Added.Count; i++)
        {
            var entity = new ScheduleEvent { Id = newIds[i], CreatedAt = now, UpdatedAt = now };
            CopyEditableFields(changes.Added[i], entity, placeholderMap);
            spanTracker.Observe(entity.StartTime, entity.EndTime);
            db.ScheduleEvents.Add(entity);
            result.AddedRecords.Add(entity);
        }

        foreach (var (id, item) in changedItems)
        {
            var entity = existing[id];
            CopyEditableFields(item, entity, placeholderMap);
            spanTracker.Observe(entity.StartTime, entity.EndTime);
            entity.UpdatedAt = now;
            result.ChangedRecords.Add(entity);
        }

        if (deleteIds.Count > 0)
        {
            var deleteList = deleteIds.ToList();
            foreach (var id in deleteList)
            {
                db.ScheduleEvents.Remove(existing[id]);
                result.DeletedRecords.Add(existing[id]);
            }

            // Edited occurrences of a deleted series go with it.
            var orphans = await db.ScheduleEvents
                .Where(e => e.RecurrenceID != null && deleteList.Contains(e.RecurrenceID.Value) && !deleteList.Contains(e.Id))
                .ToListAsync(cancellationToken);
            foreach (var orphan in orphans)
            {
                db.ScheduleEvents.Remove(orphan);
                result.DeletedRecords.Add(orphan);
            }

            // A series that was split from a deleted one keeps its rows but loses the dangling link.
            var removedIds = deleteList.Concat(orphans.Select(o => o.Id)).ToList();
            var followers = await db.ScheduleEvents
                .Where(e => e.FollowingID != null && removedIds.Contains(e.FollowingID.Value) && !removedIds.Contains(e.Id))
                .ToListAsync(cancellationToken);
            foreach (var follower in followers)
            {
                follower.FollowingID = null;
                follower.UpdatedAt = now;
            }
            foreach (var added in result.AddedRecords.Where(a => a.FollowingID is { } f && removedIds.Contains(f)))
            {
                added.FollowingID = null;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return result;
    }

    private enum ReferenceKind
    {
        None,
        Placeholder,
        ServerId,
        Unknown,
    }

    private static ReferenceKind ResolveReference(string? reference, Dictionary<string, int> placeholderMap)
    {
        var key = reference?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return ReferenceKind.None;
        }
        if (placeholderMap.ContainsKey(key))
        {
            return ReferenceKind.Placeholder;
        }
        return EventInput.TryParseServerId(key, out _) ? ReferenceKind.ServerId : ReferenceKind.Unknown;
    }

    /// <summary>The server Id a reference points at: a temporary key added in this batch wins over a number.</summary>
    private static int? MapReference(string? reference, Dictionary<string, int> placeholderMap)
    {
        var key = reference?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }
        if (placeholderMap.TryGetValue(key, out var mapped))
        {
            return mapped;
        }
        return EventInput.TryParseServerId(key, out var id) ? id : null;
    }

    private static bool SameReference(string? reference, int? stored)
    {
        var key = reference?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            return stored is null;
        }
        return EventInput.TryParseServerId(key, out var id) && id == stored;
    }

    private static void ValidateFields(EventInput item)
    {
        var label = item.Describe();

        if (item.StartTime is null || item.EndTime is null)
        {
            throw new SchedulerValidationException($"{label}: StartTime and EndTime are required.");
        }
        if (UtcDateTimeConverter.ToUtc(item.EndTime.Value) < UtcDateTimeConverter.ToUtc(item.StartTime.Value))
        {
            throw new SchedulerValidationException($"{label}: EndTime must not be before StartTime.");
        }
        if (item.Subject?.Length > MaxSubjectLength)
        {
            throw new SchedulerValidationException($"{label}: Subject is longer than {MaxSubjectLength} characters.");
        }
        if (item.Location?.Length > MaxLocationLength)
        {
            throw new SchedulerValidationException($"{label}: Location is longer than {MaxLocationLength} characters.");
        }
        if (item.Description?.Length > MaxDescriptionLength)
        {
            throw new SchedulerValidationException($"{label}: Description is longer than {MaxDescriptionLength} characters.");
        }
    }

    /// <summary>Copies the client-editable fields. Id, CreatedAt and UpdatedAt are always set by the server.</summary>
    private static void CopyEditableFields(EventInput source, ScheduleEvent target, Dictionary<string, int> placeholderMap)
    {
        target.Subject = source.Subject;
        target.Location = source.Location;
        target.StartTime = source.StartTime is { } start ? UtcDateTimeConverter.ToUtc(start) : null;
        target.EndTime = source.EndTime is { } end ? UtcDateTimeConverter.ToUtc(end) : null;
        target.StartTimezone = NullIfBlank(source.StartTimezone);
        target.EndTimezone = NullIfBlank(source.EndTimezone);
        target.IsAllDay = source.IsAllDay ?? false;
        target.IsBlock = source.IsBlock ?? false;
        target.IsReadOnly = source.IsReadOnly ?? false;
        target.FollowingID = MapReference(source.FollowingID, placeholderMap);
        target.RecurrenceRule = NullIfBlank(source.RecurrenceRule);
        target.RecurrenceID = MapReference(source.RecurrenceID, placeholderMap);
        target.RecurrenceException = NullIfBlank(source.RecurrenceException);
        target.Description = source.Description;
        target.ResourceID1 = source.ResourceID1;
        target.ResourceID2 = source.ResourceID2;
        target.ResourceID3 = source.ResourceID3;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

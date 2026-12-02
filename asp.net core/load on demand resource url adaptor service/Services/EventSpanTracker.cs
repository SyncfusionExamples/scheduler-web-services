namespace SchedulerService.Api.Services;

/// <summary>
/// The longest duration of any stored event, so a range query can also bound StartTime from below
/// (StartTime >= rangeStart - longest) and use the StartTime index instead of reading every earlier event.
/// Only grows while the app runs (deletes never shrink it, which keeps it safe). Null = unknown, no lower bound.
/// Singleton; set after the data is (re)generated.
/// </summary>
public sealed class EventSpanTracker
{
    private long _maxTicks = -1;

    public TimeSpan? MaxSpan
    {
        get
        {
            var ticks = Interlocked.Read(ref _maxTicks);
            return ticks < 0 ? null : TimeSpan.FromTicks(ticks);
        }
    }

    /// <summary>Starts over from a known value (null = unknown).</summary>
    public void Reset(TimeSpan? maxSpan) => Interlocked.Exchange(ref _maxTicks, maxSpan is { } span ? Math.Max(0, span.Ticks) : -1);

    /// <summary>Records a saved event's duration. Ignored while the maximum is unknown.</summary>
    public void Observe(DateTime? start, DateTime? end)
    {
        if (start is not { } s || end is not { } e)
        {
            return;
        }

        var ticks = Math.Max(0, (e - s).Ticks);
        long current;
        do
        {
            current = Interlocked.Read(ref _maxTicks);
            if (current < 0 || ticks <= current)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref _maxTicks, ticks, current) != current);
    }
}

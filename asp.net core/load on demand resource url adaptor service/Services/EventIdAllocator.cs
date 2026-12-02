namespace SchedulerService.Api.Services;

/// <summary>
/// Hands out event Ids without scanning the table on every save. The in-memory database has no identity column,
/// so the allocator starts from the current maximum once and counts up from there. Registered as a singleton;
/// <see cref="Reset"/> is called after the data is regenerated.
/// </summary>
public sealed class EventIdAllocator
{
    private readonly Lock _lock = new();
    private int _last;
    private bool _initialized;

    /// <param name="currentMax">Reads the highest stored Id; called only the first time.</param>
    public int Next(Func<int> currentMax)
    {
        lock (_lock)
        {
            if (!_initialized)
            {
                _last = currentMax();
                _initialized = true;
            }
            return ++_last;
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _initialized = false;
        }
    }
}

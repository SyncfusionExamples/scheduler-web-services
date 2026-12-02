namespace SchedulerService.Api.Perf;

/// <summary>
/// Runtime knobs for performance tests. Starts from the "Perf" config section and can be changed through
/// PUT /api/perf/settings without a restart. Singleton.
/// </summary>
public sealed class PerfSettings
{
    private volatile int _delayMs;
    private volatile int _jitterMs;

    public PerfSettings(IConfiguration configuration)
    {
        _delayMs = Math.Max(0, configuration.GetValue("Perf:DelayMs", 0));
        _jitterMs = Math.Max(0, configuration.GetValue("Perf:JitterMs", 0));
        Profile = configuration["Seed:Profile"] ?? "Demo";
    }

    /// <summary>Fixed delay added to every Scheduler request, in milliseconds.</summary>
    public int DelayMs => _delayMs;

    /// <summary>Random ± variation around <see cref="DelayMs"/>, in milliseconds; makes responses arrive out of order.</summary>
    public int JitterMs => _jitterMs;

    /// <summary>The data profile currently loaded.</summary>
    public string Profile { get; set; }

    public void SetDelay(int delayMs, int jitterMs)
    {
        _delayMs = Math.Max(0, delayMs);
        _jitterMs = Math.Max(0, jitterMs);
    }

    /// <summary>Delay for one request: DelayMs ± JitterMs, never below zero.</summary>
    public int NextDelay()
    {
        var delay = _delayMs;
        var jitter = _jitterMs;
        return jitter == 0 ? delay : Math.Max(0, delay + Random.Shared.Next(-jitter, jitter + 1));
    }
}

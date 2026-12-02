using System.Diagnostics;
using System.Globalization;

namespace SchedulerService.Api.Perf;

/// <summary>Per-request timings and counts, written to the Server-Timing header and the request log.</summary>
public static class PerfMetrics
{
    private const string TimingsKey = "perf.timings";
    private const string CountKey = "perf.events";

    public static void AddTiming(HttpContext context, string name, TimeSpan elapsed)
    {
        if (context.Items[TimingsKey] is not List<(string Name, double Ms)> timings)
        {
            timings = [];
            context.Items[TimingsKey] = timings;
        }
        timings.Add((name, elapsed.TotalMilliseconds));
    }

    /// <summary>Runs <paramref name="action"/> and records its duration under <paramref name="name"/>.</summary>
    public static async Task<T> TimeAsync<T>(HttpContext context, string name, Func<Task<T>> action)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            return await action();
        }
        finally
        {
            AddTiming(context, name, Stopwatch.GetElapsedTime(started));
        }
    }

    public static void SetEventCount(HttpContext context, int count) => context.Items[CountKey] = count;

    public static int? GetEventCount(HttpContext context) => context.Items[CountKey] as int?;

    public static IReadOnlyList<(string Name, double Ms)> GetTimings(HttpContext context)
        => context.Items[TimingsKey] as List<(string Name, double Ms)> ?? [];

    public static string Format(double ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);
}

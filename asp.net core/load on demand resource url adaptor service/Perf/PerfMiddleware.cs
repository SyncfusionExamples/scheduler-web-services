using System.Diagnostics;

namespace SchedulerService.Api.Perf;

/// <summary>
/// For Scheduler requests (/api/scheduler/events...): adds the configured delay and jitter, writes a Server-Timing
/// header (delay, query or save, app) and an X-Event-Count header (events returned or saved), and logs one line per
/// request with the event count and server time.
/// CORS preflight requests are answered earlier by the CORS middleware and are never delayed.
/// </summary>
public sealed class PerfMiddleware(RequestDelegate next, PerfSettings settings, ILogger<PerfMiddleware> logger)
{
    private static readonly PathString SchedulerPath = new("/api/scheduler/events");

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments(SchedulerPath) || HttpMethods.IsOptions(context.Request.Method))
        {
            await next(context);
            return;
        }

        var started = Stopwatch.GetTimestamp();

        var delay = settings.NextDelay();
        if (delay > 0)
        {
            await Task.Delay(delay, context.RequestAborted);
            PerfMetrics.AddTiming(context, "delay", TimeSpan.FromMilliseconds(delay));
        }

        context.Response.OnStarting(() =>
        {
            // "app" = total server time until the response starts (includes delay and query, not JSON writing).
            var parts = PerfMetrics.GetTimings(context)
                .Select(t => $"{t.Name};dur={PerfMetrics.Format(t.Ms)}")
                .Append($"app;dur={PerfMetrics.Format(Stopwatch.GetElapsedTime(started).TotalMilliseconds)}");
            context.Response.Headers["Server-Timing"] = string.Join(", ", parts);
            context.Response.Headers["Timing-Allow-Origin"] = "*";
            if (PerfMetrics.GetEventCount(context) is { } count)
            {
                context.Response.Headers["X-Event-Count"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            return Task.CompletedTask;
        });

        await next(context);

        if (logger.IsEnabled(LogLevel.Information))
        {
            var query = PerfMetrics.GetTimings(context).FirstOrDefault(t => t.Name == "query").Ms;
            logger.LogInformation(
                "{Method} {Path} -> {Status}: {Events} events, query {QueryMs} ms, total {TotalMs} ms (incl. delay {DelayMs} ms and JSON)",
                context.Request.Method,
                context.Request.Path.Value,
                context.Response.StatusCode,
                PerfMetrics.GetEventCount(context),
                PerfMetrics.Format(query),
                PerfMetrics.Format(Stopwatch.GetElapsedTime(started).TotalMilliseconds),
                delay);
        }
    }
}

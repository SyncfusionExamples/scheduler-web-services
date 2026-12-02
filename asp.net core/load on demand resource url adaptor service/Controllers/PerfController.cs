using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SchedulerService.Api.Data;
using SchedulerService.Api.Perf;
using SchedulerService.Api.Services;

namespace SchedulerService.Api.Controllers;

/// <summary>
/// Test controls: data profile, added delay and jitter. Available in every environment, like the other endpoints:
/// this service is a development and test backend.
/// </summary>
[ApiController]
[Route("api/perf")]
[Produces("application/json")]
public sealed class PerfController(
    PerfSettings settings,
    SchedulerDbContext db,
    EventIdAllocator idAllocator,
    EventSpanTracker spanTracker,
    IConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<PerfController> logger) : ControllerBase
{
    /// <summary>The data profiles that can be loaded, smallest first.</summary>
    [HttpGet("profiles")]
    public IActionResult GetProfiles()
        => Ok(PerfProfile.All.Select(p => new { p.Name, p.Departments, p.Teams, p.Agents, p.ApproximateEvents }));

    /// <summary>Current profile, delay, jitter and row counts.</summary>
    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings(CancellationToken cancellationToken)
    {

        return Ok(new
        {
            settings.Profile,
            settings.DelayMs,
            settings.JitterMs,
            Events = await db.ScheduleEvents.CountAsync(cancellationToken),
            Resources = await db.Resources.CountAsync(cancellationToken),
        });
    }

    /// <summary>Changes the delay and jitter added to every Scheduler request, e.g. { "DelayMs": 150, "JitterMs": 100 }.</summary>
    [HttpPut("settings")]
    public IActionResult UpdateSettings([FromBody] PerfSettingsUpdate update)
    {

        settings.SetDelay(update.DelayMs ?? settings.DelayMs, update.JitterMs ?? settings.JitterMs);
        return Ok(new { settings.Profile, settings.DelayMs, settings.JitterMs });
    }

    /// <summary>Deletes all data and generates a profile: Demo, S, M or L. Saves wait until it finishes.</summary>
    [HttpPost("seed")]
    public async Task<IActionResult> Seed([FromQuery] string profile, CancellationToken cancellationToken)
    {

        var perfProfile = PerfProfile.Parse(profile);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(configuration["Seed:TimeZone"] ?? "Asia/Kolkata");
        SeedResult? result = null;
        await EventService.RunExclusiveAsync(async () =>
        {
            result = await SeedData.ReplaceAsync(db, perfProfile, zone, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
            idAllocator.Reset();
            spanTracker.Reset(result.MaxEventSpan);
            settings.Profile = perfProfile.Name;
        }, cancellationToken);

        logger.LogInformation("Loaded profile {Profile}: {Resources} resources, {Events} events in {Seconds:0.0} s",
            result!.Profile, result.Resources, result.Events, result.Seconds);
        return Ok(result);
    }
}

public sealed record PerfSettingsUpdate(int? DelayMs, int? JitterMs);

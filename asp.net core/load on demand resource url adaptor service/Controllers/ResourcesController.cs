using Microsoft.AspNetCore.Mvc;
using SchedulerService.Api.Models;
using SchedulerService.Api.Services;

namespace SchedulerService.Api.Controllers;

/// <summary>
/// Resource lists for the Scheduler's <c>resources</c> data sources, one level at a time.
/// Accepts GET and POST because a DataManager with UrlAdaptor reads with POST.
/// </summary>
[ApiController]
[Route("api/scheduler/resources")]
[Produces("application/json")]
public sealed class ResourcesController(IEventService eventService) : ControllerBase
{
    /// <param name="level">1 = ResourceID1 (department), 2 = ResourceID2 (team), 3 = ResourceID3 (agent). Omit for all.</param>
    [AcceptVerbs("GET", "POST")]
    [ProducesResponseType<List<Resource>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<Resource>>> Get([FromQuery] int? level, CancellationToken cancellationToken)
        => await eventService.GetResourcesAsync(level, cancellationToken);
}

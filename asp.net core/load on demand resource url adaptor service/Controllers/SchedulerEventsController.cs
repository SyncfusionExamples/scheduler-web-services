using Microsoft.AspNetCore.Mvc;
using SchedulerService.Api.Contracts;
using SchedulerService.Api.Infrastructure;
using SchedulerService.Api.Models;
using SchedulerService.Api.Perf;
using SchedulerService.Api.Services;

namespace SchedulerService.Api.Controllers;

/// <summary>
/// Endpoints for the Syncfusion Scheduler DataManager with UrlAdaptor:
/// <c>url</c> = POST api/scheduler/events, <c>crudUrl</c> = POST api/scheduler/events/batch.
/// </summary>
[ApiController]
[Route("api/scheduler/events")]
[Produces("application/json")]
public sealed class SchedulerEventsController(IEventService eventService) : ControllerBase
{
    /// <summary>
    /// Load on demand: events for the active view range. StartDate and EndDate are the first and last visible days;
    /// EndDate may equal StartDate (Day view).
    /// </summary>
    [HttpPost]
    [ProducesResponseType<List<ScheduleEvent>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Load([FromBody] LoadRequest request, CancellationToken cancellationToken)
    {
        var (start, end) = request.ResolveRange();

        var resourceIds = request.ResolveResourceIds();
        var events = await PerfMetrics.TimeAsync(HttpContext, "query",
            () => eventService.GetRangeAsync(start, end, resourceIds, cancellationToken));
        PerfMetrics.SetEventCount(HttpContext, events.Count);

        return request.RequiresCounts
            ? Ok(new { result = events, count = events.Count })
            : Ok(events);
    }

    /// <summary>CRUD: insert, update, remove or batch (added / changed / deleted).</summary>
    [HttpPost("batch")]
    [ProducesResponseType<BatchResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Crud([FromBody] CrudRequest request, CancellationToken cancellationToken)
    {
        var action = request.ResolveAction();
        var changes = request.ToChanges();
        var result = await PerfMetrics.TimeAsync(HttpContext, "save",
            () => eventService.SaveAsync(changes, cancellationToken));
        PerfMetrics.SetEventCount(HttpContext,
            result.AddedRecords.Count + result.ChangedRecords.Count + result.DeletedRecords.Count);

        return action switch
        {
            CrudAction.Insert => Ok(result.AddedRecords[0]),
            CrudAction.Update => Ok(result.ChangedRecords[0]),
            CrudAction.Remove => Ok(result.DeletedRecords[0]),
            _ => Ok(result),
        };
    }

    /// <summary>A single event by Id (for debugging).</summary>
    [HttpGet("{id:int}")]
    [ProducesResponseType<ScheduleEvent>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(int id, CancellationToken cancellationToken)
        => await eventService.GetByIdAsync(id, cancellationToken) is { } item
            ? Ok(item)
            : throw new EventNotFoundException(id);
}

namespace SchedulerService.Api.Infrastructure;

/// <summary>Base type for errors that map to an HTTP status and an RFC 7807 ProblemDetails body.</summary>
public abstract class SchedulerException(string message, int statusCode, string title) : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    public string Title { get; } = title;
}

/// <summary>400: the request is invalid (missing dates, EndTime before StartTime, unknown RecurrenceID, ...).</summary>
public sealed class SchedulerValidationException(string message)
    : SchedulerException(message, StatusCodes.Status400BadRequest, "Invalid scheduler request");

/// <summary>404: an event to update or remove does not exist (or has a temporary client key, so was never saved).</summary>
public sealed class EventNotFoundException(string id)
    : SchedulerException($"Event {id} was not found.", StatusCodes.Status404NotFound, "Event not found")
{
    public EventNotFoundException(int id) : this(id.ToString(System.Globalization.CultureInfo.InvariantCulture))
    {
    }
}

/// <summary>409: an attempt to change or delete an event marked IsReadOnly.</summary>
public sealed class EventReadOnlyException(int id)
    : SchedulerException($"Event {id} is read-only and cannot be changed or deleted.", StatusCodes.Status409Conflict, "Event is read-only");

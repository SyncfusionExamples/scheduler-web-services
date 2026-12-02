using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace SchedulerService.Api.Infrastructure;

/// <summary>Turns <see cref="SchedulerException"/> into a ProblemDetails response with the matching status code.</summary>
public sealed class SchedulerExceptionHandler(IProblemDetailsService problemDetailsService) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not SchedulerException schedulerException)
        {
            return false;
        }

        httpContext.Response.StatusCode = schedulerException.StatusCode;
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = schedulerException.StatusCode,
                Title = schedulerException.Title,
                Detail = schedulerException.Message,
            },
        });
    }
}

using Scalar.AspNetCore;

namespace SchedulerService.Api.Infrastructure;

public static class OpenApiSetup
{
    public static IServiceCollection AddSchedulerOpenApi(this IServiceCollection services)
    {
        services.AddOpenApi();
        return services;
    }

    /// <summary>Development only: OpenAPI document at /openapi/v1.json and the Scalar UI at /scalar.</summary>
    public static WebApplication MapSchedulerOpenApi(this WebApplication app)
    {
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.MapScalarApiReference();
        }
        return app;
    }
}

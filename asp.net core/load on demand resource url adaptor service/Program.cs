using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SchedulerService.Api.Data;
using SchedulerService.Api.Infrastructure;
using SchedulerService.Api.Perf;
using SchedulerService.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// PascalCase JSON (matches the Scheduler's default field names), UTC dates with a "Z" suffix, null fields omitted.
var omitNullFields = builder.Configuration.GetValue("Json:OmitNullFields", true);
builder.Services
    .AddControllers()
    .AddJsonOptions(options => SchedulerJson.Configure(options.JsonSerializerOptions, omitNullFields));

// Week and month views can return several MB of JSON. Gzip is listed first so browsers (which accept both
// equally) get it: on JSON written in flushed chunks it compresses about 16x, while Brotli at a fast level
// manages only about 7x. Enabled for HTTPS too: the responses carry no secrets, so BREACH does not apply.
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<GzipCompressionProvider>();
    options.Providers.Add<BrotliCompressionProvider>();
});
builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Optimal);
builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);

// Database:Provider = InMemory (EF Core in-memory, no indexes) or Sqlite (SQLite held in memory, with real indexes).
var databaseName = builder.Configuration["Database:Name"] ?? "SchedulerDb";
var useSqlite = string.Equals(builder.Configuration["Database:Provider"], "Sqlite", StringComparison.OrdinalIgnoreCase);
if (useSqlite)
{
    // A named, shared-cache in-memory database lives as long as one connection to it is open. This connection is
    // opened here and kept for the life of the app; every DbContext opens its own connection to the same database.
    var connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = databaseName,
        Mode = SqliteOpenMode.Memory,
        Cache = SqliteCacheMode.Shared,
    }.ToString();
    var keepAlive = new SqliteConnection(connectionString);
    keepAlive.Open();
    builder.Services.AddSingleton(keepAlive);
    builder.Services.AddDbContext<SchedulerDbContext>(options =>
        options.UseSqlite(connectionString).AddInterceptors(new SqlitePragmaInterceptor()));
}
else
{
    builder.Services.AddDbContext<SchedulerDbContext>(options => options.UseInMemoryDatabase(databaseName));
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<EventIdAllocator>();
builder.Services.AddSingleton<EventSpanTracker>();
builder.Services.AddSingleton<PerfSettings>();
builder.Services.AddScoped<IEventService, EventService>();

builder.Services.AddExceptionHandler<SchedulerExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();

// Entries may use a wildcard subdomain, e.g. "https://*.webcontainer.io" for StackBlitz previews.
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddPolicy("Scheduler", policy =>
    policy.WithOrigins(allowedOrigins)
        .SetIsOriginAllowedToAllowWildcardSubdomains()
        .AllowAnyHeader()
        .AllowAnyMethod()
        .WithExposedHeaders("Server-Timing", "X-Event-Count")));

builder.Services.AddSchedulerOpenApi();

var app = builder.Build();

app.UseResponseCompression();
app.UseExceptionHandler();
app.UseCors("Scheduler");
app.UseMiddleware<PerfMiddleware>();

app.MapSchedulerOpenApi();
app.MapControllers();
app.MapHealthChecks("/health");

using (var scope = app.Services.CreateScope())
{
    // Creates the tables and indexes (SQLite); a no-op for the EF in-memory provider.
    await scope.ServiceProvider.GetRequiredService<SchedulerDbContext>().Database.EnsureCreatedAsync();
}

// The database starts empty, so the longest event is zero until data is loaded or saved.
app.Services.GetRequiredService<EventSpanTracker>().Reset(TimeSpan.Zero);

if (app.Configuration.GetValue("Seed:Enabled", true))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<SchedulerDbContext>();
    var zone = TimeZoneInfo.FindSystemTimeZoneById(app.Configuration["Seed:TimeZone"] ?? "Asia/Kolkata");
    var profile = PerfProfile.Parse(app.Configuration["Seed:Profile"]);
    var seeded = await SeedData.InitializeAsync(db, profile, zone, TimeProvider.System.GetUtcNow().UtcDateTime);
    if (seeded is not null)
    {
        app.Services.GetRequiredService<EventSpanTracker>().Reset(seeded.MaxEventSpan);
        app.Logger.LogInformation("Loaded profile {Profile} into {Provider}: {Resources} resources, {Events} events in {Seconds:0.0} s",
            seeded.Profile, useSqlite ? "SQLite (in memory)" : "EF in-memory", seeded.Resources, seeded.Events, seeded.Seconds);
    }
}

app.Run();

/// <summary>Exposed for integration tests (WebApplicationFactory).</summary>
public partial class Program;

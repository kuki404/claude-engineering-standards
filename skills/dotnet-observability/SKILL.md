---
name: dotnet-observability
description: Use for logging, tracing, metrics, health checks, and error handling in a .NET backend — OpenTelemetry setup, ProblemDetails, structured logging, or "how do I make this observable" questions.
---

# Observability

## Shared `ServiceDefaults` project

OpenTelemetry, health checks, and service discovery wiring belong in one project
referenced by every service in the solution — not repeated per-service:

```csharp
public static class Extensions
{
    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        builder.ConfigureOpenTelemetry();
        builder.AddDefaultHealthChecks();
        builder.Services.AddServiceDiscovery();
        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            http.AddStandardResilienceHandler();
            http.AddServiceDiscovery();
        });
        return builder;
    }
}
```

## OpenTelemetry: traces, metrics, logs

```csharp
builder.Logging.AddOpenTelemetry(logging =>
{
    logging.IncludeFormattedMessage = true;
    logging.IncludeScopes = true;
});

builder.Services.AddOpenTelemetry()
    .WithMetrics(m => m.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddRuntimeInstrumentation())
    .WithTracing(t => t
        .AddSource(builder.Environment.ApplicationName)
        .AddAspNetCoreInstrumentation(o => o.Filter = ctx =>
            !ctx.Request.Path.StartsWithSegments("/health/ready") &&
            !ctx.Request.Path.StartsWithSegments("/health/alive"))
        .AddHttpClientInstrumentation());
```

Filter health check requests out of tracing — they run every few seconds and add
nothing but noise to trace volume.

## Custom spans around EF Core / cache operations

```csharp
private static readonly ActivitySource ActivitySource = new("TemplateApp.Api");

using var activity = ActivitySource.StartActivity("items.get-by-id");
activity?.SetTag("item.id", id);
```

Register the source name with `.AddSource("TemplateApp.Api")` in the tracing setup
above so these custom spans actually get exported.

## Structured logging with `LoggerMessage` on hot paths

Interpolated-string logging (`logger.LogInformation($"...")`) allocates and formats
even when the log level is disabled. Source-generated `LoggerMessage` methods skip
that cost and give compile-time checked templates:

```csharp
public static partial class Log
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Created item {ItemId} with price {Price}")]
    public static partial void ItemCreated(this ILogger logger, Guid itemId, decimal price);
}
```

```csharp
logger.ItemCreated(item.Id, item.Price);
```

Reserve plain `LogInformation` calls for genuinely low-frequency paths (startup,
rare error branches) where the allocation cost doesn't matter.

## Health checks: liveness vs readiness

Two distinct endpoints with two distinct meanings — collapsing them into one means
a dead dependency (say, the database) either falsely kills a healthy process
(liveness) or falsely keeps a broken one in the load balancer rotation (readiness):

```csharp
app.MapHealthChecks("/health/alive", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live")
}).AllowAnonymous();

app.MapHealthChecks("/health/ready").AllowAnonymous(); // all checks, including DB
```

```csharp
builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"])
    .AddNpgSql(connectionString, tags: ["ready"]);
```

`/health/alive` should only ever check "is this process running" (the `self` check) —
adding the database to liveness means a transient DB blip restarts a perfectly
healthy process. `/health/ready` is where dependency checks (database, cache, message
broker) belong — a service isn't ready for traffic if its database is unreachable, but
that's a routing decision, not a reason to kill the process.

## Global error handling: `IExceptionHandler` + ProblemDetails

```csharp
public class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var traceId = Activity.Current?.TraceId.ToString();

        logger.LogError(exception, "Unhandled exception. TraceId: {TraceId}", traceId);

        await Results.Problem(
            title: "An error occurred while processing your request.",
            statusCode: StatusCodes.Status500InternalServerError,
            extensions: new Dictionary<string, object?> { ["traceId"] = traceId }
        ).ExecuteAsync(httpContext);

        return true;
    }
}
```

```csharp
builder.Services.AddProblemDetails().AddExceptionHandler<GlobalExceptionHandler>();
app.UseExceptionHandler();
app.UseStatusCodePages();
```

Return the `traceId`, never the exception message or stack trace, in the response
body — those belong in the log, not in something an external caller can read.

## Redacting sensitive data in HTTP logging

```csharp
builder.Services.AddHttpLogging(options =>
{
    options.LoggingFields = HttpLoggingFields.RequestMethod | HttpLoggingFields.RequestPath
                           | HttpLoggingFields.ResponseStatusCode | HttpLoggingFields.Duration;
    options.CombineLogs = true;
});
```

Log method/path/status/duration by default — not headers or bodies, which is where
tokens, cookies, and PII end up. Add specific headers back explicitly and deliberately
(e.g. `X-Correlation-Id`) only when needed, never `Authorization`.

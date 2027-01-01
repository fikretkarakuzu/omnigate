using OmniGate.Application.Telemetry;
using OmniGate.Domain.Entities;

namespace OmniGate.Api.Middleware;

/// <summary>Endpoint metadata: requests to this endpoint are recorded as <see cref="RequestLog"/>.</summary>
public sealed class RecordsTelemetry;

/// <summary>
/// Records how each request ended. Must wrap <see cref="GatewayErrorMiddleware"/>, which decides the final
/// status. Unauthenticated requests are not recorded: they belong to no client, and logging them would let
/// anyone fill the database.
/// </summary>
public sealed class RequestTelemetryMiddleware(RequestDelegate next, IRequestTelemetry telemetry, TimeProvider clock)
{
    public async Task InvokeAsync(HttpContext context, RequestTrace trace)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<RecordsTelemetry>() is null)
        {
            await next(context);
            return;
        }

        var startedAt = clock.GetUtcNow();
        var start = clock.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            if (context.Features.Get<ClientApiKey>() is { } client)
            {
                telemetry.Record(trace.Complete(
                    client.Id, context.Response.StatusCode, startedAt, clock.GetElapsedTime(start)));
            }
        }
    }
}

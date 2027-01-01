using OmniGate.Api.Middleware;
using OmniGate.Application.Chat;
using OmniGate.Application.Providers;
using OmniGate.Application.Routing;
using OmniGate.Application.Telemetry;

namespace OmniGate.Api.Endpoints;

/// <summary>The OpenAI-compatible surface under <c>/v1</c>.</summary>
public static class OpenAiEndpoints
{
    /// <summary>Makes the mock provider simulate a 429 or 500. Other providers ignore it.</summary>
    public const string MockFaultHeader = "X-OmniGate-Mock-Fault";

    /// <summary>
    /// On a request, <c>true</c> allows caching at any temperature. On a response, <c>HIT</c> or <c>MISS</c>;
    /// absent when the request was not eligible for caching.
    /// </summary>
    public const string CacheHeader = "X-OmniGate-Cache";

    public static void MapOpenAiEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/chat/completions", CompleteChatAsync).WithMetadata(new RecordsTelemetry());
        app.MapGet("/v1/models", ListModelsAsync);
    }

    private static async Task CompleteChatAsync(HttpContext context, ChatCompletionService chat, RequestTrace trace)
    {
        var cancellationToken = context.RequestAborted;
        var request = await ChatCompletionRequest.ParseAsync(context.Request.Body, cancellationToken);
        var mockFault = context.Request.Headers[MockFaultHeader].FirstOrDefault();
        var cacheRequested = bool.TryParse(context.Request.Headers[CacheHeader], out var requested) && requested;

        var result = await chat.SendAsync(request, cacheRequested, mockFault, cancellationToken);
        using var upstream = result.Response;
        if (result.Cache != CacheStatus.NotUsed)
        {
            context.Response.Headers[CacheHeader] = result.Cache == CacheStatus.Hit ? "HIT" : "MISS";
        }

        // A cached answer reports the usage of the original call, which was already recorded.
        var inspector = result.Cache == CacheStatus.Hit ? null : new ResponseInspector(trace, IsEventStream(upstream));
        await WriteAsync(context.Response, upstream, inspector, cancellationToken);

        // End the response first, so the client does not wait for the telemetry to be read out of it.
        await context.Response.CompleteAsync();
        inspector?.Complete();
    }

    private static bool IsEventStream(ProviderResponse response) =>
        response.ContentType.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase);

    private static async Task WriteAsync(
        HttpResponse response, ProviderResponse upstream, ResponseInspector? inspector, CancellationToken cancellationToken)
    {
        response.StatusCode = upstream.StatusCode;
        response.ContentType = upstream.ContentType;
        if (upstream.RetryAfter is not null)
        {
            response.Headers.RetryAfter = upstream.RetryAfter;
        }

        var isEventStream = IsEventStream(upstream);
        if (isEventStream)
        {
            response.Headers.CacheControl = "no-cache";
            response.Headers["X-Accel-Buffering"] = "no"; // stops nginx from holding events back
        }

        await foreach (var chunk in upstream.Body.WithCancellation(cancellationToken))
        {
            await response.Body.WriteAsync(chunk, cancellationToken);
            if (isEventStream)
            {
                await response.Body.FlushAsync(cancellationToken);
            }

            inspector?.Append(chunk.Span);
        }
    }

    private static async Task<IResult> ListModelsAsync(IGatewayStore store, CancellationToken cancellationToken)
    {
        var models = await store.ListModelsAsync(cancellationToken);
        return Results.Ok(new
        {
            @object = "list",
            data = models.Select(m => new
            {
                id = m.Id,
                @object = "model",
                created = m.CreatedAt.ToUnixTimeSeconds(),
                owned_by = "omnigate",
            }),
        });
    }
}

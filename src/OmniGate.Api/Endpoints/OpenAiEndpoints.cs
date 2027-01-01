using OmniGate.Application.Chat;
using OmniGate.Application.Providers;
using OmniGate.Application.Routing;

namespace OmniGate.Api.Endpoints;

/// <summary>The OpenAI-compatible surface under <c>/v1</c>.</summary>
public static class OpenAiEndpoints
{
    /// <summary>Makes the mock provider simulate a 429 or 500. Other providers ignore it.</summary>
    public const string MockFaultHeader = "X-OmniGate-Mock-Fault";

    public static void MapOpenAiEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/chat/completions", CompleteChatAsync);
        app.MapGet("/v1/models", ListModelsAsync);
    }

    private static async Task CompleteChatAsync(HttpContext context, ChatCompletionService chat)
    {
        var cancellationToken = context.RequestAborted;
        var request = await ChatCompletionRequest.ParseAsync(context.Request.Body, cancellationToken);
        var mockFault = context.Request.Headers[MockFaultHeader].FirstOrDefault();

        using var upstream = await chat.SendAsync(request, mockFault, cancellationToken);
        await WriteAsync(context.Response, upstream, cancellationToken);
    }

    private static async Task WriteAsync(HttpResponse response, ProviderResponse upstream, CancellationToken cancellationToken)
    {
        response.StatusCode = upstream.StatusCode;
        response.ContentType = upstream.ContentType;
        if (upstream.RetryAfter is not null)
        {
            response.Headers.RetryAfter = upstream.RetryAfter;
        }

        var isEventStream = upstream.ContentType.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase);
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

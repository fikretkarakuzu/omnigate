using System.Buffers;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Options;
using OmniGate.Application.Caching;
using OmniGate.Application.Errors;
using OmniGate.Application.Providers;
using OmniGate.Application.Routing;
using OmniGate.Application.Telemetry;

namespace OmniGate.Application.Chat;

/// <summary>Answers chat completions from the prompt cache when allowed, otherwise from a provider.</summary>
public sealed class ChatCompletionService(
    IPromptCache cache,
    ProviderRouter router,
    RequestTrace trace,
    IOptions<PromptCacheOptions> cacheOptions)
{
    /// <param name="cacheRequested">Allows caching even though the request is not deterministic.</param>
    /// <exception cref="GatewayException">No provider can serve the model.</exception>
    public async Task<ChatCompletionResult> SendAsync(
        ChatCompletionRequest request,
        bool cacheRequested,
        string? mockFault,
        CancellationToken cancellationToken)
    {
        trace.Model = request.Model;
        trace.IsStreaming = request.IsStreaming;
        if (request.IsStreaming || !(request.IsDeterministic || cacheRequested))
        {
            return new(await router.SendAsync(request, mockFault, cancellationToken), CacheStatus.NotUsed);
        }

        var key = request.ComputeCacheKey();
        if (await cache.GetAsync(key, cancellationToken) is { } cached)
        {
            trace.IsCacheHit = true;
            return new(ProviderResponse.FromBytes(200, cached), CacheStatus.Hit);
        }

        var response = await router.SendAsync(request, mockFault, cancellationToken);
        var isCacheable = response.StatusCode == 200
            && response.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase);
        return new(isCacheable ? StoreWhenComplete(key, response) : response, CacheStatus.Miss);
    }

    private ProviderResponse StoreWhenComplete(string key, ProviderResponse response) =>
        new(response.StatusCode, response.ContentType, CopyToCacheAsync(key, response.Body), response.RetryAfter, owner: response);

    /// <summary>Relays the body and stores a copy once all of it has arrived. A broken body throws and is not stored.</summary>
    private async IAsyncEnumerable<ReadOnlyMemory<byte>> CopyToCacheAsync(
        string key,
        IAsyncEnumerable<ReadOnlyMemory<byte>> body,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var copy = new ArrayBufferWriter<byte>();
        var fits = true;
        await foreach (var chunk in body.WithCancellation(cancellationToken))
        {
            fits = fits && copy.WrittenCount + chunk.Length <= cacheOptions.Value.MaxResponseBytes;
            if (fits)
            {
                copy.Write(chunk.Span);
            }

            yield return chunk;
        }

        if (fits && copy.WrittenCount > 0)
        {
            await cache.SetAsync(key, copy.WrittenSpan.ToArray());
        }
    }
}

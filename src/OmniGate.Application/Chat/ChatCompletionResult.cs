using OmniGate.Application.Providers;

namespace OmniGate.Application.Chat;

public sealed record ChatCompletionResult(ProviderResponse Response, CacheStatus Cache);

public enum CacheStatus
{
    /// <summary>The request was not eligible for caching, so the cache was not consulted.</summary>
    NotUsed,
    Miss,
    Hit,
}

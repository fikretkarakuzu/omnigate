namespace OmniGate.Application.RateLimiting;

/// <summary>Sliding-window limiter whose state is shared by every gateway instance.</summary>
public interface IRateLimiter
{
    /// <summary>
    /// Admits the request if fewer than <paramref name="limit"/> were admitted for the subject during the
    /// preceding <paramref name="window"/>. Rejected requests do not count, so a client that keeps retrying
    /// still recovers.
    /// </summary>
    Task<RateLimitDecision> TryAcquireAsync(
        string subject, int limit, TimeSpan window, CancellationToken cancellationToken);
}

/// <param name="RetryAfter">Time until the next request can be admitted; zero when this one was.</param>
public readonly record struct RateLimitDecision(bool IsAllowed, TimeSpan RetryAfter);

using OmniGate.Application.RateLimiting;
using StackExchange.Redis;

namespace OmniGate.Infrastructure.Redis;

/// <summary>Keeps one sorted-set entry per admitted request, scored by its arrival time.</summary>
public sealed class RedisRateLimiter(FailOpenRedis redis) : IRateLimiter
{
    // A script runs atomically, so concurrent requests cannot both take the last slot. Redis' own clock is used
    // because gateway instances may disagree on the time. Returns 0 if admitted, else microseconds to wait.
    private const string Script = """
        local time = redis.call('TIME')
        local now = time[1] * 1000000 + time[2]
        local limit = tonumber(ARGV[1])
        local window = tonumber(ARGV[2])

        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', now - window)
        local count = redis.call('ZCARD', KEYS[1])
        if count < limit then
            redis.call('ZADD', KEYS[1], now, ARGV[3])
            redis.call('PEXPIRE', KEYS[1], math.ceil(window / 1000))
            return 0
        end

        -- A slot frees up when this entry leaves the window. It is not the oldest one if the limit was lowered.
        local blocking = redis.call('ZRANGE', KEYS[1], count - limit, count - limit, 'WITHSCORES')
        if #blocking == 0 then
            return window
        end
        return blocking[2] + window - now
        """;

    public async Task<RateLimitDecision> TryAcquireAsync(
        string subject, int limit, TimeSpan window, CancellationToken cancellationToken)
    {
        var waitMicroseconds = await redis.TryAsync(
            async db => (long)await db.ScriptEvaluateAsync(
                Script,
                [$"omnigate:ratelimit:{subject}"],
                [limit, (long)window.TotalMicroseconds, Guid.NewGuid().ToString("N")]),
            fallback: 0,
            cancellationToken);

        return new RateLimitDecision(waitMicroseconds == 0, TimeSpan.FromMicroseconds(waitMicroseconds));
    }
}

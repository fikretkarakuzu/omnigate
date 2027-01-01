using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace OmniGate.Infrastructure.Redis;

/// <summary>
/// Runs Redis commands so that an outage costs the gateway its limits, cache and cooldowns, but never its
/// ability to serve requests.
/// </summary>
public sealed class FailOpenRedis(IConnectionMultiplexer redis, ILogger<FailOpenRedis> logger)
{
    /// <returns>The command's result, or <paramref name="fallback"/> if Redis is unavailable.</returns>
    public async Task<T> TryAsync<T>(
        Func<IDatabase, Task<T>> command, T fallback, CancellationToken cancellationToken = default)
    {
        try
        {
            return await command(redis.GetDatabase()).WaitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            logger.LogWarning(ex, "Redis is unavailable; continuing without it");
            return fallback;
        }
    }
}

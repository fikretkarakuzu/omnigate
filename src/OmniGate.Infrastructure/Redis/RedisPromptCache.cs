using Microsoft.Extensions.Options;
using OmniGate.Application.Caching;

namespace OmniGate.Infrastructure.Redis;

public sealed class RedisPromptCache(FailOpenRedis redis, IOptions<PromptCacheOptions> options) : IPromptCache
{
    public Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken) =>
        redis.TryAsync<byte[]?>(async db => await db.StringGetAsync(RedisKey(key)), fallback: null, cancellationToken);

    public Task SetAsync(string key, byte[] response) =>
        redis.TryAsync(db => db.StringSetAsync(RedisKey(key), response, options.Value.Ttl), fallback: false);

    private static string RedisKey(string key) => $"omnigate:cache:{key}";
}

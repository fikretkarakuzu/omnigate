using OmniGate.Application.Routing;
using OmniGate.Domain.Enums;
using StackExchange.Redis;

namespace OmniGate.Infrastructure.Redis;

/// <summary>
/// A resting key is a Redis key with a TTL, so it returns to rotation by itself when the TTL ends. Its value
/// is the status code that caused the cooldown.
/// </summary>
public sealed class RedisKeyPoolState(FailOpenRedis redis) : IKeyPoolState
{
    private static readonly IReadOnlyDictionary<Guid, TimeSpan> None = new Dictionary<Guid, TimeSpan>();

    public Task<IReadOnlyDictionary<Guid, TimeSpan>> GetCooldownsAsync(
        IReadOnlyCollection<Guid> providerKeyIds, CancellationToken cancellationToken) =>
        redis.TryAsync<IReadOnlyDictionary<Guid, TimeSpan>>(
            async db =>
            {
                // Issued together, so they share one round trip.
                var cooldowns = await Task.WhenAll(providerKeyIds.Select(async id =>
                    (Id: id, Remaining: await db.KeyTimeToLiveAsync(CooldownKey(id)))));
                return cooldowns
                    .Where(c => c.Remaining is not null)
                    .ToDictionary(c => c.Id, c => c.Remaining!.Value);
            },
            fallback: None,
            cancellationToken);

    public Task StartCooldownAsync(Guid providerKeyId, TimeSpan duration, int statusCode) =>
        redis.TryAsync(db => db.StringSetAsync(CooldownKey(providerKeyId), statusCode, duration), fallback: false);

    public Task<long> NextTurnAsync(ProviderType provider, CancellationToken cancellationToken) =>
        redis.TryAsync(
            db => db.StringIncrementAsync($"omnigate:rotation:{provider}"),
            fallback: Random.Shared.NextInt64(),
            cancellationToken);

    private static RedisKey CooldownKey(Guid providerKeyId) => $"omnigate:cooldown:{providerKeyId:N}";
}

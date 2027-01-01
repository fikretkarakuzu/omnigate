using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace OmniGate.Api;

/// <summary>A failed ping surfaces as an exception, which is reported with the registered failure status.</summary>
public sealed class RedisHealthCheck(IConnectionMultiplexer redis) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken)
    {
        await redis.GetDatabase().PingAsync();
        return HealthCheckResult.Healthy();
    }
}

using Microsoft.EntityFrameworkCore;
using OmniGate.Application.Routing;
using OmniGate.Domain.Entities;
using OmniGate.Infrastructure.Persistence;

namespace OmniGate.Api.Admin;

/// <summary>Aggregates the request logs of the last hours.</summary>
public static class StatsEndpoint
{
    private const int MaxHours = 24 * 30;

    public static void MapStatsEndpoint(this IEndpointRouteBuilder admin) => admin.MapGet("/stats", GetAsync);

    private static async Task<IResult> GetAsync(
        OmniGateDbContext db, IKeyPoolState pool, TimeProvider clock, CancellationToken cancellationToken, int hours = 24)
    {
        if (hours is < 1 or > MaxHours)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["hours"] = [$"Must be between 1 and {MaxHours}."],
            });
        }

        // SQL because EF Core cannot translate percentiles. A client hanging up is not a failure of the gateway.
        var since = clock.GetUtcNow().AddHours(-hours);
        var totals = await db.Database.SqlQuery<Totals>($"""
            SELECT count(*) AS "Requests",
                   count(*) FILTER (WHERE "IsCacheHit") AS "CacheHits",
                   count(*) FILTER (WHERE "StatusCode" >= 400 AND "StatusCode" <> {RequestLog.ClientClosedRequest}) AS "Errors",
                   percentile_disc(0.95) WITHIN GROUP (ORDER BY "LatencyMs") AS "P95LatencyMs"
            FROM request_logs
            WHERE "CreatedAt" >= {since}
            """).SingleAsync(cancellationToken);
        var usage = await db.Database.SqlQuery<KeyUsage>($"""
            SELECT "ProviderKeyId",
                   "Provider",
                   count(*) AS "Requests",
                   count(*) FILTER (WHERE "StatusCode" >= 400 AND "StatusCode" <> {RequestLog.ClientClosedRequest}) AS "Errors",
                   percentile_disc(0.95) WITHIN GROUP (ORDER BY "LatencyMs") AS "P95LatencyMs",
                   coalesce(sum("PromptTokens"), 0) AS "PromptTokens",
                   coalesce(sum("CompletionTokens"), 0) AS "CompletionTokens"
            FROM request_logs
            WHERE "CreatedAt" >= {since} AND "ProviderKeyId" IS NOT NULL
            GROUP BY "ProviderKeyId", "Provider"
            """).ToListAsync(cancellationToken);
        var keys = await db.ProviderKeys.AsNoTracking().ToListAsync(cancellationToken);
        var cooldowns = await pool.GetCooldownsAsync(keys.Select(k => k.Id).ToList(), cancellationToken);

        return Results.Ok(new
        {
            since,
            totalRequests = totals.Requests,
            cacheHits = totals.CacheHits,
            cacheHitRate = Rate(totals.CacheHits, totals.Requests),
            errors = totals.Errors,
            errorRate = Rate(totals.Errors, totals.Requests),
            p95LatencyMs = totals.P95LatencyMs,
            providers = Describe(keys, usage, cooldowns),
        });
    }

    /// <summary>Usage by provider and key: every existing key, plus deleted ones that were used in the period.</summary>
    private static IEnumerable<object> Describe(
        List<ProviderKey> keys, List<KeyUsage> usage, IReadOnlyDictionary<Guid, TimeSpan> cooldowns)
    {
        var existing = keys.ToDictionary(k => k.Id);
        var unused = keys.ExceptBy(usage.Select(u => u.ProviderKeyId), k => k.Id)
            .Select(k => new KeyUsage(k.Id, k.Provider.ToString(), 0, 0, null, 0, 0));
        return usage.Concat(unused)
            .GroupBy(u => u.Provider)
            .OrderBy(provider => provider.Key)
            .Select(provider => new
            {
                provider = provider.Key,
                requests = provider.Sum(u => u.Requests),
                errors = provider.Sum(u => u.Errors),
                promptTokens = provider.Sum(u => u.PromptTokens),
                completionTokens = provider.Sum(u => u.CompletionTokens),
                keys = provider
                    .Select(u => (Usage: u, Key: existing.GetValueOrDefault(u.ProviderKeyId)))
                    .OrderByDescending(x => x.Usage.Requests).ThenBy(x => x.Key?.Name)
                    .Select(x =>
                    {
                        var state = ProviderKeyState.Of(x.Key, cooldowns);
                        return new
                        {
                            id = x.Usage.ProviderKeyId,
                            name = x.Key?.Name,
                            status = state.Status,
                            cooldownSeconds = state.CooldownSeconds,
                            requests = x.Usage.Requests,
                            errors = x.Usage.Errors,
                            p95LatencyMs = x.Usage.P95LatencyMs,
                            promptTokens = x.Usage.PromptTokens,
                            completionTokens = x.Usage.CompletionTokens,
                        };
                    }),
            });
    }

    private static double Rate(long part, long whole) => whole == 0 ? 0 : (double)part / whole;

    private sealed record Totals(long Requests, long CacheHits, long Errors, int? P95LatencyMs);

    /// <param name="Provider">Name of a <see cref="Domain.Enums.ProviderType"/>; raw SQL results are not converted to enums.</param>
    private sealed record KeyUsage(
        Guid ProviderKeyId, string Provider, long Requests, long Errors, int? P95LatencyMs,
        long PromptTokens, long CompletionTokens);
}

using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OmniGate.Application.Chat;
using OmniGate.Application.Errors;
using OmniGate.Application.Providers;
using OmniGate.Application.Telemetry;
using OmniGate.Domain.Interfaces;

namespace OmniGate.Application.Routing;

/// <summary>
/// Sends a request to one of the model's provider keys. Keys of the best-priority rule share the traffic by
/// weight. A key that answers 429 or 5xx is rested and the next healthy one is tried, moving on to fallback
/// rules when a pool is exhausted.
/// </summary>
public sealed class ProviderRouter(
    IGatewayStore store,
    IKeyPoolState pool,
    ISecretProtector secrets,
    IEnumerable<ILlmProviderAdapter> adapters,
    IOptions<FailoverOptions> options,
    RequestTrace trace,
    TimeProvider clock,
    ILogger<ProviderRouter> logger)
{
    /// <returns>The first success or client error, or the last failure if every attempt failed.</returns>
    /// <exception cref="GatewayException">The model is unknown or has no enabled provider key.</exception>
    public async Task<ProviderResponse> SendAsync(
        ChatCompletionRequest request,
        string? mockFault,
        CancellationToken cancellationToken)
    {
        var untried = await FindRoutesAsync(request.Model, cancellationToken);
        ProviderResponse? failure = null;
        try
        {
            for (var attempt = 0; attempt < options.Value.MaxAttempts && untried.Count > 0; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Read again for every attempt: other requests may have rested more keys while this one waited.
                var cooldowns = await pool.GetCooldownsAsync(
                    untried.Select(r => r.ProviderKeyId).Distinct().ToList(), cancellationToken);
                var healthy = untried.Where(r => !cooldowns.ContainsKey(r.ProviderKeyId)).ToList();
                if (healthy.Count == 0)
                {
                    return failure ?? AllKeysResting(request.Model, cooldowns.Values.Min());
                }

                var route = await PickAsync(healthy, cancellationToken);
                failure?.Dispose();
                failure = null;

                trace.AddUpstreamAttempt(route);
                var adapter = adapters.First(a => a.Supports(route.Provider));
                var response = await adapter.SendAsync(
                    new ProviderRequest(
                        route.Provider,
                        route.ProviderKeyName,
                        secrets.Decrypt(route.EncryptedApiKey),
                        route.BaseUrl,
                        request.ToUpstreamBody(route.UpstreamModel),
                        mockFault),
                    cancellationToken);
                if (response.StatusCode is not (429 or >= 500))
                {
                    return response;
                }

                failure = response;
                untried.RemoveAll(r => r.ProviderKeyId == route.ProviderKeyId);
                await RestAsync(route, response);
            }

            return failure!;
        }
        catch
        {
            failure?.Dispose();
            throw;
        }
    }

    private async Task<List<ProviderRoute>> FindRoutesAsync(string model, CancellationToken cancellationToken)
    {
        var routes = await store.FindRoutesAsync(model, cancellationToken);
        if (routes.Count > 0)
        {
            return [.. routes];
        }

        throw new GatewayException(await store.IsModelConfiguredAsync(model, cancellationToken)
            ? NoProviderAvailable(model)
            : new GatewayError(404, "invalid_request_error", "model_not_found", $"The model '{model}' does not exist."));
    }

    /// <summary>Weighted round-robin among the healthy keys of the best remaining priority.</summary>
    private async Task<ProviderRoute> PickAsync(List<ProviderRoute> healthy, CancellationToken cancellationToken)
    {
        var candidates = healthy.Where(r => r.Priority == healthy[0].Priority).ToList();
        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        var turn = await pool.NextTurnAsync(candidates[0].Provider, cancellationToken);
        var slot = turn % candidates.Sum(r => (long)r.Weight);
        foreach (var candidate in candidates)
        {
            slot -= candidate.Weight;
            if (slot < 0)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("Provider key weights must be positive.");
    }

    private async Task RestAsync(ProviderRoute route, ProviderResponse response)
    {
        var duration = RequestedDelay(response.RetryAfter) ?? options.Value.Cooldown;
        duration = TimeSpan.FromTicks(Math.Clamp(
            duration.Ticks, TimeSpan.TicksPerSecond, options.Value.MaxCooldown.Ticks));

        logger.LogWarning(
            "{Provider} key {KeyName} answered {Status}; resting it for {Cooldown}",
            route.Provider, route.ProviderKeyName, response.StatusCode, duration);
        await pool.StartCooldownAsync(route.ProviderKeyId, duration, response.StatusCode);
    }

    private TimeSpan? RequestedDelay(string? retryAfter) =>
        RetryConditionHeaderValue.TryParse(retryAfter, out var value)
            ? value.Delta ?? value.Date - clock.GetUtcNow()
            : null;

    private static ProviderResponse AllKeysResting(string model, TimeSpan nextHealthyIn) =>
        ProviderResponse.FromError(
            NoProviderAvailable(model),
            retryAfter: Math.Max(1, (int)Math.Ceiling(nextHealthyIn.TotalSeconds)).ToString());

    private static GatewayError NoProviderAvailable(string model) =>
        new(503, "server_error", "no_provider_available", $"No provider is currently available for model '{model}'.");
}

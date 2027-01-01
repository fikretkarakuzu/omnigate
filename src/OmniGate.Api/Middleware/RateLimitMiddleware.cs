using Microsoft.AspNetCore.Http.Features;
using OmniGate.Application.Errors;
using OmniGate.Application.RateLimiting;
using OmniGate.Domain.Entities;

namespace OmniGate.Api.Middleware;

/// <summary>Enforces <see cref="ClientApiKey.RequestsPerMinute"/>. Runs after authentication.</summary>
public sealed class RateLimitMiddleware(RequestDelegate next, IRateLimiter limiter)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var client = context.Features.GetRequiredFeature<ClientApiKey>();
        var decision = await limiter.TryAcquireAsync(
            client.Id.ToString("N"), client.RequestsPerMinute, TimeSpan.FromMinutes(1), context.RequestAborted);
        if (decision.IsAllowed)
        {
            await next(context);
            return;
        }

        var seconds = (int)Math.Ceiling(decision.RetryAfter.TotalSeconds);
        await GatewayErrorMiddleware.WriteAsync(
            context,
            new GatewayError(429, "rate_limit_error", "rate_limit_exceeded",
                $"Rate limit of {client.RequestsPerMinute} requests per minute exceeded. Retry in {seconds}s."),
            retryAfter: seconds.ToString());
    }
}

using System.Net.Http.Headers;
using OmniGate.Application.Errors;
using OmniGate.Application.Routing;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Interfaces;

namespace OmniGate.Api.Middleware;

/// <summary>
/// Requires a usable client key in <c>Authorization: Bearer</c> and exposes the matching
/// <see cref="ClientApiKey"/> as a request feature.
/// </summary>
public sealed class ClientApiKeyMiddleware(RequestDelegate next, IClientKeyService keys, TimeProvider clock)
{
    public async Task InvokeAsync(HttpContext context, IGatewayStore store)
    {
        if (!AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var header)
            || !header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(header.Parameter))
        {
            await RejectAsync(context, "Missing API key. Send it as 'Authorization: Bearer <key>'.");
            return;
        }

        var client = await store.FindClientKeyAsync(keys.Hash(header.Parameter), context.RequestAborted);
        if (client is null || !client.IsUsableAt(clock.GetUtcNow()))
        {
            // One message for unknown, disabled and expired keys, so callers cannot probe which keys exist.
            await RejectAsync(context, "Invalid API key.");
            return;
        }

        context.Features.Set(client);
        await next(context);
    }

    private static Task RejectAsync(HttpContext context, string message) =>
        GatewayErrorMiddleware.WriteAsync(
            context, new GatewayError(401, "invalid_request_error", "invalid_api_key", message));
}

using OmniGate.Application.Errors;
using OmniGate.Application.Providers;
using OmniGate.Application.Routing;
using OmniGate.Domain.Interfaces;

namespace OmniGate.Application.Chat;

/// <summary>Resolves the requested model to a provider key and forwards the request to it.</summary>
public sealed class ChatCompletionService(
    IGatewayStore store,
    ISecretProtector secrets,
    IEnumerable<ILlmProviderAdapter> adapters)
{
    /// <exception cref="GatewayException">No provider can serve the model.</exception>
    public async Task<ProviderResponse> SendAsync(
        ChatCompletionRequest request,
        string? mockFault,
        CancellationToken cancellationToken)
    {
        var routes = await store.FindRoutesAsync(request.Model, cancellationToken);
        if (routes.Count == 0)
        {
            throw new GatewayException(await store.IsModelConfiguredAsync(request.Model, cancellationToken)
                ? new GatewayError(503, "server_error", "no_provider_available",
                    $"No provider is currently available for model '{request.Model}'.")
                : new GatewayError(404, "invalid_request_error", "model_not_found",
                    $"The model '{request.Model}' does not exist."));
        }

        // Only the best route is used for now; rotation and failover across the rest arrive in Phase 3.
        var route = routes[0];
        var adapter = adapters.First(a => a.Supports(route.Provider));
        return await adapter.SendAsync(
            new ProviderRequest(
                route.Provider,
                route.ProviderKeyName,
                secrets.Decrypt(route.EncryptedApiKey),
                route.BaseUrl,
                request.ToUpstreamBody(route.UpstreamModel),
                mockFault),
            cancellationToken);
    }
}

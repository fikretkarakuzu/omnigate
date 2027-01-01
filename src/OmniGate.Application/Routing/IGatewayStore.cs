using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;

namespace OmniGate.Application.Routing;

/// <summary>Read access to the gateway configuration needed while serving a request.</summary>
public interface IGatewayStore
{
    Task<ClientApiKey?> FindClientKeyAsync(string keyHash, CancellationToken cancellationToken);

    /// <summary>
    /// Every enabled provider key that can serve the model, ordered by rule priority and then key age.
    /// </summary>
    Task<IReadOnlyList<ProviderRoute>> FindRoutesAsync(string model, CancellationToken cancellationToken);

    /// <summary>Whether an enabled rule exists for the model, even if no provider key can serve it.</summary>
    Task<bool> IsModelConfiguredAsync(string model, CancellationToken cancellationToken);

    /// <summary>Models that have at least one usable route.</summary>
    Task<IReadOnlyList<AvailableModel>> ListModelsAsync(CancellationToken cancellationToken);
}

public sealed record ProviderRoute(
    Guid ProviderKeyId,
    string ProviderKeyName,
    ProviderType Provider,
    string EncryptedApiKey,
    string? BaseUrl,
    string UpstreamModel,
    int Priority,
    int Weight);

public sealed record AvailableModel(string Id, DateTimeOffset CreatedAt);

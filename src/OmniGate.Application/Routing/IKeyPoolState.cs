using OmniGate.Domain.Enums;

namespace OmniGate.Application.Routing;

/// <summary>Rotation and circuit breaker state of the provider keys, shared by every gateway instance.</summary>
public interface IKeyPoolState
{
    /// <summary>Remaining cooldown of each given key that is out of rotation. Healthy keys are absent.</summary>
    Task<IReadOnlyDictionary<Guid, TimeSpan>> GetCooldownsAsync(
        IReadOnlyCollection<Guid> providerKeyIds, CancellationToken cancellationToken);

    /// <summary>Takes a key out of rotation. Not cancellable: other requests benefit even if the client left.</summary>
    Task StartCooldownAsync(Guid providerKeyId, TimeSpan duration, int statusCode);

    /// <summary>Next value of the provider's rotation counter. Never negative.</summary>
    Task<long> NextTurnAsync(ProviderType provider, CancellationToken cancellationToken);
}

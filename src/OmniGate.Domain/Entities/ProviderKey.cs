using OmniGate.Domain.Enums;

namespace OmniGate.Domain.Entities;

/// <summary>An upstream provider credential in the rotation pool. Cooldown state lives in Redis, not here.</summary>
public class ProviderKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public ProviderType Provider { get; set; }

    /// <summary>AES-GCM payload produced by <see cref="Interfaces.ISecretProtector"/>.</summary>
    public required string EncryptedApiKey { get; set; }

    /// <summary>Overrides the provider's default endpoint when set.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Relative share of traffic within the provider's pool.</summary>
    public int Weight { get; set; } = 1;

    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

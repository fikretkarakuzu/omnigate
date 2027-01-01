using OmniGate.Domain.Enums;

namespace OmniGate.Domain.Entities;

/// <summary>Maps a requested model to a provider. Several rules for one model form a fallback chain.</summary>
public class RoutingRule
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Model name as sent by the client.</summary>
    public required string Model { get; set; }

    public ProviderType Provider { get; set; }

    /// <summary>Model name sent upstream; null means the requested name is passed through.</summary>
    public string? UpstreamModel { get; set; }

    /// <summary>Lower values are tried first.</summary>
    public int Priority { get; set; }

    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

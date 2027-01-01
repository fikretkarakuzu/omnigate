using OmniGate.Domain.Enums;

namespace OmniGate.Domain.Entities;

/// <summary>
/// Telemetry for one proxied request. Key ids are deliberately not foreign keys: logs are written
/// asynchronously and must still persist if the key was deleted in the meantime.
/// </summary>
public class RequestLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClientApiKeyId { get; set; }

    /// <summary>Null when no upstream was called, e.g. a cache hit or a rate-limited request.</summary>
    public Guid? ProviderKeyId { get; set; }
    public ProviderType? Provider { get; set; }

    public required string Model { get; set; }
    public int StatusCode { get; set; }
    public int LatencyMs { get; set; }
    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
    public bool IsStreaming { get; set; }
    public bool IsCacheHit { get; set; }

    /// <summary>Number of upstream calls made, including failovers.</summary>
    public int UpstreamAttempts { get; set; }

    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

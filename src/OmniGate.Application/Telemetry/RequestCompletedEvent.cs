using OmniGate.Domain.Enums;

namespace OmniGate.Application.Telemetry;

/// <summary>
/// Published once per answered chat completion. Becomes a <see cref="Domain.Entities.RequestLog"/> with the
/// same id, which lets consumers recognise a redelivered event. The namespace and name are part of the wire
/// contract.
/// </summary>
public sealed record RequestCompletedEvent
{
    public required Guid Id { get; init; }
    public required Guid ClientApiKeyId { get; init; }
    public Guid? ProviderKeyId { get; init; }
    public ProviderType? Provider { get; init; }
    public string? Model { get; init; }
    public required int StatusCode { get; init; }
    public required int LatencyMs { get; init; }
    public int? PromptTokens { get; init; }
    public int? CompletionTokens { get; init; }
    public bool IsStreaming { get; init; }
    public bool IsCacheHit { get; init; }
    public int UpstreamAttempts { get; init; }
    public string? ErrorMessage { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}

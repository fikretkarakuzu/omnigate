using OmniGate.Domain.Enums;

namespace OmniGate.Domain.Entities;

/// <summary>
/// Telemetry for one proxied request. Key ids are deliberately not foreign keys: logs are written
/// asynchronously and must still persist if the key was deleted in the meantime.
/// </summary>
public class RequestLog
{
    public const int MaxModelLength = 128;
    public const int MaxErrorMessageLength = 1024;

    /// <summary>Status recorded when the client disconnected before it had the complete response.</summary>
    public const int ClientClosedRequest = 499;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ClientApiKeyId { get; set; }

    /// <summary>
    /// The last provider key tried. Null when no upstream was called, e.g. a cache hit or a rate-limited request.
    /// </summary>
    public Guid? ProviderKeyId { get; set; }
    public ProviderType? Provider { get; set; }

    /// <summary>Null when the request was rejected before its body was read.</summary>
    public string? Model { get; set; }

    /// <summary>
    /// Status sent to the client, or the actual outcome if the response broke off after the status was sent.
    /// </summary>
    public int StatusCode { get; set; }

    public int LatencyMs { get; set; }

    /// <summary>
    /// Token counts are null when no upstream was called or it did not report them. Streams only report them if
    /// the client sets <c>stream_options.include_usage</c>.
    /// </summary>
    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
    public bool IsStreaming { get; set; }
    public bool IsCacheHit { get; set; }

    /// <summary>Number of upstream calls made, including failovers.</summary>
    public int UpstreamAttempts { get; set; }

    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

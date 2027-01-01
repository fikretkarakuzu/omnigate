using OmniGate.Application.Routing;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;

namespace OmniGate.Application.Telemetry;

/// <summary>
/// Facts about the request being served. Every layer notes what it knows as it learns it, so they are still
/// there when the request ends in an exception. One instance per request.
/// </summary>
public sealed class RequestTrace
{
    private Guid? _providerKeyId;
    private ProviderType? _provider;
    private int _upstreamAttempts;

    public string? Model { get; set; }
    public bool IsStreaming { get; set; }
    public bool IsCacheHit { get; set; }
    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
    public string? ErrorMessage { get; set; }

    /// <summary>Set when the request ended differently than the status already sent to the client says.</summary>
    public int? StatusCode { get; set; }

    public void AddUpstreamAttempt(ProviderRoute route)
    {
        _providerKeyId = route.ProviderKeyId;
        _provider = route.Provider;
        _upstreamAttempts++;
    }

    public RequestCompletedEvent Complete(
        Guid clientApiKeyId, int sentStatusCode, DateTimeOffset startedAt, TimeSpan latency) => new()
    {
        Id = Guid.NewGuid(),
        ClientApiKeyId = clientApiKeyId,
        ProviderKeyId = _providerKeyId,
        Provider = _provider,
        Model = ToColumn(Model, RequestLog.MaxModelLength),
        StatusCode = StatusCode ?? sentStatusCode,
        LatencyMs = (int)Math.Min(latency.TotalMilliseconds, int.MaxValue),
        PromptTokens = PromptTokens,
        CompletionTokens = CompletionTokens,
        IsStreaming = IsStreaming,
        IsCacheHit = IsCacheHit,
        UpstreamAttempts = _upstreamAttempts,
        ErrorMessage = ToColumn(ErrorMessage, RequestLog.MaxErrorMessageLength),
        CreatedAt = startedAt,
    };

    /// <summary>
    /// Clients and providers choose these texts, so make sure PostgreSQL accepts them: it enforces the column
    /// length and cannot store NUL characters.
    /// </summary>
    private static string? ToColumn(string? text, int maxLength)
    {
        text = text?.Replace("\0", "");
        return text?.Length > maxLength ? text[..maxLength] : text;
    }
}

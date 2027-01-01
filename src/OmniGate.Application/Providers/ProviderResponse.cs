using OmniGate.Application.Errors;

namespace OmniGate.Application.Providers;

/// <summary>An upstream response whose body is read on demand, so streams are never held in memory as a whole.</summary>
public sealed class ProviderResponse(
    int statusCode,
    string contentType,
    IAsyncEnumerable<ReadOnlyMemory<byte>> body,
    string? retryAfter = null,
    IDisposable? owner = null) : IDisposable
{
    public int StatusCode { get; } = statusCode;
    public string ContentType { get; } = contentType;

    /// <summary>Raw <c>Retry-After</c> header value, if the upstream sent one.</summary>
    public string? RetryAfter { get; } = retryAfter;

    /// <summary>Can be enumerated once. Each chunk is only valid until the next one is requested.</summary>
    public IAsyncEnumerable<ReadOnlyMemory<byte>> Body { get; } = body;

    public static ProviderResponse FromBytes(int statusCode, byte[] json, string? retryAfter = null) =>
        new(statusCode, "application/json", Single(json), retryAfter);

    public static ProviderResponse FromError(GatewayError error, string? retryAfter = null) =>
        FromBytes(error.StatusCode, error.ToJsonUtf8(), retryAfter);

    public void Dispose() => owner?.Dispose();

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> Single(byte[] bytes)
    {
        await Task.CompletedTask;
        yield return bytes;
    }
}

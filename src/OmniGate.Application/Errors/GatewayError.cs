using System.Text.Json;

namespace OmniGate.Application.Errors;

/// <summary>An error in the shape OpenAI SDKs expect: <c>{"error":{"message","type","param","code"}}</c>.</summary>
public sealed record GatewayError(int StatusCode, string Type, string? Code, string Message)
{
    public static GatewayError InvalidRequest(string message) =>
        new(400, "invalid_request_error", null, message);

    public static GatewayError Upstream(int statusCode, string code, string message) =>
        new(statusCode, "upstream_error", code, message);

    public byte[] ToJsonUtf8() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        error = new { message = Message, type = Type, param = (string?)null, code = Code },
    });
}

/// <summary>Ends the request with <see cref="Error"/> as the response.</summary>
public sealed class GatewayException(GatewayError error) : Exception(error.Message)
{
    public GatewayError Error { get; } = error;
}

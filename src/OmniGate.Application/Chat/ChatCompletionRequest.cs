using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OmniGate.Application.Errors;

namespace OmniGate.Application.Chat;

/// <summary>
/// A client's chat completion request. Only the fields the gateway acts on are interpreted; everything else
/// is forwarded untouched so new OpenAI parameters work without a gateway change.
/// </summary>
public sealed class ChatCompletionRequest
{
    private readonly JsonObject _body;

    private ChatCompletionRequest(JsonObject body, string model, bool isStreaming)
    {
        _body = body;
        Model = model;
        IsStreaming = isStreaming;
    }

    public string Model { get; }
    public bool IsStreaming { get; }

    /// <summary>Whether the client asked for the most likely answer, which makes repeats interchangeable.</summary>
    public bool IsDeterministic =>
        _body["temperature"] is JsonValue value && value.TryGetValue<double>(out var temperature) && temperature == 0;

    /// <exception cref="GatewayException">The body is not a valid chat completion request.</exception>
    public static async Task<ChatCompletionRequest> ParseAsync(Stream json, CancellationToken cancellationToken)
    {
        try
        {
            if (await JsonNode.ParseAsync(json, cancellationToken: cancellationToken) is not JsonObject body)
            {
                throw Invalid("The request body must be a JSON object.");
            }

            if (body["model"] is not JsonValue modelNode
                || !modelNode.TryGetValue<string>(out var model)
                || string.IsNullOrWhiteSpace(model))
            {
                throw Invalid("'model' is required and must be a string.");
            }

            if (body["messages"] is not JsonArray { Count: > 0 })
            {
                throw Invalid("'messages' is required and must be a non-empty array.");
            }

            var isStreaming = false;
            if (body["stream"] is { } streamNode
                && !(streamNode is JsonValue value && value.TryGetValue(out isStreaming)))
            {
                throw Invalid("'stream' must be a boolean.");
            }

            return new ChatCompletionRequest(body, model, isStreaming);
        }
        catch (Exception ex) when (IsMalformedJson(ex))
        {
            throw Invalid("The request body is not valid JSON.");
        }
    }

    /// <summary>Serializes the request with the model name replaced by the one the upstream knows.</summary>
    public byte[] ToUpstreamBody(string upstreamModel)
    {
        _body["model"] = upstreamModel;
        return Serialize(_body);
    }

    /// <summary>
    /// SHA-256 over the model, the messages and every other parameter. The others count because options such as
    /// <c>tools</c>, <c>response_format</c> or <c>max_tokens</c> change the answer to the same messages.
    /// </summary>
    public string ComputeCacheKey()
    {
        // Sorted, because clients may send the same properties in a different order.
        var sorted = new SortedDictionary<string, JsonNode?>(_body, StringComparer.Ordinal) { ["model"] = Model };
        return Convert.ToHexString(SHA256.HashData(Serialize(sorted))).ToLowerInvariant();
    }

    private static byte[] Serialize<T>(T body)
    {
        try
        {
            return JsonSerializer.SerializeToUtf8Bytes(body);
        }
        catch (Exception ex) when (IsMalformedJson(ex))
        {
            throw Invalid("The request body is not valid JSON.");
        }
    }

    // JsonNode reads lazily: duplicate properties surface as ArgumentException on first access, and unpaired
    // surrogates as InvalidOperationException when the string is read or written.
    private static bool IsMalformedJson(Exception ex) =>
        ex is JsonException or ArgumentException or InvalidOperationException;

    private static GatewayException Invalid(string message) => new(GatewayError.InvalidRequest(message));
}

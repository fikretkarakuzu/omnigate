using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OmniGate.Application.Errors;
using OmniGate.Application.Providers;
using OmniGate.Domain.Enums;

namespace OmniGate.Infrastructure.Providers;

/// <summary>
/// In-process provider for demos and tests. The same request always yields the same bytes. A 429 or 500 is
/// simulated when the client asks for it, or for every request through a key whose name ends in
/// <c>-429</c> or <c>-500</c>.
/// </summary>
public sealed class MockProvider : ILlmProviderAdapter
{
    private const long Created = 1_700_000_000;
    private const string RetryAfterSeconds = "5";
    private static readonly TimeSpan ChunkDelay = TimeSpan.FromMilliseconds(20);

    public bool Supports(ProviderType provider) => provider == ProviderType.Mock;

    public Task<ProviderResponse> SendAsync(ProviderRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(Respond(request));

    private static ProviderResponse Respond(ProviderRequest request)
    {
        switch (request.MockFault ?? FaultFromKeyName(request.KeyName))
        {
            case null:
                break;
            case "429":
                return ProviderResponse.FromError(
                    new GatewayError(429, "rate_limit_error", "rate_limit_exceeded", "Simulated rate limit."),
                    RetryAfterSeconds);
            case "500":
                return ProviderResponse.FromError(
                    new GatewayError(500, "server_error", "internal_error", "Simulated provider failure."));
            case var unknown:
                return ProviderResponse.FromError(
                    GatewayError.InvalidRequest($"Unknown mock fault '{unknown}'. Use 429 or 500."));
        }

        var body = JsonNode.Parse(request.Body)!.AsObject();
        var messages = body["messages"]!.AsArray();
        var words = $"Mock response to: {LastUserText(messages)}".Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var completion = new Completion(
            Id: "chatcmpl-mock-" + Convert.ToHexString(SHA256.HashData(request.Body))[..24].ToLowerInvariant(),
            Model: body["model"]!.GetValue<string>(),
            Words: words,
            PromptTokens: messages.Sum(m => CountWords(TextOf(m))));

        if (!IsTrue(body["stream"]))
        {
            return ProviderResponse.FromBytes(200, JsonSerializer.SerializeToUtf8Bytes(new
            {
                id = completion.Id,
                @object = "chat.completion",
                created = Created,
                model = completion.Model,
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        message = new { role = "assistant", content = string.Join(' ', words) },
                        finish_reason = "stop",
                    },
                },
                usage = completion.Usage,
            }));
        }

        var includeUsage = body["stream_options"] is JsonObject options && IsTrue(options["include_usage"]);
        return new ProviderResponse(200, "text/event-stream", StreamAsync(completion, includeUsage));
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> StreamAsync(
        Completion completion,
        bool includeUsage,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return Event(completion, [Choice(new { role = "assistant", content = "" })]);

        for (var i = 0; i < completion.Words.Length; i++)
        {
            await Task.Delay(ChunkDelay, cancellationToken);
            yield return Event(completion, [Choice(new { content = (i == 0 ? "" : " ") + completion.Words[i] })]);
        }

        yield return Event(completion, [Choice(new { }, "stop")]);
        if (includeUsage)
        {
            yield return Event(completion, [], completion.Usage);
        }

        yield return "data: [DONE]\n\n"u8.ToArray();
    }

    private static object Choice(object delta, string? finishReason = null) =>
        new { index = 0, delta, finish_reason = finishReason };

    private static ReadOnlyMemory<byte> Event(Completion completion, object[] choices, object? usage = null)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = completion.Id,
            @object = "chat.completion.chunk",
            created = Created,
            model = completion.Model,
            choices,
            usage,
        });
        return (byte[])[.. "data: "u8, .. json, .. "\n\n"u8];
    }

    private static string? FaultFromKeyName(string keyName) =>
        keyName.EndsWith("-429", StringComparison.Ordinal) ? "429"
        : keyName.EndsWith("-500", StringComparison.Ordinal) ? "500"
        : null;

    private static string LastUserText(JsonArray messages) =>
        TextOf(messages.LastOrDefault(m => m is JsonObject o && StringOf(o["role"]) == "user"));

    /// <summary>Text of a message whose content is either a string or an array of typed parts.</summary>
    private static string TextOf(JsonNode? message) => (message as JsonObject)?["content"] switch
    {
        JsonArray parts => string.Join(' ', parts.OfType<JsonObject>().Select(p => StringOf(p["text"])).OfType<string>()),
        var content => StringOf(content) ?? "",
    };

    private static string? StringOf(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    private static int CountWords(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    private sealed record Completion(string Id, string Model, string[] Words, int PromptTokens)
    {
        /// <summary>One word counts as one token.</summary>
        public object Usage { get; } = new
        {
            prompt_tokens = PromptTokens,
            completion_tokens = Words.Length,
            total_tokens = PromptTokens + Words.Length,
        };
    }
}

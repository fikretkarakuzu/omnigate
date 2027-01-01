using System.Buffers;
using System.Text.Json;

namespace OmniGate.Application.Telemetry;

/// <summary>
/// Reads token usage and the error message out of a response while it is relayed. Streams are examined event
/// by event, so they are never held in memory as a whole.
/// </summary>
public sealed class ResponseInspector(RequestTrace trace, bool isEventStream)
{
    /// <summary>Larger JSON responses and stream events are relayed without being inspected.</summary>
    private const int MaxBufferedBytes = 1024 * 1024;

    private readonly ArrayBufferWriter<byte> _buffer = new();
    private bool _isTooLarge;

    public void Append(ReadOnlySpan<byte> chunk)
    {
        if (isEventStream)
        {
            int lineEnd;
            while ((lineEnd = chunk.IndexOf((byte)'\n')) >= 0)
            {
                Buffer(chunk[..lineEnd]);
                InspectLine();
                _buffer.ResetWrittenCount();
                _isTooLarge = false;
                chunk = chunk[(lineEnd + 1)..];
            }
        }

        Buffer(chunk);
    }

    /// <summary>Call once the whole response has been appended.</summary>
    public void Complete()
    {
        if (isEventStream)
        {
            InspectLine();
        }
        else if (!_isTooLarge)
        {
            InspectJson(_buffer.WrittenMemory);
        }
    }

    private void Buffer(ReadOnlySpan<byte> bytes)
    {
        _isTooLarge = _isTooLarge || _buffer.WrittenCount + bytes.Length > MaxBufferedBytes;
        if (!_isTooLarge)
        {
            _buffer.Write(bytes);
        }
    }

    private void InspectLine()
    {
        var line = _buffer.WrittenSpan;
        // Most events carry no usage, so avoid parsing them.
        if (!_isTooLarge && line.StartsWith("data:"u8) && line.IndexOf("\"usage\""u8) >= 0)
        {
            InspectJson(_buffer.WrittenMemory["data:".Length..]);
        }
    }

    private void InspectJson(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (TryGetObject(document.RootElement, "usage", out var usage))
            {
                trace.PromptTokens = GetCount(usage, "prompt_tokens");
                trace.CompletionTokens = GetCount(usage, "completion_tokens");
            }

            if (TryGetObject(document.RootElement, "error", out var error)
                && error.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                trace.ErrorMessage = message.GetString();
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not JSON, or not valid text. The client got it as it is; there is just nothing to record.
        }
    }

    private static bool TryGetObject(JsonElement parent, string name, out JsonElement value)
    {
        value = default;
        return parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out value)
            && value.ValueKind == JsonValueKind.Object;
    }

    private static int? GetCount(JsonElement usage, string name) =>
        usage.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var count)
            ? count
            : null;
}

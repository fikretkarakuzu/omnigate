using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using OmniGate.Application.Errors;
using OmniGate.Application.Providers;
using OmniGate.Domain.Enums;

namespace OmniGate.Infrastructure.Providers;

/// <summary>Forwards requests to any provider exposing the OpenAI chat completions API.</summary>
public sealed class OpenAiCompatibleAdapter(HttpClient http, ILogger<OpenAiCompatibleAdapter> logger) : ILlmProviderAdapter
{
    private const int BufferSize = 16 * 1024;

    private static readonly Dictionary<ProviderType, string> DefaultBaseUrls = new()
    {
        [ProviderType.OpenAI] = "https://api.openai.com/v1",
        [ProviderType.Groq] = "https://api.groq.com/openai/v1",
        [ProviderType.Gemini] = "https://generativelanguage.googleapis.com/v1beta/openai",
    };

    public bool Supports(ProviderType provider) => DefaultBaseUrls.ContainsKey(provider);

    public async Task<ProviderResponse> SendAsync(ProviderRequest request, CancellationToken cancellationToken)
    {
        var baseUrl = request.BaseUrl ?? DefaultBaseUrls[request.Provider];
        using var message = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = new ByteArrayContent(request.Body),
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.ApiKey);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "{Provider} is unreachable via key {KeyName}", request.Provider, request.KeyName);
            return ProviderResponse.FromError(
                GatewayError.Upstream(502, "upstream_unreachable", "The upstream provider could not be reached."));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("{Provider} timed out via key {KeyName}", request.Provider, request.KeyName);
            return ProviderResponse.FromError(
                GatewayError.Upstream(504, "upstream_timeout", "The upstream provider did not respond in time."));
        }

        var status = (int)response.StatusCode;
        if (status is 401 or 403)
        {
            // Passing this through would tell clients that their own key is bad, and providers echo part of
            // the rejected credential in the message.
            response.Dispose();
            logger.LogError("{Provider} rejected key {KeyName} with {Status}", request.Provider, request.KeyName, status);
            return ProviderResponse.FromError(
                GatewayError.Upstream(502, "upstream_auth_failed", "The upstream provider rejected the gateway's credentials."));
        }

        return new ProviderResponse(
            status,
            response.Content.Headers.ContentType?.ToString() ?? "application/json",
            ReadChunksAsync(response.Content),
            response.Headers.RetryAfter?.ToString(),
            owner: response);
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadChunksAsync(
        HttpContent content,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            yield return buffer.AsMemory(0, read);
        }
    }
}

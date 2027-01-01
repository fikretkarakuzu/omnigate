using OmniGate.Domain.Enums;

namespace OmniGate.Application.Providers;

/// <summary>Sends an OpenAI-format chat completion to an upstream provider.</summary>
public interface ILlmProviderAdapter
{
    bool Supports(ProviderType provider);

    /// <summary>
    /// Returns once the upstream status is known, without waiting for the body. Upstream failures, including
    /// connection errors and timeouts, are reported through <see cref="ProviderResponse.StatusCode"/>.
    /// </summary>
    Task<ProviderResponse> SendAsync(ProviderRequest request, CancellationToken cancellationToken);
}

/// <param name="KeyName">Operator-facing name of the provider key.</param>
/// <param name="ApiKey">Decrypted provider credential. Never log it.</param>
/// <param name="BaseUrl">Overrides the provider's default endpoint when set.</param>
/// <param name="Body">OpenAI-format JSON request with the upstream model name already applied.</param>
/// <param name="MockFault">Fault requested by the client; only the mock provider honours it.</param>
public sealed record ProviderRequest(
    ProviderType Provider,
    string KeyName,
    string ApiKey,
    string? BaseUrl,
    byte[] Body,
    string? MockFault)
{
    // The generated ToString would print the credential.
    public override string ToString() => $"{Provider} request via key '{KeyName}'";
}

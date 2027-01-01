namespace OmniGate.Application.Caching;

/// <summary>Completed responses by request hash, shared by every gateway instance.</summary>
public interface IPromptCache
{
    Task<byte[]?> GetAsync(string key, CancellationToken cancellationToken);

    Task SetAsync(string key, byte[] response);
}

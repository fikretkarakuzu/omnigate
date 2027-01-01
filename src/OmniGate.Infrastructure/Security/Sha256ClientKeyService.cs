using System.Security.Cryptography;
using System.Text;
using OmniGate.Domain.Interfaces;

namespace OmniGate.Infrastructure.Security;

/// <summary>
/// Keys carry 256 bits of randomness, so a fast unsalted hash is safe and allows an indexed lookup by hash.
/// </summary>
public sealed class Sha256ClientKeyService : IClientKeyService
{
    private const string KeyMarker = "og-";
    private const int PrefixLength = 10;

    public GeneratedClientKey Generate()
    {
        var key = KeyMarker + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        return new GeneratedClientKey(key, Hash(key), key[..PrefixLength]);
    }

    public string Hash(string plaintextKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(plaintextKey))).ToLowerInvariant();
}

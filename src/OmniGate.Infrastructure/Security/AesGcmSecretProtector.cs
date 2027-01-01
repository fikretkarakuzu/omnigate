using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using OmniGate.Domain.Interfaces;

namespace OmniGate.Infrastructure.Security;

/// <summary>
/// AES-256-GCM encryption. Payload is base64 of: version (1 byte) | nonce (12) | tag (16) | ciphertext.
/// The version byte leaves room for changing the format or rotating keys later.
/// </summary>
public sealed class AesGcmSecretProtector(IOptions<EncryptionOptions> options) : ISecretProtector
{
    public const int KeySize = 32;
    private const byte Version = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = 1 + NonceSize + TagSize;

    private readonly byte[] _key = Convert.FromBase64String(options.Value.MasterKey);

    public string Encrypt(string plaintext)
    {
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var payload = new byte[HeaderSize + plainBytes.Length];
        payload[0] = Version;
        var nonce = payload.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);

        // AesGcm instances are not documented as thread-safe, so create one per call.
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plainBytes, payload.AsSpan(HeaderSize), payload.AsSpan(1 + NonceSize, TagSize), payload.AsSpan(0, 1));
        return Convert.ToBase64String(payload);
    }

    public string Decrypt(string payload)
    {
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(payload);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Encrypted payload is not valid base64.", ex);
        }

        if (bytes.Length < HeaderSize || bytes[0] != Version)
        {
            throw new CryptographicException("Encrypted payload has an unknown format.");
        }

        var plainBytes = new byte[bytes.Length - HeaderSize];
        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(bytes.AsSpan(1, NonceSize), bytes.AsSpan(HeaderSize), bytes.AsSpan(1 + NonceSize, TagSize), plainBytes, bytes.AsSpan(0, 1));
        return Encoding.UTF8.GetString(plainBytes);
    }
}
